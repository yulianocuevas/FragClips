param([ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')
Initialize-FragClipsTemp $projectRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Faltan Visual Studio Build Tools con C++ y Windows SDK.' }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $installation) { throw 'No se encontró compilador C++ x64.' }
$vcvars = Join-Path $installation 'VC\Auxiliary\Build\vcvars64.bat'
$bootstrapRoot = Join-Path $projectRoot '.tools\bootstrap'
New-Item -ItemType Directory -Path $bootstrapRoot -Force | Out-Null
$environmentScript = Join-Path $bootstrapRoot ("initialize-msvc-$PID-" + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.cmd')
try {
    @('@echo off', ('call "' + $vcvars + '" >nul'), 'if errorlevel 1 exit /b 1', 'set') |
        Set-Content -LiteralPath $environmentScript -Encoding ascii
    $environmentLines = & $env:ComSpec /d /c ('"' + $environmentScript + '"')
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo inicializar MSVC.' }
} finally {
    if (Test-Path -LiteralPath $environmentScript) { Remove-Item -LiteralPath $environmentScript -Force -ErrorAction SilentlyContinue }
}
foreach ($line in $environmentLines) {
    if ($line -match '^(PATH|INCLUDE|LIB|LIBPATH)=(.*)$') {
        [Environment]::SetEnvironmentVariable($Matches[1], $Matches[2], 'Process')
    }
}
$sourceRoot = Join-Path $projectRoot 'src\FragClips.CaptureNative'
$outputRoot = Join-Path $projectRoot ('artifacts\native\' + $Configuration)
$symbolsRoot = Join-Path $projectRoot ('artifacts\symbols\native\' + $Configuration)
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null
New-Item -ItemType Directory -Path $symbolsRoot -Force | Out-Null
$sources = Get-ChildItem -LiteralPath $sourceRoot -Filter '*.cpp' | ForEach-Object FullName
$pdbPath = Join-Path $symbolsRoot 'FragClips.CaptureNative.pdb'
$arguments = @(
    '/nologo','/MP4','/std:c++20','/EHsc','/W4','/WX','/permissive-','/utf-8','/MT',
    '/GS','/sdl','/guard:cf','/Zi',
    '/external:anglebrackets','/external:W0',
    '/DUNICODE','/D_UNICODE','/DWIN32_LEAN_AND_MEAN','/DNOMINMAX',
    ('/Fe:' + (Join-Path $outputRoot 'FragClips.CaptureNative.exe')),
    ('/Fo:' + $outputRoot + '\'),
    ('/Fd:' + (Join-Path $symbolsRoot 'vc140.pdb'))
)
if ($Configuration -eq 'Release') { $arguments += '/O2' } else { $arguments += '/Od' }
$linkArgs = @(
    '/DEBUG',('/PDB:' + $pdbPath),
    '/DYNAMICBASE','/HIGHENTROPYVA','/NXCOMPAT','/GUARD:CF','/CETCOMPAT','/DEPENDENTLOADFLAG:0x800',
    'd3d11.lib','dxgi.lib','windowsapp.lib','runtimeobject.lib','ole32.lib','uuid.lib',
    'user32.lib','gdi32.lib','mmdevapi.lib','winmm.lib','advapi32.lib'
)
& cl.exe @arguments @sources /link @linkArgs
if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación nativa.' }
Write-Host "Motor de captura nativo: $outputRoot\FragClips.CaptureNative.exe (símbolos: $pdbPath)"
