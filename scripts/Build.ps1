param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug',[switch]$SkipNative,[switch]$SkipHeadlessChecks)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')
$dotnetPath = Initialize-FragClipsEnv $projectRoot

Push-Location $projectRoot
try {
    & $dotnetPath restore FragClips.slnx --configfile NuGet.Config --locked-mode --nologo --disable-parallel -m:1 -nr:false
    if ($LASTEXITCODE -ne 0) { throw 'Falló la restauración de dependencias (locked-mode).' }
    & $dotnetPath build FragClips.slnx -c $Configuration --no-restore --nologo -m:1 -nr:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación.' }

    & $dotnetPath run --project tests/FragClips.Core.Checks -c $Configuration --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las comprobaciones unitarias de FragClips.Core.Checks.' }

    if (-not $SkipHeadlessChecks) {
        & $dotnetPath run --project tests/FragClips.Capture.Checks -c $Configuration --no-build -- control
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las comprobaciones de ReplayControl.' }

        $tempManifests = Join-Path $projectRoot ('artifacts\checks-manifests-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
        try {
            & $dotnetPath run --project tests/FragClips.Capture.Checks -c $Configuration --no-build -- manifests $tempManifests
            if ($LASTEXITCODE -ne 0) { throw 'Fallaron las comprobaciones de manifests/ReplayStore.' }
        } finally {
            if (Test-Path -LiteralPath $tempManifests) { Remove-Item -LiteralPath $tempManifests -Recurse -Force -ErrorAction SilentlyContinue }
        }

        $tempApp = Join-Path $projectRoot ('artifacts\checks-app-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
        & $dotnetPath run --project tests/FragClips.App.Checks -c $Configuration --no-build -- --headless $tempApp --clean
        if ($LASTEXITCODE -ne 0) { throw 'Fallaron las comprobaciones headless de FragClips.App.Checks.' }
    }

    if (-not $SkipNative) {
        & (Join-Path $PSScriptRoot 'Build-Native.ps1') -Configuration $Configuration
    }
} finally { Pop-Location }
