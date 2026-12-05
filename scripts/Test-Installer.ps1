param([Parameter(Mandatory)][string]$Msi,[string]$PreviousMsi,[ValidatePattern('^[a-fA-F0-9]{32}$')][string]$TestIdentity)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$package = [IO.Path]::GetFullPath($Msi)
if (-not (Test-Path -LiteralPath $package)) { throw 'MSI inexistente.' }

$installer = New-Object -ComObject WindowsInstaller.Installer
function Com-Call($instance, [string]$name, [object[]]$arguments) {
    return $instance.GetType().InvokeMember($name, [Reflection.BindingFlags]::InvokeMethod, $null, $instance, $arguments)
}
function Com-Get($instance, [string]$name, [object[]]$arguments) {
    return $instance.GetType().InvokeMember($name, [Reflection.BindingFlags]::GetProperty, $null, $instance, $arguments)
}

# Read ProductCode and verify interactive wizard dialogs & shortcuts directly from MSI tables.
$productCode = $null
$db = Com-Call $installer 'OpenDatabase' @($package, 0)
function Query-Strings([string]$sql) {
    $list = [Collections.Generic.List[string]]::new()
    $v = Com-Call $db 'OpenView' @($sql)
    try {
        Com-Call $v 'Execute' @() | Out-Null
        while ($null -ne ($r = Com-Call $v 'Fetch' @())) {
            $list.Add([string](Com-Get $r 'StringData' @(1)))
            [Runtime.InteropServices.Marshal]::ReleaseComObject($r) | Out-Null
        }
    } finally {
        Com-Call $v 'Close' @() | Out-Null
        [Runtime.InteropServices.Marshal]::ReleaseComObject($v) | Out-Null
    }
    return $list
}
try {
    $codes = @(Query-Strings "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='ProductCode'")
    if ($codes.Count -ne 1) { throw 'No se encontró ProductCode en el MSI.' }
    $productCode = $codes[0]
    $testIds=@(Query-Strings "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='FRAGCLIPSTESTID'")
    if($TestIdentity){if($testIds.Count -ne 1 -or $testIds[0] -ne $TestIdentity){throw 'La identidad de prueba no coincide con el MSI.'}}
    elseif($testIds.Count -gt 0){throw 'El MSI aislado exige -TestIdentity explicita.'}

    $dialogs = Query-Strings 'SELECT `Dialog` FROM `Dialog`'
    foreach ($requiredDlg in @('WelcomeDlg', 'MaintenanceDlg', 'ProgressDlg', 'ExitDialog')) {
        if ($dialogs -notcontains $requiredDlg) { throw ('Falta diálogo interactivo en el MSI: ' + $requiredDlg) }
    }
    $shortcuts = Query-Strings 'SELECT `Shortcut` FROM `Shortcut`'
    foreach ($requiredShortcut in @('MainShortcut', 'DesktopShortcut')) {
        if ($shortcuts -notcontains $requiredShortcut) { throw ('Falta acceso directo en el MSI: ' + $requiredShortcut) }
    }
} finally {
    [Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null
}

$testRoot = Join-Path $projectRoot ('artifacts\install-check-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$installRoot = Join-Path $testRoot 'application'
$sentinel = Join-Path $testRoot 'saved-clip-sentinel.mp4'
'fixture de conservación; no es video de usuario' | Set-Content -LiteralPath $sentinel -Encoding utf8
$sentinelHash = (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash

function Product-State([string]$code = $productCode) { return $installer.GetType().InvokeMember('ProductState', [Reflection.BindingFlags]::GetProperty, $null, $installer, @($code)) }
function Run-Msi([string[]]$arguments) {
    $escaped = ($arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $start = New-Object System.Diagnostics.ProcessStartInfo((Join-Path $env:SystemRoot 'System32\msiexec.exe'))
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.Arguments = $escaped
    $process = [Diagnostics.Process]::Start($start)
    $process.WaitForExit()
    return $process.ExitCode
}

$installName=if($TestIdentity){'FragClips Test '+$TestIdentity.Substring(0,8)}else{'FragClips'}
$startMenuShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) ($installName+'\'+$installName+'.lnk')
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) ($installName+'.lnk')
if ((Product-State) -ne -1 -or (Test-Path -LiteralPath $startMenuShortcut) -or (Test-Path -LiteralPath $desktopShortcut)) {
    throw 'Ya existe una instalación o acceso de FragClips (Inicio o Escritorio); la prueba no los modifica.'
}
$result = @{ package = $package; productCode = $productCode; testRoot = $testRoot }
$previousCode = $null
if ($PreviousMsi) {
    $previousPackage = (Resolve-Path -LiteralPath $PreviousMsi).Path
    $previousDb = Com-Call $installer 'OpenDatabase' @($previousPackage, 0)
    $previousView = Com-Call $previousDb 'OpenView' @("SELECT ``Value`` FROM ``Property`` WHERE ``Property``='ProductCode'")
    try {
        Com-Call $previousView 'Execute' @() | Out-Null
        $previousRecord = Com-Call $previousView 'Fetch' @()
        $previousCode = [string](Com-Get $previousRecord 'StringData' @(1))
        if($TestIdentity){
            $identityView=Com-Call $previousDb 'OpenView' @("SELECT ``Value`` FROM ``Property`` WHERE ``Property``='FRAGCLIPSTESTID'")
            try{
                Com-Call $identityView 'Execute' @()|Out-Null
                $identityRecord=Com-Call $identityView 'Fetch' @()
                if(-not $identityRecord -or [string](Com-Get $identityRecord 'StringData' @(1)) -ne $TestIdentity){throw 'El MSI anterior no pertenece a esta prueba aislada.'}
            }finally{
                foreach($com in @($identityRecord,$identityView)){if($com){[Runtime.InteropServices.Marshal]::ReleaseComObject($com)|Out-Null}}
            }
        }
    } finally {
        foreach ($com in @($previousRecord,$previousView,$previousDb)) { if($com){[Runtime.InteropServices.Marshal]::ReleaseComObject($com)|Out-Null} }
    }
    if ($previousCode -eq $productCode -or (Product-State $previousCode) -ne -1) { throw 'El paquete anterior debe ser distinto y no estar instalado.' }
    $result.previousPackage = $previousPackage
    $result.previousProductCode = $previousCode
}
try {
    if ($previousCode) {
        $result.previousInstallExit = Run-Msi @('/i', $previousPackage, '/qn', '/norestart', 'LAUNCHAPP=0', ('INSTALLDIR=' + $installRoot), '/l*v', (Join-Path $testRoot 'previous-install.log'))
        if($result.previousInstallExit -notin @(0,3010)){throw 'Fallo instalar el paquete anterior de prueba.'}
        $upgradeMedia=Join-Path $installRoot 'upgrade-preserved.mp4'
        'medio propio para comprobar conservacion al actualizar'|Set-Content -LiteralPath $upgradeMedia -Encoding utf8
        $upgradeHash=(Get-FileHash -LiteralPath $upgradeMedia -Algorithm SHA256).Hash
        # Deliberately omit INSTALLDIR: maintenance must restore the previous custom location.
        $result.installExit = Run-Msi @('/i', $package, '/qn', '/norestart', 'LAUNCHAPP=0', '/l*v', (Join-Path $testRoot 'install.log'))
        $result.previousFinalState=Product-State $previousCode
        $result.upgradeMediaPreserved=(Test-Path -LiteralPath $upgradeMedia) -and (Get-FileHash -LiteralPath $upgradeMedia -Algorithm SHA256).Hash -eq $upgradeHash
        if($result.previousFinalState -ne -1 -or -not $result.upgradeMediaPreserved){throw 'Actualizacion no retiro el producto anterior o no conservo el medio.'}
    } else {
        $result.installExit = Run-Msi @('/i', $package, '/qn', '/norestart', 'LAUNCHAPP=0', ('INSTALLDIR=' + $installRoot), '/l*v', (Join-Path $testRoot 'install.log'))
    }
    if ($result.installExit -notin @(0, 3010)) { throw ('Instalación falló con ' + $result.installExit) }
    $result.installedState = Product-State
    if ($result.installedState -ne 5 -or -not (Test-Path -LiteralPath $startMenuShortcut) -or -not (Test-Path -LiteralPath $desktopShortcut)) {
        throw 'No se registró el producto o sus accesos en Inicio y Escritorio.'
    }
    $manifest = Get-Content -LiteralPath (Join-Path $installRoot 'package-manifest.json') -Raw | ConvertFrom-Json
    foreach ($file in $manifest.files) {
        $path = [IO.Path]::GetFullPath((Join-Path $installRoot $file.path))
        if (-not $path.StartsWith($installRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Manifest sale del directorio de prueba.' }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ne $file.sha256) { throw ('Hash instalado incorrecto: ' + $file.path) }
    }
    $result.verifiedFiles = $manifest.files.Count
    $result.startMenuShortcutCreated = $true
    $result.desktopShortcutCreated = $true
    $ownedFiles = @($manifest.files | ForEach-Object { $_.path }) + @('package-manifest.json')
    $userMediaDirectory = Join-Path $installRoot 'user-media'
    New-Item -ItemType Directory -Path $userMediaDirectory | Out-Null
    $userMedia = Join-Path $userMediaDirectory 'preserved.mp4'
    'media de prueba no perteneciente al instalador' | Set-Content -LiteralPath $userMedia -Encoding utf8
    $userMediaHash = (Get-FileHash -LiteralPath $userMedia -Algorithm SHA256).Hash
    Write-Host ('PASS: instalación real por usuario, wizard MSI, accesos en Inicio y Escritorio y ' + $manifest.files.Count + ' hashes.')
} finally {
    if ((Product-State) -eq 5) {
        $result.uninstallExit = Run-Msi @('/x', $productCode, '/qn', '/norestart', '/l*v', (Join-Path $testRoot 'uninstall.log'))
    }
    if ($previousCode -and (Product-State $previousCode) -eq 5) {
        $result.previousCleanupExit=Run-Msi @('/x',$previousCode,'/qn','/norestart','/l*v',(Join-Path $testRoot 'previous-cleanup.log'))
    }
    $result.finalProductState = Product-State
    $result.startMenuShortcutRemoved = -not (Test-Path -LiteralPath $startMenuShortcut)
    $result.desktopShortcutRemoved = -not (Test-Path -LiteralPath $desktopShortcut)
    $result.sentinelPreserved = (Get-FileHash -LiteralPath $sentinel -Algorithm SHA256).Hash -eq $sentinelHash
    if ($ownedFiles) {
        $result.remainingInstalledFiles = @($ownedFiles | Where-Object { Test-Path -LiteralPath (Join-Path $installRoot $_) })
        $result.allInstalledFilesRemoved = $result.remainingInstalledFiles.Count -eq 0
    }
    $result.userMediaInsidePreserved = $userMedia -and (Test-Path -LiteralPath $userMedia) -and (Get-FileHash -LiteralPath $userMedia -Algorithm SHA256).Hash -eq $userMediaHash
    $result | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $testRoot 'installer-check.json') -Encoding utf8
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer) | Out-Null
}
if ($result.uninstallExit -notin @(0, 3010) -or $result.finalProductState -ne -1 -or -not $result.startMenuShortcutRemoved -or -not $result.desktopShortcutRemoved -or -not $result.sentinelPreserved -or -not $result.allInstalledFilesRemoved -or -not $result.userMediaInsidePreserved) {
    throw 'Desinstalación o conservación no superaron las comprobaciones; revisar installer-check.json.'
}
Write-Host ('PASS: desinstalación retira todos los archivos instalados y ambos accesos (Inicio + Escritorio) conservando medios. Evidencia: ' + $testRoot)
