param([ValidateSet('Debug','Release')][string]$Configuration = 'Release',[switch]$SkipNative)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')

Write-Host '=== 1/3 Verificando herramientas locales ==='
& (Join-Path $PSScriptRoot 'Setup.ps1')

Write-Host "=== 2/3 Compilando ($Configuration) y ejecutando checks headless ==="
& (Join-Path $PSScriptRoot 'Build.ps1') -Configuration $Configuration -SkipNative:$SkipNative

Write-Host '=== 3/3 Verificando render sintético de editor (CPU) ==='
$dotnetPath = Initialize-FragClipsEnv $projectRoot
$ffmpegExe = Join-Path (Get-FragClipsFfmpegBin $projectRoot) 'ffmpeg.exe'
$renderTemp = Join-Path $projectRoot ('artifacts\ci-render-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
try {
    & $dotnetPath run --project (Join-Path $projectRoot 'tests\FragClips.App.Checks') -c $Configuration --no-build -- render $ffmpegExe $renderTemp
    if ($LASTEXITCODE -ne 0) { throw 'Falló el check de renderizado sintético del editor.' }
} finally {
    if (Test-Path -LiteralPath $renderTemp) { Remove-Item -LiteralPath $renderTemp -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host 'PASS: Pipeline CI headless completado correctamente.'
