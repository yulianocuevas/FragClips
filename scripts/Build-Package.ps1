param([switch]$SkipPublish,[switch]$ResumePublish,[switch]$Clean,[string]$OutputMsi,[string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')
$dotnetPath = Initialize-FragClipsEnv $projectRoot
$versionInfo = Get-FragClipsVersion $projectRoot

$packageRoot = if($PackageDirectory){[IO.Path]::GetFullPath($PackageDirectory)}else{Join-Path $projectRoot 'artifacts\package'}
$payloadRoot = Join-Path $packageRoot 'app'
$symbolsAppRoot = Join-Path $projectRoot 'artifacts\symbols\app'

if ($Clean -and (Test-Path -LiteralPath $payloadRoot)) {
    Remove-Item -LiteralPath $payloadRoot -Recurse -Force
}

if (-not $SkipPublish) {
    if ((Test-Path -LiteralPath $payloadRoot) -and -not $ResumePublish) {
        throw 'La carpeta artifacts/package/app ya existe. Usa -Clean para reconstruir o -ResumePublish para continuar.'
    }
    New-Item -ItemType Directory -Path $payloadRoot -Force | Out-Null
    & $dotnetPath publish (Join-Path $projectRoot 'src\FragClips.App\FragClips.App.csproj') `
        -c Release -r win-x64 --self-contained true --configfile (Join-Path $projectRoot 'NuGet.Config') `
        -o $payloadRoot --nologo -m:1 -nr:false -p:UseSharedCompilation=false `
        -p:UseArtifactsOutput=true ("-p:ArtifactsPath="+(Join-Path $packageRoot 'build')) `
        -p:RuntimeFrameworkVersion=10.0.15 -p:DebugType=portable -p:DebugSymbols=true
    if ($LASTEXITCODE -ne 0) { throw 'Falló publicación autocontenida.' }

    # Archive portable PDBs outside the MSI payload for crash symbolization without shipping symbols.
    New-Item -ItemType Directory -Path $symbolsAppRoot -Force | Out-Null
    Get-ChildItem -LiteralPath $payloadRoot -Filter '*.pdb' -Recurse -File | ForEach-Object {
        Move-Item -LiteralPath $_.FullName -Destination (Join-Path $symbolsAppRoot $_.Name) -Force
    }
}

if (-not (Test-Path -LiteralPath (Join-Path $payloadRoot 'FragClips.App.exe'))) {
    throw 'Falta la app gráfica publicada.'
}

$tooling = Get-Content -LiteralPath (Join-Path $projectRoot 'tooling.lock.json') -Raw | ConvertFrom-Json
$mediaSource = Join-Path $projectRoot ('.tools\ffmpeg\' + $tooling.ffmpeg.directory)
$nativeSource = Join-Path $projectRoot 'artifacts\native\Release\FragClips.CaptureNative.exe'
if (-not (Test-Path -LiteralPath $nativeSource)) {
    throw 'Compila el helper nativo en Release antes de empaquetar (.\scripts\Build.ps1 -Configuration Release).'
}

foreach ($folder in @('media', 'capture', 'licenses')) {
    New-Item -ItemType Directory -Path (Join-Path $payloadRoot $folder) -Force | Out-Null
}
Copy-Item -LiteralPath $nativeSource -Destination (Join-Path $payloadRoot 'capture\FragClips.CaptureNative.exe') -Force

# Explicit allow-list for FFmpeg payload: only ffmpeg.exe, ffprobe.exe, and shared DLLs (never ffplay.exe).
$mediaBin = Join-Path $mediaSource 'bin'
foreach ($exe in @('ffmpeg.exe', 'ffprobe.exe')) {
    Copy-Item -LiteralPath (Join-Path $mediaBin $exe) -Destination (Join-Path $payloadRoot ('media\' + $exe)) -Force
}
Get-ChildItem -LiteralPath $mediaBin -Filter '*.dll' -File | Copy-Item -Destination (Join-Path $payloadRoot 'media') -Force
Copy-Item -LiteralPath (Join-Path $mediaSource 'LICENSE.txt') -Destination (Join-Path $payloadRoot 'licenses\FFmpeg-LGPLv3.txt') -Force

foreach ($notice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
    $noticePath = Join-Path $projectRoot ('.tools\dotnet\' + $notice)
    if (Test-Path -LiteralPath $noticePath) {
        Copy-Item -LiteralPath $noticePath -Destination (Join-Path $payloadRoot ('licenses\dotnet-' + $notice)) -Force
    }
}

$thirdPartyRoot = Join-Path $projectRoot 'third-party'
$thirdPartyDestination = Join-Path $payloadRoot 'licenses\third-party'
New-Item -ItemType Directory -Path $thirdPartyDestination -Force | Out-Null
Get-ChildItem -LiteralPath (Join-Path $thirdPartyRoot 'licenses') -File | Copy-Item -Destination $thirdPartyDestination -Force
Copy-Item -LiteralPath (Join-Path $thirdPartyRoot 'inventory.json') -Destination (Join-Path $payloadRoot 'licenses\inventory.json') -Force
Copy-Item -LiteralPath (Join-Path $thirdPartyRoot 'sources.lock.json') -Destination (Join-Path $payloadRoot 'licenses\sources.lock.json') -Force
$sourceInfo = Get-Content -LiteralPath (Join-Path $thirdPartyRoot 'sources.lock.json') -Raw | ConvertFrom-Json

# Dynamically collect NuGet dependencies and license notices from packages.lock.json.
$lockFilePath = Join-Path $projectRoot 'src\FragClips.Infrastructure\packages.lock.json'
$nugetSummaryLines = [Collections.Generic.List[string]]::new()
if (Test-Path -LiteralPath $lockFilePath) {
    $pkgLock = Get-Content -LiteralPath $lockFilePath -Raw | ConvertFrom-Json
    $seenPkgs = @{}
    foreach ($tfm in $pkgLock.dependencies.PSObject.Properties) {
        foreach ($dep in $tfm.Value.PSObject.Properties) {
            if ($dep.Value.type -eq 'Project') { continue }
            $pkgKey = $dep.Name.ToLowerInvariant()
            if ($seenPkgs.ContainsKey($pkgKey)) { continue }
            $seenPkgs[$pkgKey] = $dep.Value.resolved
            $nugetSummaryLines.Add("  - $($dep.Name) $($dep.Value.resolved) ($($dep.Value.type))")
            $pkgDir = Join-Path (Join-Path $projectRoot '.tools\nuget-packages') (Join-Path $pkgKey $dep.Value.resolved)
            if (Test-Path -LiteralPath $pkgDir) {
                $idx = 0
                Get-ChildItem -LiteralPath $pkgDir -Recurse -File -Filter '*LICENSE*' | ForEach-Object {
                    $idx++
                    $targetName = if ($idx -eq 1) { "$pkgKey-$($_.Name)" } else { "$pkgKey-$idx-$($_.Name)" }
                    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $payloadRoot ('licenses\' + $targetName)) -Force
                }
            }
        }
    }
}

@{ version = 1; ffmpeg = 'media/ffmpeg.exe'; native = 'capture/FragClips.CaptureNative.exe' } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $payloadRoot 'runtime-layout.json') -Encoding utf8

$nugetBlock = if ($nugetSummaryLines.Count -gt 0) { $nugetSummaryLines -join "`r`n" } else { '  (sin paquetes NuGet externos)' }
$noticesText = @"
FRAGCLIPS $($versionInfo.FullVersion) — ALPHA

Este paquete instala la aplicación gráfica, un runtime privado .NET y el motor multimedia local. No requiere SDK .NET ni las carpetas del proyecto. No inicia capturas ni instala drivers al terminar.

Distribución alpha autorizada por el titular del proyecto. Sin firma de código por elección del usuario. El código propio no recibe una licencia de código abierto por este documento. Esta entrega no certifica requisitos comerciales ni compatibilidad universal.

.NET/WPF: runtime privado 10.0.15, compilado con SDK $($tooling.dotnet.version). Microsoft, licencia MIT; avisos incluidos en licenses/.
Paquetes NuGet fijados (packages.lock.json):
$nugetBlock
FFmpeg $($tooling.ffmpeg.version): build LGPLv3 compartido, sin enable-gpl/nonfree. No está modificado; DLL separadas en media/. Licencia completa incluida en licenses/FFmpeg-LGPLv3.txt. Sitio: https://ffmpeg.org/legal.html
Origen del build: https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-12-04-12-45
Fuentes, recetas/parches y dependencias: $($sourceInfo.page)
Archivo de fuentes: $($sourceInfo.url)
SHA256 fuentes: $($sourceInfo.sha256)
Los binarios del proveedor no fueron modificados. Sus DLL están separadas y pueden reemplazarse por una compilación compatible. No se restringe la ingeniería inversa necesaria para depurar modificaciones de estos componentes.
Avisos de dependencias y paquetes: licenses/third-party/. Inventario de fuentes/avisos: licenses/inventory.json. Se conservan también avisos de opciones de las recetas que no son funciones de FragClips. Las condiciones de patentes, marcas y distribución comercial requieren revisión según el uso y jurisdicción.

Configuración/biblioteca: %LOCALAPPDATA%\FragClips. Clips: carpeta Vídeos\FragClips o destino elegido. Desinstalar conserva esos datos. No se incluyen clips personales ni símbolos PDB en el paquete.
"@
Set-Content -LiteralPath (Join-Path $payloadRoot 'THIRD-PARTY-NOTICES.txt') -Value $noticesText -Encoding utf8

$manifest = @{
    version        = 1
    productVersion = $versionInfo.NumericVersion
    fullVersion    = $versionInfo.FullVersion
    files          = @(
        Get-ChildItem -LiteralPath $payloadRoot -Recurse -File |
            Where-Object { $_.Name -ne 'package-manifest.json' } |
            Sort-Object FullName |
            ForEach-Object {
                @{
                    path   = (Get-RelativePathCompat $payloadRoot $_.FullName)
                    bytes  = $_.Length
                    sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
                }
            }
    )
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $payloadRoot 'package-manifest.json') -Encoding utf8

$msiDestination = if ($OutputMsi) {
    [IO.Path]::GetFullPath($OutputMsi)
} else {
    Join-Path $projectRoot ("artifacts\installers\FragClips-$($versionInfo.FullVersion).msi")
}
if ($Clean -and (Test-Path -LiteralPath $msiDestination)) {
    Remove-Item -LiteralPath $msiDestination -Force
}
& (Join-Path $PSScriptRoot 'New-Msi.ps1') -Payload $payloadRoot -Output $msiDestination -ProductVersion $versionInfo.NumericVersion
$msiSha256 = (Get-FileHash -LiteralPath $msiDestination -Algorithm SHA256).Hash.ToLowerInvariant()
"$msiSha256  $(Split-Path -Leaf $msiDestination)" | Set-Content -LiteralPath ($msiDestination + '.sha256') -Encoding ascii
