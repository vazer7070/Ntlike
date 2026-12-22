<#
.SYNOPSIS
  Installe l'ISO produite dans une machine virtuelle Hyper-V, sans intervention, puis contrôle le poste obtenu.
.DESCRIPTION
  La machine n'a ni TPM ni démarrage sécurisé exigé : le contournement des vérifications de Windows 11 est donc essayé pour de vrai.
  Le poste est interrogé par PowerShell Direct avec le compte créé par le fichier de réponses.
  Si le preset joint un domaine, celui-ci doit être le domaine d'essai (domain\Start-DomainController.ps1).
  L'écran est imprimé dans le journal (JPEG en base64) à chaque changement notable.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Iso,
    [Parameter(Mandatory)] [string] $Preset,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [Parameter(Mandatory)] [string] $ReportDirectory,
    [int] $TimeoutMinutes = 60,
    [int] $MemoryMegabytes = 4096,
    [switch] $KeepMachine
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$name = 'ntlike-essai'
$options = [IO.File]::ReadAllText($Preset, (New-Object System.Text.UTF8Encoding $false)) | ConvertFrom-Json
$account = $options.unattend.localAccounts[0].name
$joins = "$($options.domain.mode)" -eq 'postSetup'
$password = ConvertTo-SecureString $env:NTLIKE_ESSAI_MOTDEPASSE -AsPlainText -Force
$credential = New-Object System.Management.Automation.PSCredential $account, $password
$screens = Join-Path $ReportDirectory 'ecrans'
New-Item -ItemType Directory -Force -Path $screens, $WorkDirectory | Out-Null
$script:lastScreen = $null

function Show-Screen([string] $Label, [switch] $Always) {
    $file = Join-Path $screens ("{0}.jpg" -f $Label)
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $name -Path $file 2>&1 | Out-Null
    if (-not (Test-Path -LiteralPath $file)) { return }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if (-not $Always -and $hash -eq $script:lastScreen) { return }
    $script:lastScreen = $hash
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

function Invoke-Guest([scriptblock] $Block, [object[]] $Arguments = @()) {
    Invoke-Command -VMName $name -Credential $credential -ScriptBlock $Block -ArgumentList $Arguments -ErrorAction Stop
}

try {
    Write-Section 'Réseau de la machine virtuelle'
    try {
        if ($joins) {
            Initialize-TestNetwork -DnsServer $script:DomainControllerAddress
            Confirm-That "Contrôleur de domaine d'essai prêt" { Wait-DomainController }
        }
        else { Initialize-TestNetwork }
    }
    catch { Write-Host "Réseau incomplet (la machine sera installée sans Internet) : $($_.Exception.Message)" }

    Write-Section 'Création de la machine virtuelle'
    $disk = Join-Path $WorkDirectory 'disque.vhdx'
    if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force }
    New-VHD -Path $disk -SizeBytes 100GB -Dynamic | Out-Null
    New-VM -Name $name -Generation 2 -MemoryStartupBytes ($MemoryMegabytes * 1MB) -VHDPath $disk -SwitchName $script:NetworkName -Path $WorkDirectory | Out-Null
    Set-VM -Name $name -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
    Add-VMDvdDrive -VMName $name -Path $Iso
    Set-VMFirmware -VMName $name -FirstBootDevice (Get-VMDvdDrive -VMName $name) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
    Start-VM -Name $name
    $started = Get-Date
    $limit = $started.AddMinutes($TimeoutMinutes)

    Write-Section 'Installation sans intervention'
    $session = $false
    $lastPicture = [datetime]::MinValue
    $lastState = ''
    while ((Get-Date) -lt $limit) {
        Start-Sleep -Seconds 15
        $minutes = ((Get-Date) - $started).TotalMinutes
        $vm = Get-VM -Name $name
        $state = '{0}, {1}' -f $vm.State, $vm.Heartbeat
        if ($state -ne $lastState) { Write-Host ('{0,5:N1} min : {1}' -f $minutes, $state); $lastState = $state }
        if ("$($vm.State)" -eq 'Off') { Start-VM -Name $name }
        if (((Get-Date) - $lastPicture).TotalSeconds -ge 150) { Show-Screen ('{0:000}-min' -f [int]$minutes); $lastPicture = Get-Date }
        if ("$($vm.Heartbeat)" -notlike 'Ok*') { continue }
        try {
            $done = Invoke-Guest { Test-Path -LiteralPath 'C:\Windows\Logs\NTLike\FirstLogon.result.json' }
            if (-not $session) { $session = $true; Write-Host ('{0,5:N1} min : session PowerShell ouverte avec le compte {1}' -f $minutes, $account); Show-Screen 'session' -Always }
            if ($done) { Write-Host ('{0,5:N1} min : première ouverture de session terminée' -f $minutes); break }
        }
        catch { if ($session) { Write-Host ('{0,5:N1} min : session interrompue ({1})' -f $minutes, $_.Exception.Message) } }
    }
    Show-Screen 'fin' -Always
    Confirm-That 'Windows est installé et la première session est terminée' { [bool]$done } ('en {0:N0} min' -f ((Get-Date) - $started).TotalMinutes)
    if (-not $session) { throw "Aucune session possible avec le compte $account." }

    Write-Section 'Contrôle du poste'
    Start-Sleep -Seconds 60
    $json = Invoke-Guest {
        $ProgressPreference = 'SilentlyContinue'
        function Read-Log([string] $Path) { if (Test-Path -LiteralPath $Path) { [IO.File]::ReadAllText($Path) } }
        $cs = Get-CimInstance Win32_ComputerSystem
        $os = Get-CimInstance Win32_OperatingSystem
        $sid = (Get-LocalUser -Name $env:USERNAME).SID.Value
        $explorer = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
        [ordered]@{
            Ordinateur = $env:COMPUTERNAME; Groupe = $cs.Workgroup; DansUnDomaine = $cs.PartOfDomain; Domaine = $cs.Domain
            CanalSecurise = $(if ($cs.PartOfDomain) { try { Test-ComputerSecureChannel } catch { $_.Exception.Message } })
            Systeme = $os.Caption; Version = $os.Version; Langues = @($os.MUILanguages); Proprietaire = $os.RegisteredUser; Organisation = $os.Organization
            Culture = (Get-Culture).Name; LangueSysteme = (Get-WinSystemLocale).Name; Fuseau = (Get-TimeZone).Id
            Clavier = "$((Get-ItemProperty "Registry::HKEY_USERS\$sid\Keyboard Layout\Preload" -ErrorAction SilentlyContinue).'1')"
            Comptes = @(Get-LocalUser | ForEach-Object { '{0} ({1}) {2}' -f $_.Name, $_.FullName, $(if ($_.Enabled) { 'actif' } else { 'désactivé' }) })
            Administrateurs = @(Get-CimInstance -Query "ASSOCIATORS OF {Win32_Group.Domain='$env:COMPUTERNAME',Name='$((Get-LocalGroup -SID 'S-1-5-32-544').Name)'} WHERE AssocClass=Win32_GroupUser" | ForEach-Object { "$($_.Domain)\$($_.Name)" })
            Partitions = @(Get-Partition -DiskNumber 0 | ForEach-Object { '{0}: {1} {2:N0} Mo {3}' -f $_.PartitionNumber, $_.Type, ($_.Size / 1MB), $_.DriveLetter })
            Recuperation = (& reagentc.exe /info | Out-String)
            Applications = @(Get-AppxPackage -AllUsers | ForEach-Object Name | Sort-Object -Unique)
            Fonctionnalites = @(Get-WindowsOptionalFeature -Online | Where-Object FeatureName -in 'TelnetClient', 'NetFx3', 'WorkFolders-Client' | ForEach-Object { "$($_.FeatureName)=$($_.State)" })
            Services = @(Get-Service DiagTrack, MapsBroker, RemoteRegistry, WSearch, TermService -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name)=$($_.StartType)" })
            Pilotes = @(Get-WindowsDriver -Online | ForEach-Object { Split-Path -Leaf $_.OriginalFileName })
            Logiciels = @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object DisplayName | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" })
            BureauDistance = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections
            ExtensionsVisibles = (Get-ItemProperty $explorer -ErrorAction SilentlyContinue).HideFileExt
            Essai = @(Get-ChildItem 'C:\Essai' -Recurse -File -ErrorAction SilentlyContinue | Where-Object Length -lt 1000 | ForEach-Object { '{0} : {1}' -f $_.FullName, "$(Get-Content -LiteralPath $_.FullName -TotalCount 1 -Encoding UTF8)" })
            SeptZip = @('C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe' | Where-Object { Test-Path -LiteralPath $_ })
            Reponses = @('C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\System32\Sysprep\unattend.xml', 'C:\unattend.xml' | Where-Object { Test-Path -LiteralPath $_ })
            Charge = @(Get-ChildItem 'C:\Windows\Setup\NTLike' -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object FullName)
            Taches = @(Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName) $($_.State)" })
            Adresses = @(Get-NetIPAddress -AddressFamily IPv4 | ForEach-Object IPAddress)
            ErreursInstallation = "$(Get-Content 'C:\Windows\Panther\setuperr.log' -Tail 25 -ErrorAction SilentlyContinue | Out-String)$(Get-Content 'C:\Windows\Panther\UnattendGC\setuperr.log' -Tail 25 -ErrorAction SilentlyContinue | Out-String)"
            Journaux = @(Get-ChildItem 'C:\Windows\Logs\NTLike', 'C:\Windows\debug\netsetup.log' -File -ErrorAction SilentlyContinue | Where-Object Name -notlike '*transcript*' | ForEach-Object { [ordered]@{ Nom = $_.Name; Texte = (Read-Log $_.FullName) } })
        } | ConvertTo-Json -Depth 6
    }
    $facts = "$json" | ConvertFrom-Json
    [IO.File]::WriteAllText((Join-Path $ReportDirectory 'poste.json'), "$json", (New-Object System.Text.UTF8Encoding $false))
    foreach ($property in $facts.PSObject.Properties) {
        if ($property.Name -eq 'Journaux') { continue }
        Write-Host ('  {0} : {1}' -f $property.Name, ((@($property.Value) | ForEach-Object { "$_".Trim() }) -join ' | '))
    }
    foreach ($log in $facts.Journaux) { Write-Host ''; Write-Host "--- $($log.Nom)"; Write-Host $log.Texte }

    Confirm-That "Nom de l'ordinateur" { if ($facts.Ordinateur -match '^ESSAI-[A-Z0-9]{5}$') { $true } else { $facts.Ordinateur } } $facts.Ordinateur
    if ($joins) {
        Confirm-Equal 'Poste membre du domaine' $options.domain.domain $facts.Domaine
        Confirm-Equal 'Canal sécurisé avec le domaine' $true $facts.CanalSecurise
        Confirm-That "Compte ordinateur dans l'unité d'organisation, sous son nom définitif" {
            $computers = @(Find-DomainComputer '*')
            $found = $computers | Where-Object { $_.Nom -eq $facts.Ordinateur -and $_.Chemin -eq "CN=$($facts.Ordinateur),$($options.domain.organizationalUnit)" -and $_.NomDns -eq "$($facts.Ordinateur).$($options.domain.domain)" }
            if ($found -and $computers.Count -eq 1) { $true } else { ($computers | ForEach-Object { "$($_.Chemin) ($($_.NomDns))" }) -join ' ; ' }
        }
        foreach ($group in $options.domain.localAdministrators) { Confirm-That "Administrateur local venu du domaine : $group" { if ($group -in $facts.Administrateurs) { $true } else { $facts.Administrateurs -join ', ' } } }
        Confirm-That 'Session ouverte avec un compte du domaine' {
            $user = New-Object System.Management.Automation.PSCredential 'ESSAI\technicien', (ConvertTo-SecureString $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE -AsPlainText -Force)
            $who = "$(Invoke-Command -VMName $name -Credential $user -ScriptBlock { [Security.Principal.WindowsIdentity]::GetCurrent().Name } -ErrorAction Stop)"
            if ($who -eq 'ESSAI\technicien') { $true } else { $who }
        }
    }
    else { Confirm-Equal 'Groupe de travail' $options.domain.workgroup $facts.Groupe }
    Confirm-That 'Édition Entreprise' { if ($facts.Systeme -match 'Entreprise|Enterprise') { $true } else { $facts.Systeme } } $facts.Systeme
    Confirm-Equal 'Paramètres régionaux' $options.unattend.userLocale $facts.Culture
    Confirm-Equal 'Langue du système' $options.unattend.systemLocale $facts.LangueSysteme
    Confirm-Equal 'Fuseau horaire' $options.unattend.timeZone $facts.Fuseau
    Confirm-Equal 'Clavier' $options.unattend.inputLocale.Split(':')[1] $facts.Clavier
    Confirm-Equal 'Propriétaire' $options.unattend.registeredOwner $facts.Proprietaire
    Confirm-Equal 'Organisation' $options.unattend.registeredOrganization $facts.Organisation
    foreach ($user in $options.unattend.localAccounts) {
        Confirm-That "Compte $($user.name) créé" { @($facts.Comptes | Where-Object { $_ -like "$($user.name) (*) actif" }).Count -eq 1 }
        $member = @($facts.Administrateurs | Where-Object { $_ -like "*\$($user.name)" }).Count -eq 1
        Confirm-That "Compte $($user.name) $(if ($user.isAdministrator) { 'administrateur' } else { 'standard' })" { $member -eq [bool]$user.isAdministrator }
    }
    Confirm-That 'Partition de récupération active' { if ($facts.Recuperation -match 'Enabled|Activé') { $true } else { $facts.Recuperation } }
    Confirm-Equal 'Bureau à distance autorisé' 0 $facts.BureauDistance
    foreach ($pattern in $options.components.removeAppx) { Confirm-That "Application absente du poste : $pattern" { $left = @($facts.Applications | Where-Object { $_ -like $pattern }); if ($left) { $left -join ', ' } else { $true } } }
    foreach ($expected in 'TelnetClient=Enabled', 'NetFx3=Enabled', 'WorkFolders-Client=Disabled') { Confirm-That "Fonctionnalité $expected" { @($facts.Fonctionnalites | Where-Object { $_ -like "$expected*" }).Count -eq 1 } }
    foreach ($expected in 'DiagTrack=Disabled', 'MapsBroker=Disabled', 'RemoteRegistry=Manual') { Confirm-That "Service $expected" { $expected -in $facts.Services } }
    Confirm-Equal 'Extensions de fichiers visibles' 0 $facts.ExtensionsVisibles
    foreach ($file in 'specialize.txt', 'premiere-session.txt', 'commande.txt', 'systeme.txt', 'session-cmd.txt', 'racine.txt', 'lisez-moi.txt', 'été.txt') {
        Confirm-That "Témoin $file" { @($facts.Essai | Where-Object { $_ -like "*\$file : *" }).Count -ge 1 }
    }
    Confirm-That 'Script système exécuté par SYSTEM' { $line = $facts.Essai | Where-Object { $_ -like '*systeme.txt*' }; if ($line -match 'Syst|SYSTEM') { $true } else { "$line" } }
    foreach ($path in 'C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe') { Confirm-That "Logiciel installé : $path" { $path -in $facts.SeptZip } }
    foreach ($software in 'PuTTY', 'Notepad++') { Confirm-That "Logiciel installé depuis Internet : $software" { @($facts.Logiciels | Where-Object { $_.Contains($software) }).Count -ge 1 } }
    foreach ($result in $facts.Journaux | Where-Object Nom -like '*.result.json') {
        Confirm-That "Étapes réussies : $($result.Nom)" {
            $steps = @(($result.Texte | ConvertFrom-Json).steps | Where-Object { $_.status -eq 'Failed' })
            if ($steps) { ($steps | ForEach-Object { "$($_.name) : $($_.message)" }) -join ' ; ' } else { $true }
        }
    }
    foreach ($secret in 'NTLIKE_ESSAI_MOTDEPASSE', 'NTLIKE_ESSAI_MOTDEPASSE_DOMAINE') {
        $value = [Environment]::GetEnvironmentVariable($secret)
        if (-not $value) { continue }
        Confirm-That "Mot de passe absent des fichiers du poste : $secret" {
            $found = @(Invoke-Guest {
                param([string] $Value)
                # En clair, en UTF-16 ou encodé (base64 d'un texte UTF-16, comme dans un fichier de réponses).
                $latin = [Text.Encoding]::GetEncoding(28591)
                $forms = $Value, $latin.GetString([Text.Encoding]::Unicode.GetBytes($Value)), [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($Value.Substring(0, $Value.Length - $Value.Length % 3)))
                Get-ChildItem 'C:\Windows\Setup', 'C:\Windows\Panther', 'C:\Windows\Logs\NTLike', 'C:\Windows\debug', 'C:\Windows\Temp', 'C:\Windows\System32\Sysprep', 'C:\ProgramData\NTLike' -Recurse -File -Force -ErrorAction SilentlyContinue |
                    Where-Object Length -lt 20MB | ForEach-Object {
                        $file = $_.FullName
                        try { $text = $latin.GetString([IO.File]::ReadAllBytes($file)) } catch { return }
                        if (@($forms | Where-Object { $text.Contains($_) }).Count -gt 0) { $file }
                    }
            } @($value))
            if ($found) { $found -join ', ' } else { $true }
        }
    }
}
catch {
    Show-Screen 'erreur' -Always
    Add-Check "Déroulement de l'installation" 'ECHEC' ('{0} ({1})' -f $_.Exception.Message, $_.InvocationInfo.PositionMessage)
}
finally {
    if (-not $KeepMachine) {
        Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
        Remove-VM -Name $name -Force -ErrorAction SilentlyContinue
    }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'installation'))
