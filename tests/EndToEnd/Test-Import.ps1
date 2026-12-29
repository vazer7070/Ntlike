<#
.SYNOPSIS
  Import depuis un vrai Windows : cet ordinateur (comparé avec Get-TimeZone, Get-WinSystemLocale…), Wi-Fi avec et sans clés, mot de passe
  chiffré par Windows puis relu, versions précédentes, export winget. Rien n'est changé sur l'ordinateur.
.DESCRIPTION
  -Program : ntlike.exe publié. Le Wi-Fi n'est essayé que si l'ordinateur a le service correspondant : un profil d'essai y est ajouté, puis retiré.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Program, [Parameter(Mandatory)] [string] $ReportDirectory)
. (Join-Path $PSScriptRoot 'Common.ps1')
$work = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-essai-import-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$ssid = 'NTLike essai'
$password = 'Mot#de-passe-2026'
$addedWifi = $false
$utf8 = New-Object System.Text.UTF8Encoding $false

function Read-Preset([string] $Path) { [IO.File]::ReadAllText($Path) | ConvertFrom-Json }

# Lance ntlike et rend son code ; sa sortie va dans le journal.
function Invoke-Ntlike([string[]] $Arguments) { Invoke-Logged $Program $Arguments (Join-Path $ReportDirectory 'import.log') -Quiet }

try {
    New-Item -ItemType Directory -Force -Path $work, $ReportDirectory | Out-Null

    Write-Section 'Cet ordinateur'
    $pc = Join-Path $work 'ordinateur.ntlike.json'
    Confirm-Equal 'Lecture de cet ordinateur' 0 (Invoke-Ntlike @('preset', 'import', '--this-computer', '-o', $pc))
    $preset = Read-Preset $pc
    Confirm-Equal 'Fuseau horaire' (Get-TimeZone).Id $preset.unattend.timeZone
    Confirm-Equal 'Langue des programmes non Unicode' (Get-WinSystemLocale).Name $preset.unattend.systemLocale
    $organization = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').RegisteredOrganization
    # Un nom mis par Windows lui-même (« Windows User »…) n'est pas repris.
    Confirm-That 'Organisation' { "$($preset.unattend.registeredOrganization)" -in @("$organization".Trim(), '') } "$organization"
    Confirm-That 'Preset valide' { (Invoke-Ntlike @('validate', $pc)) -eq 0 }

    Write-Section 'Mot de passe'
    $answer = Join-Path $work 'autounattend.xml'
    [IO.File]::WriteAllText($answer, @"
<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
  <settings pass="oobeSystem">
    <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
      <UserAccounts><LocalAccounts><LocalAccount wcm:action="add"><Name>Atelier</Name><Group>Administrators</Group><Password><Value>$password</Value><PlainText>true</PlainText></Password></LocalAccount></LocalAccounts></UserAccounts>
    </component>
  </settings>
</unattend>
"@, $utf8)
    $imported = Join-Path $work 'atelier.ntlike.json'
    Confirm-Equal 'Import du fichier de réponses' 0 (Invoke-Ntlike @('preset', 'import', $answer, '-o', $imported))
    Confirm-That 'Mot de passe chiffré par Windows' {
        $text = [IO.File]::ReadAllText($imported)
        -not $text.Contains($password) -and -not $text.Contains([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($password + 'Password'))) -and $text.Contains('dpapi')
    }
    $written = Join-Path $work 'ecrit.xml'
    Confirm-Equal 'Écriture du fichier de réponses' 0 (Invoke-Ntlike @('unattend', 'generate', $imported, '-o', $written))
    Confirm-That 'Mot de passe relu' {
        $text = [IO.File]::ReadAllText($written)
        $text.Contains($password) -or $text.Contains([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($password + 'Password')))
    }

    Write-Section 'Versions'
    $before = [IO.File]::ReadAllText($imported)
    Confirm-Equal 'Second import dans le même preset' 0 (Invoke-Ntlike @('preset', 'import', $pc, '--into', $imported, '--parts', 'unattend', '--replace'))
    Confirm-That 'Le preset a changé' { [IO.File]::ReadAllText($imported) -ne $before }
    Confirm-Equal 'Version reprise' 0 (Invoke-Ntlike @('preset', 'history', $imported, '--restore', '1'))
    Confirm-That 'Compte retrouvé, mot de passe toujours chiffré' { @((Read-Preset $imported).unattend.localAccounts.name) -contains 'Atelier' -and -not [IO.File]::ReadAllText($imported).Contains($password) }
    $history = Join-Path $env:LOCALAPPDATA 'NTLike\Historique'
    Confirm-That 'Aucun mot de passe en clair dans l''historique' { -not (Get-ChildItem -LiteralPath $history -Recurse -File | Where-Object { [IO.File]::ReadAllText($_.FullName).Contains($password) }) }
    Invoke-Ntlike @('preset', 'history', $imported, '--clear') | Out-Null

    Write-Section 'Wi-Fi'
    if ((Get-Service -Name wlansvc -ErrorAction SilentlyContinue).Status -ne 'Running' -or -not (Get-NetAdapter -Physical | Where-Object NdisPhysicalMedium -eq 9)) { Add-Check 'Wi-Fi' 'IGNORE' 'pas de carte Wi-Fi' }
    else {
        $profile = Join-Path $work 'wifi.xml'
        [IO.File]::WriteAllText($profile, "<?xml version=`"1.0`"?><WLANProfile xmlns=`"http://www.microsoft.com/networking/WLAN/profile/v1`"><name>$ssid</name><SSIDConfig><SSID><name>$ssid</name></SSID></SSIDConfig><connectionType>ESS</connectionType><connectionMode>manual</connectionMode><MSM><security><authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption><sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>$password</keyMaterial></sharedKey></security></MSM></WLANProfile>", $utf8)
        & netsh.exe wlan add profile "filename=$profile" user=all | Out-Null
        $addedWifi = $true
        $without = Join-Path $work 'sans-cles.ntlike.json'
        $with = Join-Path $work 'avec-cles.ntlike.json'
        Invoke-Ntlike @('preset', 'import', '--this-computer', '--parts', 'additions', '-o', $without) | Out-Null
        Invoke-Ntlike @('preset', 'import', '--this-computer', '--parts', 'additions', '--wifi-keys', '-o', $with) | Out-Null
        $found = @((Read-Preset $without).additions.wifiProfiles | Where-Object ssid -eq $ssid)
        Confirm-That 'Réseau repris sans sa clé' { $found.Count -eq 1 -and -not $found[0].key }
        $found = @((Read-Preset $with).additions.wifiProfiles | Where-Object ssid -eq $ssid)
        Confirm-That 'Clé reprise sur demande, chiffrée' { $found.Count -eq 1 -and $found[0].key -and -not [IO.File]::ReadAllText($with).Contains($password) }
    }
    Confirm-That 'Aucun profil Wi-Fi laissé dans le dossier temporaire' { -not (Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'ntlike-wifi-*') }

    Write-Section 'winget'
    if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) { Add-Check 'Export winget' 'IGNORE' 'winget absent' }
    else {
        $export = Join-Path $work 'winget.json'
        & winget.exe export -o $export --source winget --accept-source-agreements --disable-interactivity | Out-Null
        if (-not (Test-Path -LiteralPath $export)) { Add-Check 'Export winget' 'IGNORE' "code $LASTEXITCODE" }
        else {
            $list = Join-Path $work 'logiciels.ntlike.json'
            Confirm-Equal 'Import de l''export winget' 0 (Invoke-Ntlike @('preset', 'import', $export, '-o', $list))
            $expected = @(([IO.File]::ReadAllText($export) | ConvertFrom-Json).Sources.Packages).Count
            Confirm-Equal 'Logiciels' $expected @((Read-Preset $list).postSetup.software | Where-Object { $_ }).Count
        }
    }
}
catch { Add-Check 'Déroulement de l''essai de l''import' 'ECHEC' ("{0} ({1})" -f $_.Exception.Message, $_.InvocationInfo.PositionMessage) }
finally {
    if ($addedWifi) { & netsh.exe wlan delete profile "name=$ssid" | Out-Null }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'import'))
