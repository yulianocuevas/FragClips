$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$dotnet=Join-Path $root '.tools\dotnet\dotnet.exe'
$app=Join-Path $root 'src\FragClips.App\bin\Debug\net10.0-windows\FragClips.App.dll'
if(-not(Test-Path -LiteralPath $app)){throw 'Compila primero con scripts/Build.ps1.'}
$start=[Diagnostics.ProcessStartInfo]::new($dotnet)
$start.ArgumentList.Add($app)
$start.UseShellExecute=$false
$start.CreateNoWindow=$true
$start.WorkingDirectory=$root
[Diagnostics.Process]::Start($start)|Out-Null
