param(
    [ValidateSet('auto','nvenc','amf','qsv','cpu')][string]$Encoder='auto',
    [ValidateRange(6,86400)][int]$Seconds=15,
    [ValidateRange(2,600)][int]$BufferSeconds=6,
    [ValidateRange(4,8192)][int]$MaximumBufferMiB=256,
    [ValidateSet(15,30,60)][int]$Fps=30,
    [string]$SaveAt='1:5,6:4,6.1:2,11:5',
    [ValidateSet('none','process')][string]$Audio='process',
    [ValidateRange(64,3840)][int]$FixtureWidth=960,
    [ValidateRange(64,2160)][int]$FixtureHeight=540,
    [ValidateSet(0,1280,1920,2560)][int]$OutputWidth=0,
    [ValidateSet(0,720,1080,1440)][int]$OutputHeight=0,
    [ValidateRange(8,50)][int]$BitrateMbps=12,
    [ValidateSet('Debug','Release')][string]$Configuration='Debug'
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$lock=Get-Content -LiteralPath (Join-Path $root 'tooling.lock.json') -Raw | ConvertFrom-Json
$ffmpeg=Join-Path $root ('.tools\ffmpeg\'+$lock.ffmpeg.directory+'\bin\ffmpeg.exe')
$native=Join-Path $root ('artifacts\native\'+$Configuration+'\FragClips.CaptureNative.exe')
$engine=Join-Path $root ('src\FragClips.EngineHost\bin\'+$Configuration+'\net10.0-windows\FragClips.EngineHost.dll')
$dotnet=Join-Path $root '.tools\dotnet\dotnet.exe'
$output=Join-Path $root ('artifacts\replay-'+[DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8))
Write-Host 'Se captura solo la ventana propia de FragClips; micrófono desactivado. Audio process puede emitir pulsos suaves.'
& $dotnet $engine replay-test --native $native --ffmpeg $ffmpeg --output $output --source fixture --audio $Audio --microphone none --encoder $Encoder --seconds $Seconds --fps $Fps --buffer-seconds $BufferSeconds --max-buffer-mib $MaximumBufferMiB --save-at $SaveAt --fixture-width $FixtureWidth --fixture-height $FixtureHeight --output-width $OutputWidth --output-height $OutputHeight --bitrate-mbps $BitrateMbps
if($LASTEXITCODE -ne 0){throw "Hubo guardados rechazados/fallidos o fallo de sesión. Revisa $output; los clips ya publicados se conservan."}
Write-Host "Clips y reporte de replay: $output"
