<#
.SYNOPSIS
  Import depuis un vrai Windows, comparé avec ce qu'en disent PowerShell et le registre : cet ordinateur, mot de passe chiffré par Windows puis
  relu, versions précédentes, Wi-Fi avec et sans clés, export winget.
.DESCRIPTION
  Lit cet ordinateur, y ajoute un nom d'organisation, le démarrage d'un service, un réglage, une imprimante et un lecteur réseau, le relit, les
  retire, puis le relit encore : la dernière lecture doit rendre la première. Ce que Windows refuse d'ajouter est marqué « ignoré », comme le
  Wi-Fi sans carte et l'export sans winget. Trois minutes, console administrateur. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe publié.
.EXAMPLE
  .\Test-Import.ps1 -Program D:\NTLike\ntlike.exe -ReportDirectory D:\essai\rapport
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Program, [Parameter(Mandatory)] [string] $ReportDirectory)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
Assert-Program
$WorkDirectory = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-essai-import-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
$machine = [Microsoft.Win32.Registry]::LocalMachine
$user = [Microsoft.Win32.Registry]::CurrentUser
$ssid = 'NTLike essai'
$password = 'Mot#de-passe-2026'
# Un mot de passe de fichier de réponses peut être écrit en base64, suivi du nom de son élément.
$forms = $password, [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($password + 'Password'))
$first = $before = $answers = $starts = $null

# Vrai si le registre a déjà ce qu'écrit une opération d'un réglage de NTLike.
function Test-Operation($Operation) {
    $root, $path = $Operation.key -split '\\', 2
    $hive = switch ($root) { 'HKLM' { $machine } 'HKCU' { $user } 'HKCR' { [Microsoft.Win32.Registry]::ClassesRoot } default { [Microsoft.Win32.Registry]::Users } }
    $key = $hive.OpenSubKey($path)
    if ($null -eq $key) { return $Operation.kind -in 'deleteKey', 'deleteValue' }
    try {
        $value = $key.GetValue("$(Get-JsonValue $Operation 'name')", $null, 'DoNotExpandEnvironmentNames')
        $data = "$(Get-JsonValue $Operation 'data')"
        if ($Operation.kind -eq 'createKey') { $true }
        elseif ($Operation.kind -eq 'deleteKey') { $false }
        elseif ($Operation.kind -eq 'deleteValue') { $null -eq $value }
        elseif ($Operation.type -eq 'dWord') { $value -is [int] -and ('{0:x8}' -f $value) -eq ('{0:x8}' -f [uint32] $data) }
        else { $null -ne $value -and "$value" -ceq $data }
    }
    finally { $key.Close() }
}

# --- Ce que l'essai ajoute à l'ordinateur ---

$facts = New-Object 'System.Collections.Generic.Stack[object]'
$added = @()

# Ajoute quelque chose et retient comment le retirer. Un refus de Windows ne dit rien de NTLike.
function Add-Fact([string] $FactName, [scriptblock] $FactAdd, [scriptblock] $FactRemove) {
    $facts.Push([pscustomobject]@{ Name = $FactName; Remove = $FactRemove })
    try { $null = & $FactAdd; $script:added += $FactName }
    catch { Add-Check "$FactName : ajout" 'IGNORE' "refusé par Windows : $($_.Exception.Message)" }
}

function Clear-Fact {
    while ($facts.Count) {
        $fact = $facts.Pop()
        # Ce qui a été refusé est retiré quand même : il peut en rester une partie.
        try { $null = & $fact.Remove } catch { if ($added -contains $fact.Name) { Add-Check "$($fact.Name) : retrait" 'ECHEC' $_.Exception.Message } }
    }
}

# --- Lectures ---

function Read-Preset([string] $Path) { [IO.File]::ReadAllText($Path) | ConvertFrom-Json }

# Importe cet ordinateur et rend le texte du preset.
function Read-Computer([string] $Name, [string[]] $More = @()) {
    $file = Join-Path $WorkDirectory "$Name.ntlike.json"
    if ((Confirm-Program "Cet ordinateur, $Name" (@('preset', 'import', '--this-computer', '-o', $file) + $More)).Code) { throw 'preset non écrit' }
    [IO.File]::ReadAllText($file)
}

# Fichiers où NTLike garde les versions précédentes de « atelier.ntlike.json ».
function Get-Version {
    Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'NTLike\Historique') -Directory -Filter 'atelier-*' -ErrorAction SilentlyContinue | Where-Object { $kept -notcontains $_.Name } |
        ForEach-Object { Get-ChildItem -LiteralPath $_.FullName -File }
}

function Test-Password([string] $Text) { [bool] ($forms | Where-Object { $Text.Contains($_) }) }

# Démarrage de chaque service selon le registre. Windows en change de lui-même : celui de BITS suit les transferts en attente.
function Get-Start {
    $list = @{}
    try { foreach ($name in @(Get-RegistryKeyName $machine $services)) { $list[$name] = '{0} {1}' -f (Get-RegistryValue $machine "$services\$name" 'Start'), [int] [bool] (Get-RegistryValue $machine "$services\$name" 'DelayedAutostart') } }
    catch { Write-Host "Démarrage des services : $($_.Exception.Message)" }
    $list
}

$version = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$explorer = 'Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
$control = 'SYSTEM\CurrentControlSet\Control'
$services = 'SYSTEM\CurrentControlSet\Services'
$ports = "$control\Print\Monitors\Standard TCP/IP Port\Ports"
$organization = Get-RegistryValue $machine $version 'RegisteredOrganization'
$seconds = Get-RegistryValue $user $explorer 'ShowSecondsInSystemClock'
# Sous Windows Server 2025, cette valeur apparaît avec une imprimante ajoutée.
$defaults = 'Software\Microsoft\Windows NT\CurrentVersion\Windows'
$legacy = Get-RegistryValue $user $defaults 'LegacyDefaultPrinterMode'
$printer = 'NTLike essai'
$driver = $mode = $null
# Versions gardées par un essai précédent, interrompu avant de les oublier.
$kept = @()
$kept = @(Get-Version | ForEach-Object { $_.Directory.Name } | Sort-Object -Unique)
$letter = 'N', 'O', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X', 'Y' | Where-Object { [IO.DriveInfo]::GetDrives().Name -notcontains "${_}:\" -and (Get-RegistryKeyName $user 'Network') -notcontains $_ } | Select-Object -First 1

try {
    Invoke-Part 'Cet ordinateur' {
        $script:starts = Get-Start
        $script:first = Read-Computer 'avant'
        $script:before = $first | ConvertFrom-Json
        $null = Confirm-Program 'Preset valide' @('validate', (Join-Path $WorkDirectory 'avant.ntlike.json'))
    }

    Invoke-Part 'Langues et propriétaire' {
        if (Get-RegistryValue $machine "$control\TimeZoneInformation" 'DynamicDaylightTimeDisabled') { Add-Check 'Fuseau horaire' 'IGNORE' "heure d'été coupée : pas repris" }
        else { Confirm-Equal 'Fuseau horaire' (Get-TimeZone).Id (Get-JsonValue $before 'unattend.timeZone') }
        Confirm-Equal 'Formats régionaux' (Get-Culture).Name (Get-JsonValue $before 'unattend.userLocale')
        Confirm-Equal "Langue de l'affichage" (Get-UICulture).Name (Get-JsonValue $before 'unattend.uiLanguage')
        # Sans le module International, ou pour un compte dont il ne sait rien, Windows ne donne rien à comparer.
        $locale = $keyboard = $null
        try { $locale = (Get-WinSystemLocale).Name } catch { Add-Check 'Langue des programmes non Unicode' 'IGNORE' "Get-WinSystemLocale : $($_.Exception.Message)" }
        if ($locale) { Confirm-Equal 'Langue des programmes non Unicode' $locale (Get-JsonValue $before 'unattend.systemLocale') }
        try { $keyboard = Get-WinUserLanguageList | ForEach-Object { $_ } | ForEach-Object { $_.InputMethodTips } | Select-Object -First 1 }
        catch { Write-Host "Get-WinUserLanguageList : $($_.Exception.Message)" }
        if ($keyboard) { Confirm-Equal 'Clavier' $keyboard "$(Get-JsonValue $before 'unattend.inputLocale')".Split(';')[0] }
        else { Add-Check 'Clavier' 'IGNORE' 'inconnu de Get-WinUserLanguageList' }
        # Un nom mis par Windows lui-même n'est pas repris.
        $owner = "$(Get-RegistryValue $machine $version 'RegisteredOwner')".Trim()
        $read = "$(Get-JsonValue $before 'unattend.registeredOwner')"
        Confirm-That 'Propriétaire' { $read -eq $owner -or ($read -eq '' -and $owner -in 'Windows User', 'Utilisateur Windows', 'user name', "Nom d'utilisateur", 'org name', 'Microsoft') } "Windows : « $owner », preset : « $read »"
    } -Possible ($null -ne $before)

    Invoke-Part 'Services' {
        # Le gestionnaire de services répond de son côté.
        $modes = @{}
        try { $list = @(Get-CimInstance Win32_SystemDriver) + @(Get-CimInstance Win32_Service) }
        catch { Add-Check 'Démarrage des services' 'IGNORE' "Windows ne les donne pas : $($_.Exception.Message)"; return }
        foreach ($service in $list) {
            $delayed = $service.PSObject.Properties['DelayedAutoStart'] -and $service.DelayedAutoStart
            $modes[$service.Name] = if ($service.StartMode -ne 'Auto') { "$($service.StartMode)" } elseif ($delayed) { 'automaticDelayed' } else { 'automatic' }
        }
        # Un service dont Windows a changé le démarrage depuis la lecture ne se compare plus.
        $now = Get-Start
        $changes = @(Get-JsonValue $before 'services.changes' | Where-Object { $_ -and $now[$_.name] -eq $starts[$_.name] })
        Write-Host ('Services : {0}' -f (@($changes | ForEach-Object { "$($_.name) $($_.startMode)" }) -join ', '))
        Confirm-None 'Démarrage des services' @($changes | Where-Object { $modes[$_.name] -ne $_.startMode } | ForEach-Object { "$($_.name) : $($_.startMode), Windows dit $($modes[$_.name])" }) $changes.Count 'services' -Optional
    } -Possible ($null -ne $before)

    Invoke-Part 'Réglages' {
        $tweaks = @(Get-JsonValue $before 'registry.tweaks')
        # Un réglage peut écrire autre chose sur certaines éditions, nommées par « Server », « Client », leur famille ou leur nom.
        $edition = "$(Get-RegistryValue $machine $version 'EditionID')"
        $family = switch -Regex ($edition) { '^(ServerRdsh$|Enterprise|IoTEnterprise)' { 'Enterprise'; break } '^Server' { 'Server'; break } '^Education' { 'Education'; break } '^Professional' { 'Professional'; break } '^Core' { 'Home'; break } }
        $names = @($edition, $family, $(if ("$(Get-RegistryValue $machine $version 'InstallationType')" -like 'Server*') { 'Server' } else { 'Client' }))
        $wrong = foreach ($id in $tweaks) {
            $entry = (Invoke-Native $Program @('catalog', 'show', 'tweaks', $id, '--json') | ConvertFrom-Json).entry
            $variant = Get-JsonValue $entry 'variants' | Where-Object { $_ -and @($_.editions | Where-Object { $names -contains $_ }) } | Select-Object -First 1
            if ($variant) { Write-Host "$id : valeurs de $($variant.editions -join ', ')" }
            foreach ($operation in $(if ($variant) { $variant.operations } else { $entry.operations })) { if (-not (Test-Operation $operation)) { "$id : $($operation.key)\$(Get-JsonValue $operation 'name')" } }
        }
        Write-Host "Réglages : $($tweaks -join ', ')"
        Confirm-None 'Réglages déjà en place dans le registre' $wrong $tweaks.Count 'réglages' -Optional
    } -Possible ($null -ne $before)

    Invoke-Part 'Logiciels' {
        $titles = @(foreach ($place in @($machine, 'SOFTWARE\Microsoft'), @($machine, 'SOFTWARE\WOW6432Node\Microsoft'), @($user, 'Software\Microsoft')) {
            $path = "$($place[1])\Windows\CurrentVersion\Uninstall"
            foreach ($name in Get-RegistryKeyName $place[0] $path) { if (-not (Get-RegistryValue $place[0] "$path\$name" 'SystemComponent')) { "$(Get-RegistryValue $place[0] "$path\$name" 'DisplayName')" } }
        }) | Where-Object { $_ } | Sort-Object -Unique
        $software = @(Get-JsonValue $before 'postSetup.software' | ForEach-Object name)
        Write-Host "Logiciels repris : $($software -join ', ')"
        Confirm-None 'Logiciels repris : installés' @($software | Where-Object { $name = $_; -not ($titles | Where-Object { $_.StartsWith($name, 'OrdinalIgnoreCase') }) }) $software.Count 'logiciels' -Optional
        $known = @('7-Zip', 'Git', 'Google Chrome', 'Mozilla Firefox' | Where-Object { $name = $_; $titles | Where-Object { $_ -match ('^' + [regex]::Escape($name) + '( [\d(].*)?$') } })
        Confirm-None 'Logiciels courants : repris' @($known | Where-Object { $software -notcontains $_ }) $known.Count "logiciels ($($known -join ', '))" -Optional
    } -Possible ($null -ne $before)

    Invoke-Part 'Ajouts à cet ordinateur' {
        Add-Fact 'Organisation' { Set-RegistryValue $machine $version 'RegisteredOrganization' 'Atelier NTLike' 'String' } { Set-RegistryValue $machine $version 'RegisteredOrganization' $organization 'String' }
        Add-Fact 'Réglage' { Set-RegistryValue $user $explorer 'ShowSecondsInSystemClock' $(if ($seconds) { 0 } else { 1 }) 'DWord' } { Set-RegistryValue $user $explorer 'ShowSecondsInSystemClock' $seconds 'DWord' }
        Add-Fact 'Service' {
            $script:mode = "$((Get-Service -Name RemoteRegistry).StartType)"
            Set-Service -Name RemoteRegistry -StartupType Manual
        } { if ($mode) { Set-Service -Name RemoteRegistry -StartupType $mode } }
        Add-Fact 'Imprimante' {
            Add-PrinterPort -Name $printer -PrinterHostAddress '192.0.2.10'
            $reason = "pas de pilote d'imprimante"
            foreach ($name in @(Get-PrinterDriver | Sort-Object { $_.Name -notmatch 'PDF|XPS' } | ForEach-Object Name)) {
                try { Add-Printer -Name $printer -DriverName $name -PortName $printer; $script:driver = $name; return } catch { $reason = "$name : $($_.Exception.Message)" }
            }
            throw $reason
        } {
            Remove-Printer -Name $printer -ErrorAction SilentlyContinue
            # Windows peut refuser de retirer le port tant que le spouleur n'a pas redémarré, et même après : sa clé part alors pendant l'arrêt.
            foreach ($attempt in 1..3) {
                if (-not (Get-PrinterPort -Name $printer -ErrorAction SilentlyContinue)) { break }
                try { Remove-PrinterPort -Name $printer } catch { Write-Host "Port d'imprimante, essai $attempt : $($_.Exception.Message)"; Restart-Service -Name Spooler -Force }
                Start-Sleep -Seconds 2
            }
            if (Get-PrinterPort -Name $printer -ErrorAction SilentlyContinue) {
                Stop-Service -Name Spooler -Force
                try { $machine.DeleteSubKeyTree("$ports\$printer", $false) } finally { Start-Service -Name Spooler }
            }
            Set-RegistryValue $user $defaults 'LegacyDefaultPrinterMode' $legacy 'DWord'
        }
        Add-Fact 'Lecteur réseau' { Invoke-Native 'net.exe' @('use', "${letter}:", '\\localhost\C$', '/persistent:yes') } {
            if ((Get-RegistryKeyName $user 'Network') -contains $letter) { Invoke-Native 'net.exe' @('use', "${letter}:", '/delete', '/y') }
        }
        if (-not $added) { throw 'Windows a tout refusé.' }

        $preset = Read-Computer 'pendant' | ConvertFrom-Json
        if ($added -contains 'Organisation') { Confirm-Equal 'Organisation' 'Atelier NTLike' (Get-JsonValue $preset 'unattend.registeredOrganization') }
        if ($added -contains 'Réglage') { Confirm-Equal 'Réglage repris seulement quand il est en place' (-not $seconds) (@(Get-JsonValue $preset 'registry.tweaks') -contains 'shell.taskbar-clock-seconds') }
        if ($added -contains 'Service') { Confirm-Equal 'Service' 'manual' "$(Get-JsonValue $preset 'services.changes' | Where-Object name -eq 'RemoteRegistry' | ForEach-Object startMode)" }
        if ($added -contains 'Imprimante') {
            $read = @(Get-JsonValue $preset 'additions.printers' | Where-Object name -eq $printer)
            $port = foreach ($name in 'HostName', 'IPAddress') { "$name=$(Get-RegistryValue $machine "$ports\$printer" $name)" }
            Confirm-That 'Imprimante : adresse et pilote' { $read.Count -eq 1 -and $read[0].host -eq '192.0.2.10' -and $read[0].driverName -eq $driver } "$($read | ConvertTo-Json -Compress) ; port : $($port -join ', ')"
        }
        if ($added -contains 'Lecteur réseau') {
            $read = @(Get-JsonValue $preset 'additions.networkDrives' | Where-Object letter -eq $letter)
            $values = foreach ($name in 'RemotePath', 'UserName') { "$name=$(Get-RegistryValue $user "Network\$letter" $name)" }
            Confirm-That 'Lecteur réseau : chemin, sans compte' { $read.Count -eq 1 -and $read[0].path -eq '\\localhost\C$' -and -not (Get-JsonValue $read[0] 'account') } "$($read | ConvertTo-Json -Compress) ; registre : $($values -join ', ')"
        }
        $null = Confirm-Program 'Preset valide avec les ajouts' @('validate', (Join-Path $WorkDirectory 'pendant.ntlike.json'))

        Clear-Fact
        # Le nom et les dates du preset changent à chaque lecture.
        $texts = foreach ($text in $first, (Read-Computer 'après')) { , @($text -split '\r?\n' | Where-Object { $_ -notmatch '^  "(name|createdAt|modifiedAt)":' }) }
        $lines = @(Compare-Object $texts[0] $texts[1] | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject.Trim() })
        # Une différence qui tient toute au démarrage d'un service que Windows a changé entre les deux lectures n'est pas un reste de l'essai.
        # Celui de RemoteRegistry, changé par l'essai, doit être revenu.
        $now = Get-Start
        $moved = @($starts.Keys | Where-Object { $_ -ne 'RemoteRegistry' -and $now.ContainsKey($_) -and $now[$_] -ne $starts[$_] })
        $explained = '^.. ("name": "(' + (@($moved | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')",?|"startMode": "\w+",?|"services": \{|"changes": \[|[{}\]],?)$'
        if ($lines -and $moved -and -not ($lines -notmatch $explained)) { Add-Check "Ajouts retirés : l'ordinateur se lit comme avant" 'IGNORE' "Windows a changé le démarrage de $($moved -join ', ') : $($lines -join ' ; ')" }
        else { Confirm-None "Ajouts retirés : l'ordinateur se lit comme avant" $lines $texts[0].Count 'lignes' }
    } -Possible ($null -ne $before)

    Invoke-Part 'Mot de passe' {
        $answer = Join-Path $WorkDirectory 'autounattend.xml'
        [IO.File]::WriteAllText($answer, @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <UserAccounts><LocalAccounts><LocalAccount wcm:action="add"><Name>Atelier</Name><Group>Administrators</Group><Password><Value>$password</Value><PlainText>true</PlainText></Password></LocalAccount></LocalAccounts></UserAccounts>
    </component>
  </settings>
</unattend>
"@, $Utf8)
        $imported = Join-Path $WorkDirectory 'atelier.ntlike.json'
        $null = Confirm-Program 'Import du fichier de réponses' @('preset', 'import', $answer, '-o', $imported)
        $text = [IO.File]::ReadAllText($imported)
        Confirm-That 'Mot de passe chiffré par Windows' { -not (Test-Password $text) -and $text.Contains('dpapi-user') }
        $written = Join-Path $WorkDirectory 'ecrit.xml'
        $null = Confirm-Program 'Écriture du fichier de réponses' @('unattend', 'generate', $imported, '-o', $written)
        Confirm-That 'Mot de passe relu' { Test-Password ([IO.File]::ReadAllText($written)) }
        $script:answers = $imported
    }

    Invoke-Part 'Versions précédentes' {
        $null = Confirm-Program 'Second import dans le même preset' @('preset', 'import', (Join-Path $WorkDirectory 'avant.ntlike.json'), '--into', $answers, '--parts', 'unattend', '--replace')
        $preset = Read-Preset $answers
        Confirm-That 'Compte remplacé, fuseau repris' { @(Get-JsonValue $preset 'unattend.localAccounts').Count -eq 0 -and $preset.unattend.timeZone -eq (Get-JsonValue $before 'unattend.timeZone') }
        $versions = @(Get-Version)
        Confirm-None 'Aucun mot de passe en clair dans les versions gardées' @($versions | Where-Object { Test-Password ([IO.File]::ReadAllText($_.FullName)) } | ForEach-Object Name) $versions.Count 'fichiers'
        $null = Confirm-Program 'Version reprise' @('preset', 'history', $answers, '--restore', '1')
        Confirm-Equal 'Compte retrouvé' 'Atelier' "$(Get-JsonValue (Read-Preset $answers) 'unattend.localAccounts' | ForEach-Object name)"
        Confirm-That 'Mot de passe toujours chiffré, et le même' {
            $file = Join-Path $WorkDirectory 'repris.xml'
            $code = (Invoke-Program @('unattend', 'generate', $answers, '-o', $file)).Code
            $code -eq 0 -and (Test-Password ([IO.File]::ReadAllText($file))) -and -not (Test-Password ([IO.File]::ReadAllText($answers)))
        }
        $null = Confirm-Program 'Versions oubliées' @('preset', 'history', $answers, '--clear')
        Confirm-None 'Dossier des versions vidé' @(Get-Version | ForEach-Object Name) $versions.Count 'fichiers'
    } -Possible ($null -ne $answers -and $null -ne $before)

    Invoke-Part 'Wi-Fi' {
        $ready = (Get-Service -Name wlansvc -ErrorAction SilentlyContinue | ForEach-Object Status) -eq 'Running' -and (Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object NdisPhysicalMedium -eq 9)
        if (-not $ready) { Add-Check 'Profil Wi-Fi' 'IGNORE' 'pas de carte Wi-Fi, ou service arrêté' }
        else {
            $file = Join-Path $WorkDirectory 'wifi.xml'
            [IO.File]::WriteAllText($file, @"
<?xml version="1.0"?>
<WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
  <name>$ssid</name>
  <SSIDConfig><SSID><name>$ssid</name></SSID></SSIDConfig>
  <connectionType>ESS</connectionType>
  <connectionMode>manual</connectionMode>
  <MSM><security>
    <authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
    <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>$password</keyMaterial></sharedKey>
  </security></MSM>
</WLANProfile>
"@, $Utf8)
            Add-Fact 'Profil Wi-Fi' { Invoke-Native 'netsh.exe' @('wlan', 'add', 'profile', "filename=$file", 'user=all') } { Invoke-Native 'netsh.exe' @('wlan', 'delete', 'profile', "name=$ssid") }
            if ($added -contains 'Profil Wi-Fi') {
                $text = Read-Computer 'sans clés' @('--parts', 'additions')
                $read = @(Get-JsonValue ($text | ConvertFrom-Json) 'additions.wifiProfiles' | Where-Object ssid -eq $ssid)
                Confirm-That 'Réseau repris sans sa clé' { $read.Count -eq 1 -and -not (Get-JsonValue $read[0] 'key') -and -not (Test-Password $text) }
                $text = Read-Computer 'avec clés' @('--parts', 'additions', '--wifi-keys')
                $read = @(Get-JsonValue ($text | ConvertFrom-Json) 'additions.wifiProfiles' | Where-Object ssid -eq $ssid)
                Confirm-That 'Clé reprise sur demande, chiffrée' { $read.Count -eq 1 -and "$(Get-JsonValue $read[0] 'key.protector')" -eq 'dpapi-user' -and -not (Test-Password $text) }
            }
            Clear-Fact
        }
        Confirm-Equal 'Aucun profil Wi-Fi laissé dans le dossier temporaire' 0 @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'ntlike-wifi-*').Count
    }

    Invoke-Part 'winget' {
        if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) { Add-Check 'Export winget' 'IGNORE' 'winget absent'; return }
        $export = Join-Path $WorkDirectory 'winget.json'
        $options = "export -o `"$export`" --source winget --accept-source-agreements --disable-interactivity"
        try { $process = Start-Process -FilePath 'winget.exe' -ArgumentList $options -PassThru -NoNewWindow -RedirectStandardOutput "$export.txt" -RedirectStandardError "$export.erreurs.txt" }
        catch { Add-Check 'Export winget' 'IGNORE' "winget ne démarre pas : $($_.Exception.Message)"; return }
        $null = $process.Handle
        if (-not $process.WaitForExit(180000)) { Stop-Process -Id $process.Id -Force; Add-Check 'Export winget' 'IGNORE' 'winget ne répond pas'; return }
        $packages = @(if (Test-Path -LiteralPath $export) { (Read-Preset $export).Sources | ForEach-Object { $_.Packages } | ForEach-Object PackageIdentifier })
        if (-not $packages) { Add-Check 'Export winget' 'IGNORE' "code $($process.ExitCode), aucun paquet"; Get-Content -LiteralPath "$export.txt", "$export.erreurs.txt" -Tail 20 -Encoding UTF8 | Write-Host; return }
        $list = Join-Path $WorkDirectory 'logiciels.ntlike.json'
        $null = Confirm-Program "Import de l'export winget" @('preset', 'import', $export, '-o', $list)
        $read = @(Get-JsonValue (Read-Preset $list) 'postSetup.software' | ForEach-Object packageId)
        $wanted = @($packages | Sort-Object -Unique)
        $wrong = @($wanted | Where-Object { $read -notcontains $_ } | ForEach-Object { "non repris : $_" }) + @($read | Group-Object | Where-Object { $_.Count -gt 1 -or $wanted -notcontains $_.Name } | ForEach-Object { "$($_.Name) : $($_.Count) fois" })
        Confirm-None 'Chaque paquet repris une fois' $wrong $packages.Count 'paquets'
    }
}
finally {
    Clear-Fact
    Remove-Item -LiteralPath $WorkDirectory -Recurse -Force -ErrorAction SilentlyContinue
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'import'))
