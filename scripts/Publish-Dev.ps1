$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')
$dotnetPath = Initialize-FragClipsEnv $root
Push-Location $root
try {
    & $dotnetPath publish src/FragClips.App/FragClips.App.csproj -c Debug --no-restore -o artifacts/desktop -m:1 -nr:false -p:UseSharedCompilation=false -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=../../.tools/dotnet --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación local.' }
    Write-Host 'Ejecutable de desarrollo: artifacts/desktop/FragClips.App.exe. Requiere permanecer dentro de este proyecto; no es el instalador final.'
} finally { Pop-Location }
