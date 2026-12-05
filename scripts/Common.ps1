# Shared environment, tooling, version, and PS 5.1/7+ compatibility helpers for FragClips scripts.

function Initialize-FragClipsTemp([string]$ProjectRoot) {
    $buildTemp = Join-Path $ProjectRoot '.tools\temp'
    New-Item -ItemType Directory -Path $buildTemp -Force | Out-Null
    $env:TEMP = $buildTemp
    $env:TMP = $buildTemp
}

function Initialize-FragClipsEnv([string]$ProjectRoot) {
    Initialize-FragClipsTemp $ProjectRoot
    $dotnetPath = Join-Path $ProjectRoot '.tools\dotnet\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnetPath)) {
        throw 'Falta el SDK local (.tools\dotnet\dotnet.exe). Ejecuta primero .\scripts\Setup.ps1.'
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $ProjectRoot '.tools\dotnet-home'
    $env:NUGET_PACKAGES = Join-Path $ProjectRoot '.tools\nuget-packages'

    # Keep NuGet config discovery self-contained when user AppData is restricted (CI/sandbox).
    $localAppData = Join-Path $ProjectRoot '.tools\dotnet-home\appdata'
    New-Item -ItemType Directory -Path $localAppData -Force | Out-Null
    $env:APPDATA = $localAppData
    return $dotnetPath
}

function Get-FragClipsVersion([string]$ProjectRoot) {
    $propsPath = Join-Path $ProjectRoot 'Directory.Build.props'
    [xml]$xml = Get-Content -LiteralPath $propsPath -Raw
    $fullVersion = $xml.Project.PropertyGroup.Version.Trim()
    $numericVersion = ($fullVersion -split '-')[0]
    return [pscustomobject]@{
        FullVersion    = $fullVersion
        NumericVersion = $numericVersion
    }
}

function Get-FragClipsFfmpegBin([string]$ProjectRoot) {
    $lock = Get-Content -LiteralPath (Join-Path $ProjectRoot 'tooling.lock.json') -Raw | ConvertFrom-Json
    return Join-Path (Join-Path (Join-Path $ProjectRoot '.tools\ffmpeg') $lock.ffmpeg.directory) 'bin'
}

function Get-RelativePathCompat([string]$BaseDir, [string]$TargetPath) {
    $baseFull = [IO.Path]::GetFullPath($BaseDir).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $targetFull = [IO.Path]::GetFullPath($TargetPath)
    if ($targetFull.StartsWith($baseFull, [StringComparison]::OrdinalIgnoreCase)) {
        return $targetFull.Substring($baseFull.Length)
    }
    $baseUri = New-Object System.Uri($baseFull)
    $targetUri = New-Object System.Uri($targetFull)
    return [Uri]::UnescapeDataString($baseUri.MakeRelativeUri($targetUri).ToString()).Replace('/', [IO.Path]::DirectorySeparatorChar)
}

function Get-Sha256BytesCompat([byte[]]$Data) {
    $alg = [Security.Cryptography.SHA256]::Create()
    try { return $alg.ComputeHash($Data) } finally { $alg.Dispose() }
}

function Get-Md5BytesCompat([byte[]]$Data) {
    $alg = [Security.Cryptography.MD5]::Create()
    try { return $alg.ComputeHash($Data) } finally { $alg.Dispose() }
}
