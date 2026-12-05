param(
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Output,
    [string]$ProductVersion,
    [string]$ReuseCabinet,
    [switch]$KeepWorkDir,
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$TestIdentity
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ProductVersion) {
    $ProductVersion = (Get-FragClipsVersion $projectRoot).NumericVersion
}

$payloadRoot = [IO.Path]::GetFullPath($Payload)
$outputFile = [IO.Path]::GetFullPath($Output)
$iconFile = Join-Path $projectRoot 'src\FragClips.App\Assets\FragClips.ico'
if (-not (Test-Path -LiteralPath (Join-Path $payloadRoot 'runtime-layout.json'))) { throw 'Payload incompleto.' }
if (-not (Test-Path -LiteralPath $iconFile)) { throw 'Falta el icono src/FragClips.App/Assets/FragClips.ico.' }
if (Test-Path -LiteralPath $outputFile) { throw 'No se sobrescribe un MSI existente.' }
New-Item -ItemType Directory -Path (Split-Path $outputFile -Parent) -Force | Out-Null

$workRoot = Join-Path (Split-Path $outputFile -Parent) ('msi-work-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workRoot -Force | Out-Null
$files = @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | Sort-Object FullName)
if ($files.Count -gt 30000) { throw 'Demasiados archivos para este autor de MSI.' }
foreach ($f in $files) {
    if ($f.FullName.Contains('%')) { throw ('La ruta contiene % no soportado por makecab: ' + $f.FullName) }
}

function Stable-Guid([string]$text) {
    $namespace = if($TestIdentity){'FragClips/msi/test/'+$TestIdentity+'/'}else{'FragClips/msi/'}
    $digest = Get-Sha256BytesCompat ([Text.Encoding]::UTF8.GetBytes($namespace + $text))
    $guidBytes = New-Object byte[] 16
    [Array]::Copy($digest, 0, $guidBytes, 0, 16)
    return '{' + (New-Object System.Guid (,$guidBytes)).ToString().ToUpperInvariant() + '}'
}
function Com-Call($instance, [string]$name, [object[]]$arguments) {
    try { return $instance.GetType().InvokeMember($name, [Reflection.BindingFlags]::InvokeMethod, $null, $instance, $arguments) }
    catch { throw ('MSI COM method ' + $name + ': ' + $_.Exception.Message) }
}
function Com-Set($instance, [string]$name, [object[]]$arguments) {
    try { $instance.GetType().InvokeMember($name, [Reflection.BindingFlags]::SetProperty, $null, $instance, $arguments) | Out-Null }
    catch { throw ('MSI COM property ' + $name + ' [' + (($arguments | ForEach-Object { $_.GetType().Name }) -join ',') + ']: ' + $_.Exception.Message) }
}
function Com-Get($instance, [string]$name, [object[]]$arguments) {
    try { return $instance.GetType().InvokeMember($name, [Reflection.BindingFlags]::GetProperty, $null, $instance, $arguments) }
    catch { throw ('MSI COM get ' + $name + ': ' + $_.Exception.Message) }
}

$manifestFile = Join-Path $payloadRoot 'package-manifest.json'
$contentFingerprint = if (Test-Path -LiteralPath $manifestFile) {
    (Get-FileHash -LiteralPath $manifestFile -Algorithm SHA256).Hash
} else {
    $ProductVersion + '/' + $files.Count
}
$productCode = Stable-Guid ('product/' + $ProductVersion + '/' + $contentFingerprint)
$packageCode = Stable-Guid ('package/' + $ProductVersion + '/' + $contentFingerprint)
$upgradeCode = Stable-Guid 'upgrade'
$registryRoot = if($TestIdentity){'Software\FragClips.Tests\'+$TestIdentity}else{'Software\FragClips'}
$installName = if($TestIdentity){'FragClips Test '+$TestIdentity.Substring(0,8)}else{'FragClips'}

$installer = $null; $database = $null; $streamView = $null; $streamRecord = $null; $summary = $null
try {
    if ($ReuseCabinet) {
        if (-not [IO.Path]::IsPathFullyQualified($ReuseCabinet) -or -not (Test-Path -LiteralPath $ReuseCabinet)) { throw 'Cabinet de cache inexistente.' }
        $verifyRoot = Join-Path $workRoot 'cabinet-check'
        New-Item -ItemType Directory -Path $verifyRoot | Out-Null
        $expandStart = New-Object System.Diagnostics.ProcessStartInfo((Join-Path $env:SystemRoot 'System32\expand.exe'))
        $expandStart.UseShellExecute = $false; $expandStart.CreateNoWindow = $true
        $expandStart.RedirectStandardOutput = $true; $expandStart.RedirectStandardError = $true
        $expandStart.Arguments = ('-F:* "' + $ReuseCabinet + '" "' + $verifyRoot + '"')
        $expandProcess = [Diagnostics.Process]::Start($expandStart)
        $expandOutput = $expandProcess.StandardOutput.ReadToEndAsync()
        $expandErrors = $expandProcess.StandardError.ReadToEndAsync()
        $expandProcess.WaitForExit()
        $expandOutput.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $workRoot 'cabinet-check.log')
        $expandError = $expandErrors.GetAwaiter().GetResult()
        if ($expandProcess.ExitCode -ne 0) { throw ('Cache CAB no se pudo verificar: ' + $expandError) }
        if (@(Get-ChildItem -LiteralPath $verifyRoot -File).Count -ne $files.Count) { throw 'La cache CAB no coincide con el numero de archivos.' }
        for ($i = 0; $i -lt $files.Count; $i++) {
            $cached = Join-Path $verifyRoot ('F' + ($i + 1).ToString('D5'))
            if (-not (Test-Path -LiteralPath $cached) -or (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $files[$i].FullName -Algorithm SHA256).Hash) {
                throw ('Cache CAB no coincide con ' + $files[$i].Name)
            }
        }
        Copy-Item -LiteralPath $ReuseCabinet -Destination (Join-Path $workRoot 'payload.cab')
    }

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = Com-Call $installer 'OpenDatabase' @($outputFile, 3)

    function Sql([string]$sql) {
        $view = Com-Call $database 'OpenView' @($sql)
        try { Com-Call $view 'Execute' @() | Out-Null }
        finally { Com-Call $view 'Close' @() | Out-Null; [Runtime.InteropServices.Marshal]::ReleaseComObject($view) | Out-Null }
    }
    function Insert([string]$table, [string[]]$columns, [object[]]$values) {
        $quotedColumns = ($columns | ForEach-Object { '`' + $_ + '`' }) -join ','
        $marks = ($columns | ForEach-Object { '?' }) -join ','
        $sql = 'INSERT INTO `' + $table + '` (' + $quotedColumns + ') VALUES (' + $marks + ')'
        $view = Com-Call $database 'OpenView' @($sql)
        $record = Com-Call $installer 'CreateRecord' @($values.Count)
        try {
            for ($i = 0; $i -lt $values.Count; $i++) {
                if ($null -eq $values[$i]) { continue }
                if ($values[$i] -is [int]) { Com-Set $record 'IntegerData' @(($i + 1), $values[$i]) }
                else { Com-Set $record 'StringData' @(($i + 1), [string]$values[$i]) }
            }
            Com-Call $view 'Execute' @($record) | Out-Null
        } finally {
            Com-Call $view 'Close' @() | Out-Null
            [Runtime.InteropServices.Marshal]::ReleaseComObject($record) | Out-Null
            [Runtime.InteropServices.Marshal]::ReleaseComObject($view) | Out-Null
        }
    }

    # Core MSI tables
    Sql 'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) LOCALIZABLE PRIMARY KEY `Property`)'
    Sql 'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)'
    Sql 'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)'
    Sql 'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)'
    Sql 'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`,`Component_`)'
    Sql 'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` SHORT NOT NULL PRIMARY KEY `File`)'
    Sql 'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` SHORT NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)'
    Sql 'CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)'
    Sql 'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(255) NOT NULL, `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72) PRIMARY KEY `Shortcut`)'
    Sql 'CREATE TABLE `Icon` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)'
    Sql 'CREATE TABLE `RemoveFile` (`FileKey` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) LOCALIZABLE, `DirProperty` CHAR(72) NOT NULL, `InstallMode` SHORT NOT NULL PRIMARY KEY `FileKey`)'
    Sql 'CREATE TABLE `MsiFileHash` (`File_` CHAR(72) NOT NULL, `Options` SHORT NOT NULL, `HashPart1` LONG NOT NULL, `HashPart2` LONG NOT NULL, `HashPart3` LONG NOT NULL, `HashPart4` LONG NOT NULL PRIMARY KEY `File_`)'
    Sql 'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`,`VersionMin`,`VersionMax`,`Language`,`Attributes`)'
    Sql 'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)'
    Sql 'CREATE TABLE `AppSearch` (`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`,`Signature_`)'
    Sql 'CREATE TABLE `RegLocator` (`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`)'
    Sql 'CREATE TABLE `Signature` (`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`)'
    Sql 'CREATE TABLE `CompLocator` (`Signature_` CHAR(72) NOT NULL, `ComponentId` CHAR(38) NOT NULL, `Type` SHORT PRIMARY KEY `Signature_`)'
    Sql 'CREATE TABLE `IniLocator` (`Signature_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `Section` CHAR(96) NOT NULL, `Key` CHAR(128) NOT NULL, `Field` SHORT, `Type` SHORT PRIMARY KEY `Signature_`)'
    Sql 'CREATE TABLE `DrLocator` (`Signature_` CHAR(72) NOT NULL, `Parent` CHAR(72), `Path` CHAR(255), `Depth` SHORT PRIMARY KEY `Signature_`,`Parent`,`Path`)'

    # Interactive UI Wizard tables (skipped automatically in silent /qn installs)
    Sql 'CREATE TABLE `Dialog` (`Dialog` CHAR(72) NOT NULL, `HCentering` SHORT NOT NULL, `VCentering` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Title` CHAR(128) LOCALIZABLE, `Control_First` CHAR(50) NOT NULL, `Control_Default` CHAR(50), `Control_Cancel` CHAR(50) PRIMARY KEY `Dialog`)'
    Sql 'CREATE TABLE `Control` (`Dialog_` CHAR(72) NOT NULL, `Control` CHAR(50) NOT NULL, `Type` CHAR(20) NOT NULL, `X` SHORT NOT NULL, `Y` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Property` CHAR(50), `Text` CHAR(0) LOCALIZABLE, `Control_Next` CHAR(50), `Help` CHAR(50) LOCALIZABLE PRIMARY KEY `Dialog_`,`Control`)'
    Sql 'CREATE TABLE `ControlEvent` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Argument` CHAR(255) NOT NULL, `Condition` CHAR(255), `Ordering` SHORT PRIMARY KEY `Dialog_`,`Control_`,`Event`,`Argument`,`Condition`)'
    Sql 'CREATE TABLE `ControlCondition` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Action` CHAR(50) NOT NULL, `Condition` CHAR(255) NOT NULL PRIMARY KEY `Dialog_`,`Control_`,`Action`,`Condition`)'
    Sql 'CREATE TABLE `EventMapping` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Attribute` CHAR(50) NOT NULL PRIMARY KEY `Dialog_`,`Control_`,`Event`)'
    Sql 'CREATE TABLE `TextStyle` (`TextStyle` CHAR(72) NOT NULL, `FaceName` CHAR(32) NOT NULL, `Size` SHORT NOT NULL, `Color` LONG, `StyleBits` SHORT PRIMARY KEY `TextStyle`)'
    Sql 'CREATE TABLE `ActionText` (`Action` CHAR(72) NOT NULL, `Description` CHAR(0) LOCALIZABLE, `Template` CHAR(0) LOCALIZABLE PRIMARY KEY `Action`)'
    Sql 'CREATE TABLE `UIText` (`Key` CHAR(72) NOT NULL, `Text` CHAR(255) LOCALIZABLE PRIMARY KEY `Key`)'
    Sql 'CREATE TABLE `CheckBox` (`Property` CHAR(72) NOT NULL, `Value` CHAR(64) PRIMARY KEY `Property`)'
    Sql 'CREATE TABLE `CustomAction` (`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72), `Target` CHAR(255) PRIMARY KEY `Action`)'

    foreach ($table in @('InstallExecuteSequence', 'InstallUISequence', 'AdminExecuteSequence', 'AdminUISequence')) {
        Sql ('CREATE TABLE `' + $table + '` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)')
    }

    # Embed FragClips.ico in Icon table for Shortcuts, Add/Remove Programs, and Installer dialogs
    $iconView = Com-Call $database 'OpenView' @('SELECT `Name`,`Data` FROM `Icon`')
    $iconRec = Com-Call $installer 'CreateRecord' @(2)
    try {
        Com-Call $iconView 'Execute' @() | Out-Null
        Com-Set $iconRec 'StringData' @(1, 'FragClipsIcon.exe')
        Com-Call $iconRec 'SetStream' @(2, [string]$iconFile) | Out-Null
        Com-Call $iconView 'Modify' @(1, $iconRec) | Out-Null
    } finally {
        Com-Call $iconView 'Close' @() | Out-Null
        [Runtime.InteropServices.Marshal]::ReleaseComObject($iconRec) | Out-Null
        [Runtime.InteropServices.Marshal]::ReleaseComObject($iconView) | Out-Null
    }

    $properties = @{
        ProductCode            = $productCode
        UpgradeCode            = $upgradeCode
        ProductName            = $(if($TestIdentity){$installName}else{'FragClips Alpha'})
        ProductVersion         = $ProductVersion
        ProductLanguage        = '3082'
        Manufacturer           = 'FragClips Project'
        INSTALLLEVEL           = '1'
        ARPNOMODIFY            = '1'
        ARPPRODUCTICON         = 'FragClipsIcon.exe'
        ARPCOMMENTS            = 'Aplicacion local de captura Instant Replay, biblioteca y editor.'
        MSIINSTALLPERUSER      = '1'
        DefaultUIFont          = 'DefaultFont'
        LAUNCHAPP              = '1'
        SecureCustomProperties = 'INSTALLDIR;OLDPRODUCTS;NEWERPRODUCTFOUND'
    }
    foreach ($pair in $properties.GetEnumerator()) { Insert 'Property' @('Property', 'Value') @($pair.Key, $pair.Value) }
    if($TestIdentity){Insert 'Property' @('Property','Value') @('FRAGCLIPSTESTID',$TestIdentity)}
    Insert 'Upgrade' @('UpgradeCode', 'VersionMin', 'VersionMax', 'Language', 'Attributes', 'Remove', 'ActionProperty') @($upgradeCode, '0.0.0', $ProductVersion, $null, 769, $null, 'OLDPRODUCTS')
    Insert 'Upgrade' @('UpgradeCode', 'VersionMin', 'VersionMax', 'Language', 'Attributes', 'Remove', 'ActionProperty') @($upgradeCode, $ProductVersion, $null, $null, 2, $null, 'NEWERPRODUCTFOUND')
    Insert 'LaunchCondition' @('Condition', 'Description') @('NOT NEWERPRODUCTFOUND', 'Ya existe una version mas reciente de FragClips. Usa esa version o desinstalala antes de continuar.')
    Insert 'AppSearch' @('Property', 'Signature_') @('INSTALLDIR', 'SavedInstallPath')
    Insert 'RegLocator' @('Signature_', 'Root', 'Key', 'Name', 'Type') @('SavedInstallPath', 1, $registryRoot, 'InstallPath', 18)

    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('TARGETDIR', $null, 'SourceDir')
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('LocalAppDataFolder', 'TARGETDIR', '.')
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('ProgramsDir', 'LocalAppDataFolder', 'Programs')
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('INSTALLDIR', 'ProgramsDir', $installName)
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('ProgramMenuFolder', 'TARGETDIR', '.')
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('FragClipsMenu', 'ProgramMenuFolder', $installName)
    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @('DesktopFolder', 'TARGETDIR', '.')
    Insert 'Feature' @('Feature', 'Title', 'Description', 'Display', 'Level', 'Directory_', 'Attributes') @('Main', 'FragClips', 'Aplicacion grafica, runtime y captura local', 1, 1, 'INSTALLDIR', 0)

    $directories = @{ '.' = 'INSTALLDIR' }
    $ddf = [Collections.Generic.List[string]]::new()
    foreach ($line in @('.OPTION EXPLICIT', '.Set CabinetNameTemplate=payload.cab', ('.Set DiskDirectoryTemplate="' + $workRoot + '"'), '.Set Cabinet=on', '.Set Compress=on', '.Set CompressionType=MSZIP', '.Set MaxDiskSize=0')) {
        $ddf.Add($line)
    }

    $sequence = 0
    $mainFile = $null
    foreach ($file in $files) {
        $sequence++
        $key = 'F' + $sequence.ToString('D5')
        $component = 'C' + $sequence.ToString('D5')
        $registry = 'R' + $sequence.ToString('D5')
        $relative = Get-RelativePathCompat $payloadRoot $file.FullName
        $relativeDirectory = [IO.Path]::GetDirectoryName($relative)
        if (-not $relativeDirectory) { $relativeDirectory = '.' }
        if (-not $directories.ContainsKey($relativeDirectory)) {
            $parts = $relativeDirectory.Split([IO.Path]::DirectorySeparatorChar)
            $accumulated = ''; $parent = 'INSTALLDIR'
            foreach ($part in $parts) {
                $accumulated = if ($accumulated) { Join-Path $accumulated $part } else { $part }
                if (-not $directories.ContainsKey($accumulated)) {
                    $directoryId = 'D' + (Stable-Guid ('directory/' + $accumulated)).Replace('{', '').Replace('}', '').Replace('-', '')
                    $directories[$accumulated] = $directoryId
                    Insert 'Directory' @('Directory', 'Directory_Parent', 'DefaultDir') @($directoryId, $parent, $part)
                }
                $parent = $directories[$accumulated]
            }
        }
        Insert 'Component' @('Component', 'ComponentId', 'Directory_', 'Attributes', 'KeyPath') @($component, (Stable-Guid ('file/' + $relative)), $directories[$relativeDirectory], 260, $registry)
        Insert 'FeatureComponents' @('Feature_', 'Component_') @('Main', $component)
        Insert 'Registry' @('Registry', 'Root', 'Key', 'Name', 'Value', 'Component_') @($registry, 1, ($registryRoot+'\Components'), $key, ('[#' + $key + ']'), $component)

        $fileVersion = $null
        if ($file.Extension -in @('.exe', '.dll')) {
            try {
                $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName)
                if ($vi.FileMajorPart -gt 0 -or $vi.FileMinorPart -gt 0 -or $vi.FileBuildPart -gt 0 -or $vi.FilePrivatePart -gt 0) {
                    $fileVersion = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart).$($vi.FilePrivatePart)"
                }
            } catch { }
        }
        Insert 'File' @('File', 'Component_', 'FileName', 'FileSize', 'Version', 'Attributes', 'Sequence') @($key, $component, ($key + '.DAT|' + $file.Name), [int]$file.Length, $fileVersion, 16384, $sequence)
        if ($null -eq $fileVersion) {
            $md5 = Get-Md5BytesCompat ([IO.File]::ReadAllBytes($file.FullName))
            Insert 'MsiFileHash' @('File_', 'Options', 'HashPart1', 'HashPart2', 'HashPart3', 'HashPart4') @($key, 0, [BitConverter]::ToInt32($md5, 0), [BitConverter]::ToInt32($md5, 4), [BitConverter]::ToInt32($md5, 8), [BitConverter]::ToInt32($md5, 12))
        }
        $ddf.Add('"' + $file.FullName + '" ' + $key)
        if ($relative -eq 'FragClips.App.exe') { $mainFile = $key }
    }
    if (-not $mainFile) { throw 'Falta el ejecutable grafico.' }

    # Shortcuts Component: Start Menu + Desktop shortcuts with FragClips icon
    Insert 'Component' @('Component', 'ComponentId', 'Directory_', 'Attributes', 'KeyPath') @('Shortcuts', (Stable-Guid 'shortcuts'), 'INSTALLDIR', 260, 'InstallMarker')
    Insert 'FeatureComponents' @('Feature_', 'Component_') @('Main', 'Shortcuts')
    Insert 'Registry' @('Registry', 'Root', 'Key', 'Name', 'Value', 'Component_') @('InstallMarker', 1, $registryRoot, 'InstallPath', '[INSTALLDIR]', 'Shortcuts')
    Insert 'Shortcut' @('Shortcut', 'Directory_', 'Name', 'Component_', 'Target', 'Description', 'Icon_', 'IconIndex', 'ShowCmd', 'WkDir') @('MainShortcut', 'FragClipsMenu', $installName, 'Shortcuts', ('[#' + $mainFile + ']'), 'FragClips - captura Instant Replay y edicion', 'FragClipsIcon.exe', 0, 1, 'INSTALLDIR')
    Insert 'Shortcut' @('Shortcut', 'Directory_', 'Name', 'Component_', 'Target', 'Description', 'Icon_', 'IconIndex', 'ShowCmd', 'WkDir') @('DesktopShortcut', 'DesktopFolder', $installName, 'Shortcuts', ('[#' + $mainFile + ']'), 'FragClips - captura Instant Replay y edicion', 'FragClipsIcon.exe', 0, 1, 'INSTALLDIR')
    Insert 'RemoveFile' @('FileKey', 'Component_', 'DirProperty', 'InstallMode') @('RemoveMenu', 'Shortcuts', 'FragClipsMenu', 2)
    Insert 'Media' @('DiskId', 'LastSequence', 'Cabinet') @(1, $sequence, '#payload.cab')

    # Custom Action to launch FragClips after interactive installation (Type 210 = Installed File 18 + Async 64 + Continue 128)
    Insert 'CustomAction' @('Action', 'Type', 'Source', 'Target') @('LaunchFragClips', 210, $mainFile, '')

    # Typography & localized status messages for interactive MSI wizard
    Insert 'TextStyle' @('TextStyle', 'FaceName', 'Size', 'Color', 'StyleBits') @('DefaultFont', 'Segoe UI', 9, 0, 0)
    Insert 'TextStyle' @('TextStyle', 'FaceName', 'Size', 'Color', 'StyleBits') @('TitleFont', 'Segoe UI', 13, 0, 1)
    Insert 'TextStyle' @('TextStyle', 'FaceName', 'Size', 'Color', 'StyleBits') @('BoldFont', 'Segoe UI', 9, 0, 1)

    foreach ($at in @(
        @('CostInitialize', 'Calculando requisitos de espacio...', $null),
        @('CostFinalize', 'Calculando requisitos de espacio...', $null),
        @('InstallValidate', 'Validando instalacion...', $null),
        @('RemoveExistingProducts', 'Actualizando version anterior de FragClips...', $null),
        @('InstallFiles', 'Copiando archivos de FragClips...', 'Archivo: [1]'),
        @('CreateShortcuts', 'Creando accesos directos en el Escritorio y Menu Inicio...', 'Acceso: [1]'),
        @('WriteRegistryValues', 'Registrando FragClips para tu usuario...', $null),
        @('RemoveFiles', 'Eliminando archivos de FragClips...', 'Archivo: [1]'),
        @('RemoveShortcuts', 'Eliminando accesos directos...', 'Acceso: [1]')
    )) { Insert 'ActionText' @('Action', 'Description', 'Template') @($at[0], $at[1], $at[2]) }
    Insert 'UIText' @('Key', 'Text') @('bytes', 'bytes')
    Insert 'UIText' @('Key', 'Text') @('KB', 'KB')
    Insert 'UIText' @('Key', 'Text') @('MB', 'MB')
    Insert 'UIText' @('Key', 'Text') @('GB', 'GB')
    Insert 'CheckBox' @('Property', 'Value') @('LAUNCHAPP', '1')

    # Dialog 1: WelcomeDlg (shown on fresh install when double-clicking MSI)
    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('WelcomeDlg', 50, 50, 370, 235, 3, 'Instalador de FragClips Alpha', 'InstallBtn', 'InstallBtn', 'CancelBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'AppIcon', 'Icon', 20, 18, 32, 32, 5242881, $null, 'FragClipsIcon.exe', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'Title', 'Text', 64, 18, 286, 24, 196611, $null, '{\TitleFont}Bienvenido a FragClips Alpha', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'Subtitle', 'Text', 64, 40, 286, 16, 196611, $null, 'Captura Instant Replay, biblioteca y editor local para Windows.', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'TopLine', 'Line', 0, 64, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'Body', 'Text', 24, 78, 322, 102, 196611, $null, "Este asistente instalara FragClips para tu usuario (sin permisos de administrador):`r`n`r`n  - Carpeta: %LOCALAPPDATA%\Programs\FragClips`r`n  - Accesos directos: Escritorio y Menu Inicio`r`n  - Privacidad: 100% local, sin cuenta, sin drivers ni capturas al abrir.`r`n`r`nPulsa Instalar para continuar.", $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'BottomLine', 'Line', 0, 194, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'InstallBtn', 'PushButton', 214, 204, 68, 20, 3, $null, '&Instalar', 'CancelBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('WelcomeDlg', 'CancelBtn', 'PushButton', 288, 204, 68, 20, 3, $null, '&Cancelar', 'InstallBtn')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('WelcomeDlg', 'InstallBtn', 'EndDialog', 'Return', '1', 1)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('WelcomeDlg', 'CancelBtn', 'EndDialog', 'Exit', '1', 1)

    # Dialog 2: MaintenanceDlg (shown when double-clicking MSI if already installed)
    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('MaintenanceDlg', 50, 50, 370, 220, 3, 'Mantenimiento de FragClips Alpha', 'RepairBtn', 'RepairBtn', 'CancelBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'AppIcon', 'Icon', 20, 18, 32, 32, 5242881, $null, 'FragClipsIcon.exe', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'Title', 'Text', 64, 22, 286, 24, 196611, $null, '{\TitleFont}FragClips ya esta instalado', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'TopLine', 'Line', 0, 62, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'Body', 'Text', 24, 78, 322, 86, 196611, $null, "Elige si deseas reparar la instalacion actual o desinstalar FragClips.`r`n`r`nDesinstalar retirara la aplicacion y sus accesos directos, pero conservara todos tus clips guardados y tu biblioteca local.", $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'BottomLine', 'Line', 0, 178, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'RepairBtn', 'PushButton', 132, 188, 72, 20, 3, $null, '&Reparar', 'RemoveBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'RemoveBtn', 'PushButton', 210, 188, 72, 20, 3, $null, '&Desinstalar', 'CancelBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('MaintenanceDlg', 'CancelBtn', 'PushButton', 288, 188, 68, 20, 3, $null, '&Cancelar', 'RepairBtn')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'RepairBtn', 'ReinstallMode', 'omus', '1', 1)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'RepairBtn', 'Reinstall', 'ALL', '1', 2)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'RepairBtn', 'EndDialog', 'Return', '1', 3)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'RemoveBtn', 'Remove', 'ALL', '1', 1)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'RemoveBtn', 'EndDialog', 'Return', '1', 2)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('MaintenanceDlg', 'CancelBtn', 'EndDialog', 'Exit', '1', 1)

    # Dialog 3: ProgressDlg (modeless progress window during installation)
    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('ProgressDlg', 50, 50, 370, 180, 1, 'Instalando FragClips Alpha...', 'CancelBtn', 'CancelBtn', 'CancelBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'AppIcon', 'Icon', 20, 16, 32, 32, 5242881, $null, 'FragClipsIcon.exe', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'Title', 'Text', 64, 20, 286, 22, 196611, $null, '{\TitleFont}Aplicando cambios de FragClips...', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'TopLine', 'Line', 0, 56, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'StatusText', 'Text', 24, 74, 322, 18, 196611, $null, 'Preparando instalacion...', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'Bar', 'ProgressBar', 24, 98, 322, 14, 65537, $null, 'Progreso', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'BottomLine', 'Line', 0, 138, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ProgressDlg', 'CancelBtn', 'PushButton', 288, 148, 68, 20, 3, $null, '&Cancelar', 'CancelBtn')
    Insert 'EventMapping' @('Dialog_', 'Control_', 'Event', 'Attribute') @('ProgressDlg', 'StatusText', 'ActionText', 'Text')
    Insert 'EventMapping' @('Dialog_', 'Control_', 'Event', 'Attribute') @('ProgressDlg', 'Bar', 'SetProgress', 'Progress')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('ProgressDlg', 'CancelBtn', 'EndDialog', 'Exit', '1', 1)

    # Dialog 4: ExitDialog (sequence -1: clear confirmation + optional "Abrir FragClips al finalizar")
    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('ExitDialog', 50, 50, 370, 225, 3, 'FragClips Alpha - Completado', 'FinishBtn', 'FinishBtn', 'FinishBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'AppIcon', 'Icon', 20, 18, 32, 32, 5242881, $null, 'FragClipsIcon.exe', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'Title', 'Text', 64, 22, 286, 24, 196611, $null, '{\TitleFont}Instalacion completada', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'TopLine', 'Line', 0, 62, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'InstallBody', 'Text', 24, 78, 322, 72, 196611, $null, "FragClips se instalo correctamente.`r`n`r`nSe crearon accesos directos en tu Escritorio y en el Menu Inicio.`r`nPuedes abrir FragClips ahora mismo o desde el icono de tu Escritorio.", $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'UninstallBody', 'Text', 24, 78, 322, 72, 196611, $null, "FragClips se desinstalo correctamente.`r`n`r`nTus clips guardados y tu configuracion local se conservaron intactos.", $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'LaunchCheck', 'CheckBox', 24, 156, 220, 18, 3, 'LAUNCHAPP', 'Abrir FragClips al finalizar', 'FinishBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'BottomLine', 'Line', 0, 184, 370, 0, 1, $null, $null, $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('ExitDialog', 'FinishBtn', 'PushButton', 284, 194, 72, 20, 3, $null, '&Finalizar', 'LaunchCheck')
    Insert 'ControlCondition' @('Dialog_', 'Control_', 'Action', 'Condition') @('ExitDialog', 'InstallBody', 'Hide', 'REMOVE="ALL"')
    Insert 'ControlCondition' @('Dialog_', 'Control_', 'Action', 'Condition') @('ExitDialog', 'UninstallBody', 'Hide', 'NOT (REMOVE="ALL")')
    Insert 'ControlCondition' @('Dialog_', 'Control_', 'Action', 'Condition') @('ExitDialog', 'LaunchCheck', 'Hide', 'REMOVE="ALL"')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('ExitDialog', 'FinishBtn', 'DoAction', 'LaunchFragClips', 'LAUNCHAPP=1 AND NOT REMOVE="ALL"', 1)
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('ExitDialog', 'FinishBtn', 'EndDialog', 'Return', '1', 2)

    # Dialog 5 & 6: UserExit (-2) and FatalError (-3)
    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('UserExit', 50, 50, 340, 165, 3, 'FragClips Alpha - Cancelado', 'CloseBtn', 'CloseBtn', 'CloseBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('UserExit', 'Title', 'Text', 24, 20, 290, 22, 196611, $null, '{\TitleFont}Instalacion cancelada', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('UserExit', 'Body', 'Text', 24, 52, 290, 56, 196611, $null, 'La instalacion de FragClips se cancelo antes de completarse. No se realizaron cambios en el equipo.', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('UserExit', 'CloseBtn', 'PushButton', 252, 130, 68, 20, 3, $null, '&Cerrar', 'CloseBtn')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('UserExit', 'CloseBtn', 'EndDialog', 'Return', '1', 1)

    Insert 'Dialog' @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') @('FatalError', 50, 50, 340, 165, 3, 'FragClips Alpha - Error', 'CloseBtn', 'CloseBtn', 'CloseBtn')
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('FatalError', 'Title', 'Text', 24, 20, 290, 22, 196611, $null, '{\TitleFont}No se pudo completar la instalacion', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('FatalError', 'Body', 'Text', 24, 52, 290, 56, 196611, $null, 'Ocurrio un error inesperado durante la instalacion. Cierra FragClips si esta abierto e intenta nuevamente.', $null)
    Insert 'Control' @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next') @('FatalError', 'CloseBtn', 'PushButton', 252, 130, 68, 20, 3, $null, '&Cerrar', 'CloseBtn')
    Insert 'ControlEvent' @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') @('FatalError', 'CloseBtn', 'EndDialog', 'Return', '1', 1)

    # Sequences
    $actions = @(
        @('FindRelatedProducts', 25), @('LaunchConditions', 100), @('CostInitialize', 800), @('FileCost', 900), @('CostFinalize', 1000),
        @('InstallValidate', 1400), @('InstallInitialize', 1500), @('RemoveExistingProducts', 1525), @('ProcessComponents', 1600),
        @('UnpublishFeatures', 1800), @('RemoveRegistryValues', 2600), @('RemoveShortcuts', 3200),
        @('RemoveFiles', 3500), @('RemoveFolders', 3600), @('CreateFolders', 3700), @('InstallFiles', 4000),
        @('CreateShortcuts', 4500), @('WriteRegistryValues', 5000), @('RegisterUser', 6000),
        @('RegisterProduct', 6100), @('PublishFeatures', 6300), @('PublishProduct', 6400),
        @('InstallFinalize', 6600)
    )
    foreach ($action in $actions) { Insert 'InstallExecuteSequence' @('Action', 'Sequence') @($action[0], [int]$action[1]) }
    Insert 'InstallExecuteSequence' @('Action', 'Condition', 'Sequence') @('AppSearch', '(Installed OR OLDPRODUCTS) AND NOT INSTALLDIR', 50)

    # Interactive InstallUISequence (Welcome/Maintenance -> Progress -> ExecuteAction -> ExitDialog)
    Insert 'InstallUISequence' @('Action', 'Condition', 'Sequence') @('AppSearch', '(Installed OR OLDPRODUCTS) AND NOT INSTALLDIR', 50)
    foreach ($uiAction in @(
        @('FindRelatedProducts', $null, 25),
        @('LaunchConditions', $null, 100),
        @('CostInitialize', $null, 800),
        @('FileCost', $null, 900),
        @('CostFinalize', $null, 1000),
        @('WelcomeDlg', 'NOT Installed', 1200),
        @('MaintenanceDlg', 'Installed AND NOT RESUME AND NOT Preselected', 1210),
        @('ProgressDlg', $null, 1250),
        @('ExecuteAction', $null, 1300),
        @('ExitDialog', $null, -1),
        @('UserExit', $null, -2),
        @('FatalError', $null, -3)
    )) { Insert 'InstallUISequence' @('Action', 'Condition', 'Sequence') @($uiAction[0], $uiAction[1], [int]$uiAction[2]) }

    foreach ($action in @(@('FindRelatedProducts', 400), @('CostInitialize', 800), @('FileCost', 900), @('CostFinalize', 1000), @('ExecuteAction', 1300))) {
        Insert 'AdminUISequence' @('Action', 'Sequence') @($action[0], [int]$action[1])
    }
    foreach ($action in @(@('CostInitialize', 800), @('FileCost', 900), @('CostFinalize', 1000), @('InstallValidate', 1400), @('InstallInitialize', 1500), @('InstallAdminPackage', 3900), @('InstallFiles', 4000), @('InstallFinalize', 6600))) {
        Insert 'AdminExecuteSequence' @('Action', 'Sequence') @($action[0], [int]$action[1])
    }

    # Write payload.ddf without UTF-8 BOM
    $ddfPath = Join-Path $workRoot 'payload.ddf'
    [IO.File]::WriteAllLines($ddfPath, $ddf, [Text.UTF8Encoding]::new($false))
    if (-not $ReuseCabinet) {
        $cabStart = New-Object System.Diagnostics.ProcessStartInfo((Join-Path $env:SystemRoot 'System32\makecab.exe'))
        $cabStart.UseShellExecute = $false; $cabStart.CreateNoWindow = $true
        $cabStart.RedirectStandardOutput = $true; $cabStart.RedirectStandardError = $true
        $cabStart.WorkingDirectory = $workRoot
        $cabStart.Arguments = ('/F "' + $ddfPath + '"')
        $cabProcess = [Diagnostics.Process]::Start($cabStart)
        $cabOutput = $cabProcess.StandardOutput.ReadToEndAsync()
        $cabErrors = $cabProcess.StandardError.ReadToEndAsync()
        $cabProcess.WaitForExit()
        $cabOutput.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $workRoot 'makecab.log')
        $errors = $cabErrors.GetAwaiter().GetResult()
        if ($cabProcess.ExitCode -ne 0) { throw ('makecab fallo: ' + $errors) }
    }

    $streamView = Com-Call $database 'OpenView' @('SELECT `Name`,`Data` FROM `_Streams`')
    Com-Call $streamView 'Execute' @() | Out-Null
    $streamRecord = Com-Call $installer 'CreateRecord' @(2)
    Com-Set $streamRecord 'StringData' @(1, 'payload.cab')
    Com-Call $streamRecord 'SetStream' @(2, [string](Join-Path $workRoot 'payload.cab')) | Out-Null
    Com-Call $streamView 'Modify' @(1, $streamRecord) | Out-Null
    Com-Call $streamView 'Close' @() | Out-Null

    $summary = Com-Get $database 'SummaryInformation' @(20)
    foreach ($entry in @(@(1, 1252), @(2, 'FragClips Alpha'), @(3, 'Captura local y editor'), @(4, 'FragClips Project'), @(7, 'x64;3082'), @(9, $packageCode), @(14, 500), @(15, 10))) {
        Com-Set $summary 'Property' @($entry[0], $entry[1])
    }
    Com-Call $summary 'Persist' @() | Out-Null
    Com-Call $database 'Commit' @() | Out-Null
} finally {
    foreach ($com in @($summary, $streamRecord, $streamView, $database, $installer)) {
        if ($null -ne $com -and [Runtime.InteropServices.Marshal]::IsComObject($com)) {
            [Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) | Out-Null
        }
    }
    if (-not $KeepWorkDir -and (Test-Path -LiteralPath $workRoot)) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ('MSI local: ' + $outputFile)
Write-Host ('ProductCode: ' + $productCode + '  ProductVersion: ' + $ProductVersion)
Write-Host ('Archivos empaquetados: ' + $sequence)
Get-FileHash -LiteralPath $outputFile -Algorithm SHA256
