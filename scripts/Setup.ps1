$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$toolRoot = Join-Path $projectRoot '.tools'
$downloadRoot = Join-Path $toolRoot 'downloads'
$lock = Get-Content -LiteralPath (Join-Path $projectRoot 'tooling.lock.json') -Raw | ConvertFrom-Json
if ($lock.schemaVersion -ne 1) { throw 'Versión de tooling.lock.json no soportada.' }
New-Item -ItemType Directory -Path $downloadRoot -Force | Out-Null
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_CLI_HOME = Join-Path $toolRoot 'dotnet-home'

function Get-VerifiedArchive($entry) {
    $archivePath = Join-Path $downloadRoot $entry.archive
    if (-not (Test-Path -LiteralPath $archivePath)) {
        Write-Host "Descargando $($entry.archive)..."
        $tempPath = $archivePath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        try {
            Invoke-WebRequest -Uri $entry.url -OutFile $tempPath
            $downloadedHash = (Get-FileHash -LiteralPath $tempPath -Algorithm $entry.algorithm).Hash
            if ($downloadedHash -ne $entry.hash) {
                throw "Checksum incorrecto: $($entry.archive). No se guarda ni extrae. Revisa la versión y tooling.lock.json."
            }
            Move-Item -LiteralPath $tempPath -Destination $archivePath -Force
        } finally {
            if (Test-Path -LiteralPath $tempPath) { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue }
        }
    }
    $actual = (Get-FileHash -LiteralPath $archivePath -Algorithm $entry.algorithm).Hash
    if ($actual -ne $entry.hash) {
        throw "Checksum incorrecto en caché local: $($entry.archive). Elimina el archivo corrupto o revisa tooling.lock.json."
    }
    return $archivePath
}

$sdkArchive = Get-VerifiedArchive $lock.dotnet
$sdkRoot = Join-Path $toolRoot 'dotnet'
$dotnetPath = Join-Path $sdkRoot 'dotnet.exe'
if (-not (Test-Path -LiteralPath (Join-Path $sdkRoot ('sdk\' + $lock.dotnet.version + '\dotnet.dll')))) {
    Expand-Archive -LiteralPath $sdkArchive -DestinationPath $sdkRoot -Force
}
$signature = Get-AuthenticodeSignature -LiteralPath $dotnetPath
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*O=Microsoft Corporation*') {
    throw 'No se pudo validar la firma Microsoft del host .NET.'
}
Push-Location $projectRoot
try {
    $actualVersion = & $dotnetPath --version
    if ($LASTEXITCODE -ne 0 -or $actualVersion -ne $lock.dotnet.version) { throw 'Versión de SDK distinta del lock.' }
} finally { Pop-Location }

$ffmpegArchive = Get-VerifiedArchive $lock.ffmpeg
$ffmpegRoot = Join-Path $toolRoot 'ffmpeg'
$ffmpegBin = Join-Path (Join-Path $ffmpegRoot $lock.ffmpeg.directory) 'bin'
$requiredDlls = @('avcodec','avformat','avutil','swresample','swscale','avfilter')
$missingDll = $false
foreach ($prefix in $requiredDlls) {
    if (-not (Get-ChildItem -LiteralPath $ffmpegBin -Filter ($prefix + '-*.dll') -ErrorAction SilentlyContinue)) {
        $missingDll = $true
        break
    }
}
if ($missingDll -or -not (Test-Path -LiteralPath (Join-Path $ffmpegBin 'ffmpeg.exe')) -or
    -not (Test-Path -LiteralPath (Join-Path $ffmpegBin 'ffprobe.exe'))) {
    Expand-Archive -LiteralPath $ffmpegArchive -DestinationPath $ffmpegRoot -Force
}
foreach ($binary in @('ffmpeg','ffprobe')) {
    $expected = $lock.ffmpeg.($binary + 'ExeSha256')
    $actual = (Get-FileHash -LiteralPath (Join-Path $ffmpegBin ($binary + '.exe')) -Algorithm SHA256).Hash
    if ($actual -ne $expected) { throw "El ejecutable $binary no coincide con el lock." }
}
if ($lock.ffmpeg.PSObject.Properties.Name -contains 'dllSha256' -and $null -ne $lock.ffmpeg.dllSha256) {
    foreach ($prop in $lock.ffmpeg.dllSha256.PSObject.Properties) {
        $dllPath = Join-Path $ffmpegBin $prop.Name
        if (-not (Test-Path -LiteralPath $dllPath)) { throw "Falta la biblioteca compartida FFmpeg: $($prop.Name)" }
        $actualDll = (Get-FileHash -LiteralPath $dllPath -Algorithm SHA256).Hash
        if ($actualDll -ne $prop.Value) { throw "Checksum incorrecto en biblioteca FFmpeg: $($prop.Name)" }
    }
}
Write-Host "Preparación verificada: .NET $actualVersion y FFmpeg $($lock.ffmpeg.version)."
Write-Host 'Herramientas locales; no se modifica PATH global ni se instalan drivers.'
