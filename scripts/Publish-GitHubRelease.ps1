param(
    [string]$Repo = 'yulianocuevas/FragClips',
    [string]$Target = 'main',
    [string]$NotesFile,
    [string]$Notes,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')

if (-not $SkipBuild) {
    & (Join-Path $PSScriptRoot 'Build-Package.ps1') -Clean
    if ($LASTEXITCODE -ne 0) { throw 'Falló Build-Package.ps1.' }
}

$versionInfo = Get-FragClipsVersion $projectRoot
$tag = 'v' + $versionInfo.FullVersion
$msiPath = Join-Path $projectRoot ("artifacts\installers\FragClips-$($versionInfo.FullVersion).msi")
$shaPath = $msiPath + '.sha256'
if (-not (Test-Path -LiteralPath $msiPath)) { throw "Falta el instalador: $msiPath" }
if (-not (Test-Path -LiteralPath $shaPath)) { throw "Falta el archivo SHA-256: $shaPath" }

$hash = (Get-FileHash -LiteralPath $msiPath -Algorithm SHA256).Hash.ToLowerInvariant()
$declaredHash = ((Get-Content -LiteralPath $shaPath -Raw).Trim() -split '\s+')[0]
if ($declaredHash -ne $hash) { throw 'El archivo SHA-256 no corresponde al instalador.' }
$targetCommit = & git rev-parse --verify ($Target + '^{commit}')
if ($LASTEXITCODE -ne 0) { throw 'Target debe resolver a un commit local verificado.' }
$ghArgs = @(
    'release', 'create', $tag,
    '--repo', $Repo,
    '--target', $targetCommit,
    '--title', "FragClips $tag",
    '--draft'
)
if ($NotesFile) {
    $ghArgs += @('--notes-file', (Resolve-Path -LiteralPath $NotesFile).Path)
} elseif ($Notes) {
    $ghArgs += @('--notes', ($Notes + "`n`n``SHA256: $hash``"))
} else {
    $ghArgs += @('--notes', "Nueva versión FragClips $tag.`n`n``SHA256: $hash``")
}
$ghArgs += @($msiPath, $shaPath)

& gh @ghArgs
if ($LASTEXITCODE -ne 0) { throw "Falló publicación de $tag en $Repo." }

# Keep the release out of /releases/latest until both assets are uploaded and verified.
$publishedJson = & gh release view $tag --repo $Repo --json assets
if ($LASTEXITCODE -ne 0) { throw 'No se pudo verificar el borrador; no se publica.' }
$assets = ($publishedJson | ConvertFrom-Json).assets
$installerAsset = @($assets | Where-Object { $_.name -eq (Split-Path -Leaf $msiPath) })
$checksumAsset = @($assets | Where-Object { $_.name -eq (Split-Path -Leaf $shaPath) })
if ($installerAsset.Count -ne 1 -or $checksumAsset.Count -ne 1 -or
    $installerAsset[0].size -ne (Get-Item -LiteralPath $msiPath).Length -or
    $installerAsset[0].digest -ne ('sha256:' + $hash)) {
    throw 'Los assets remotos no coinciden. El borrador se conserva para revisión.'
}
& gh release edit $tag --repo $Repo --draft=false --latest
if ($LASTEXITCODE -ne 0) { throw 'No se pudo activar la release verificada.' }
