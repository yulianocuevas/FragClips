param([switch]$SmokeTest)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$dotnetPath = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$lock = Get-Content -LiteralPath (Join-Path $projectRoot 'tooling.lock.json') -Raw | ConvertFrom-Json
$ffmpegPath = Join-Path $projectRoot ('.tools\ffmpeg\' + $lock.ffmpeg.directory + '\bin\ffmpeg.exe')
$enginePath = Join-Path $projectRoot 'src\FragClips.EngineHost\bin\Debug\net10.0-windows\FragClips.EngineHost.dll'
foreach ($required in @($dotnetPath, $ffmpegPath, $enginePath)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Falta $required. Ejecuta preparación y scripts/Build.ps1." }
}
if ($SmokeTest) {
    $outputPath = Join-Path $projectRoot ('artifacts\encoding-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
    & $dotnetPath $enginePath smoke-test --ffmpeg $ffmpegPath --output $outputPath
    if ($LASTEXITCODE -ne 0) { throw "Hay pruebas fallidas. Revisa $outputPath\report.json." }
    Write-Host "Evidencia guardada en $outputPath"
} else {
    & $dotnetPath $enginePath probe --ffmpeg $ffmpegPath
    if ($LASTEXITCODE -ne 0) { throw 'Falló el diagnóstico de encoders.' }
}
