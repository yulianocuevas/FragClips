param(
    [ValidateSet('auto','nvenc','amf','qsv','cpu')][string]$Encoder = 'auto',
    [ValidateRange(1,30)][int]$Seconds = 5,
    [ValidateSet(15,30,60)][int]$Fps = 60,
    [string]$WindowHandle,
    [ValidateSet('none','process','system')][string]$Audio = 'process',
    [switch]$Microphone
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$lock = Get-Content -LiteralPath (Join-Path $projectRoot 'tooling.lock.json') -Raw | ConvertFrom-Json
$dotnet = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$ffmpeg = Join-Path $projectRoot ('.tools\ffmpeg\' + $lock.ffmpeg.directory + '\bin\ffmpeg.exe')
$native = Join-Path $projectRoot 'artifacts\native\Debug\FragClips.CaptureNative.exe'
$engine = Join-Path $projectRoot 'src\FragClips.EngineHost\bin\Debug\net10.0-windows\FragClips.EngineHost.dll'
foreach ($required in @($dotnet,$ffmpeg,$native,$engine)) { if (-not (Test-Path -LiteralPath $required)) { throw "Falta $required. Compila primero con scripts/Build.ps1 y Build-Native.ps1." } }
$output = Join-Path $projectRoot ('artifacts\capture-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$source = if ($WindowHandle) { $WindowHandle } else { 'fixture' }
$mic = if ($Microphone) { 'default' } else { 'none' }
if ($source -eq 'fixture' -and ($Audio -eq 'system' -or $Microphone)) { throw 'La prueba automática no captura sistema ni micrófono. Selecciona una ventana explícita para esas opciones.' }
if ($source -eq 'fixture') { Write-Host 'Se abrirá la ventana de prueba de FragClips; puede emitir pulsos suaves de audio. No se captura el escritorio ni el micrófono.' }
& $dotnet $engine capture-test --native $native --ffmpeg $ffmpeg --output $output --source $source --audio $Audio --microphone $mic --encoder $Encoder --seconds $Seconds --fps $Fps
if ($LASTEXITCODE -ne 0) { throw "Falló el ensayo; revisa los parciales en $output. No se publica un clip válido." }
Write-Host "Clip y evidencia: $output"
