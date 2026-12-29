<#
.SYNOPSIS
  Installe l'ISO produite dans une machine virtuelle Hyper-V, sans intervention, puis contrôle le poste obtenu.
  Avec -VirtualDisk, la machine démarre directement sur le disque virtuel produit (ouvert en lecture seule).
  Avec -LateNetwork, sa carte réseau n'est raccordée qu'à la fin de la configuration de Windows : aucune page ne doit réclamer Internet.
  Avec -WithoutNetwork, elle n'est jamais raccordée : seule la fin de l'installation, sans personne, est contrôlée.
  Avec -PowerCut, elle est éteinte brutalement au milieu de la phase système, puis rallumée.
.DESCRIPTION
  La machine n'a ni TPM ni démarrage sécurisé exigé : le contournement des vérifications de Windows 11 est donc essayé pour de vrai.
  Le poste est interrogé par PowerShell Direct avec le compte créé par le fichier de réponses.
  Si le preset joint un domaine, celui-ci doit être le domaine d'essai (domain\Start-DomainController.ps1).
  L'écran est imprimé dans le journal (JPEG en base64) à chaque changement notable.
#>
[CmdletBinding()]
param(
    [string] $Iso,
    [string] $VirtualDisk,
    [Parameter(Mandatory)] [string] $Preset,
    [Parameter(Mandatory)] [string] $WorkDirectory,
    [Parameter(Mandatory)] [string] $ReportDirectory,
    [int] $TimeoutMinutes = 60,
    [int] $MemoryMegabytes = 4096,
    [switch] $LateNetwork,
    [switch] $WithoutNetwork,
    [switch] $PowerCut,
    [switch] $KeepMachine
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Removals.ps1')
$name = 'ntlike-essai'
$inputs = Split-Path -Parent $Preset
$options = [IO.File]::ReadAllText($Preset, (New-Object System.Text.UTF8Encoding $false)) | ConvertFrom-Json
$account = $options.unattend.localAccounts[0].name
$joins = "$($options.domain.mode)" -eq 'postSetup'
function New-Credential([string] $User, [string] $Secret) { New-Object System.Management.Automation.PSCredential $User, (ConvertTo-SecureString $Secret -AsPlainText -Force) }
# « .\compte » désigne toujours le compte local ; sans « .\ », un poste membre d'un domaine cherche le compte dans le domaine.
$credentials = New-Object System.Collections.Generic.List[pscredential]
$credentials.Add((New-Credential ".\$account" $env:NTLIKE_ESSAI_MOTDEPASSE))
$credentials.Add((New-Credential $account $env:NTLIKE_ESSAI_MOTDEPASSE))
if ($joins) { $credentials.Add((New-Credential 'ESSAI\technicien' $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE)) }
$part = if ($VirtualDisk) { 'disque-virtuel' } else { 'installation' }
$screens = Join-Path $ReportDirectory "ecrans-$part"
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

# Exécute un bloc dans la machine avec le premier compte accepté ; celui-ci est essayé d'abord la fois suivante.
function Invoke-Guest([scriptblock] $Block, [object[]] $Arguments = @()) {
    $refusal = $null
    foreach ($credential in @($credentials)) {
        try { $result = Invoke-Command -VMName $name -Credential $credential -ScriptBlock $Block -ArgumentList $Arguments -ErrorAction Stop }
        catch {
            if ("$($_.Exception.Message)" -notmatch 'credential|identification') { throw }
            if (-not $refusal) { $refusal = $_ }
            continue
        }
        if ($credential -ne $credentials[0]) {
            Write-Host "Compte utilisé pour les sessions : $($credential.UserName)"
            [void]$credentials.Remove($credential)
            $credentials.Insert(0, $credential)
        }
        return $result
    }
    throw $refusal
}

# État du poste, lu dans la machine : fin de la première session, session ouverte, réglage de l'ouverture automatique (sans mot de passe).
$readState = {
    $ProgressPreference = 'SilentlyContinue'
    # Écrit à chaque passage : la première session n'est terminée que si aucun redémarrage n'est en attente.
    $result = 'C:\Windows\Logs\NTLike\FirstLogon.result.json'
    $logon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    [pscustomobject]@{
        Done = (Test-Path -LiteralPath $result) -and -not ([IO.File]::ReadAllText($result) | ConvertFrom-Json).restartPending
        User = "$((Get-CimInstance Win32_ComputerSystem).UserName)"
        Uptime = ((Get-Date) - (Get-CimInstance Win32_OperatingSystem).LastBootUpTime).TotalMinutes
        Configuring = [bool](Get-ItemProperty 'HKLM:\SYSTEM\Setup').OOBEInProgress
        Setup = Test-Path -LiteralPath 'C:\Windows\Setup\NTLike\State\PostSetup.resume.json'
        Middle = Test-Path -LiteralPath 'C:\Essai\commande.txt'
        Count = $logon.AutoLogonCount
        Kept = $logon.NTLikeAutoLogonCount
        Commands = (Get-Item 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce').GetValueNames() -join ', '
        AutoLogon = 'actif {0}, reste {1}, mis de côté {2}, compte {3}\{4}, mot de passe {5}' -f $logon.AutoAdminLogon, $logon.AutoLogonCount, $logon.NTLikeAutoLogonCount, $logon.DefaultDomainName, $logon.DefaultUserName, $(if ($logon.PSObject.Properties['DefaultPassword']) { 'présent' } else { 'absent' })
    }
}

# Ce que Windows dit de lui-même à Hyper-V, sans ouvrir de session : nom, version, adresse.
function Get-GuestIdentity {
    $identity = [ordered]@{}
    $computer = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$name'"
    foreach ($item in (Get-CimAssociatedInstance -InputObject $computer -ResultClassName Msvm_KvpExchangeComponent).GuestIntrinsicExchangeItems) {
        $values = @{}
        foreach ($property in ([xml]$item).INSTANCE.PROPERTY) { $values[$property.NAME] = $property.VALUE }
        if ($values.Name -in 'FullyQualifiedDomainName', 'OSName', 'OSBuildNumber', 'NetworkAddressIPv4') { $identity[$values.Name] = $values.Data }
    }
    $identity
}

function Show-GuestIdentity {
    try { foreach ($entry in (Get-GuestIdentity).GetEnumerator()) { Write-Host "  $($entry.Key) : $($entry.Value)" } }
    catch { Write-Host "  Informations de la machine illisibles : $($_.Exception.Message)" }
}

# Aucune session possible : les journaux sont lus sur le disque de la machine arrêtée.
function Show-DiskLogs {
    Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
    $number = (Mount-DiskImage -ImagePath $disk -Access ReadOnly -PassThru | Get-DiskImage).Number
    try {
        $root = Get-Partition -DiskNumber $number | Where-Object DriveLetter | ForEach-Object { "$($_.DriveLetter):\" } | Where-Object { Test-Path -LiteralPath "${_}Windows\System32" } | Select-Object -First 1
        if (-not $root) { Write-Host 'Aucune installation de Windows sur le disque de la machine.'; return }
        $files = Get-ChildItem -Path "${root}Windows\Logs\NTLike\*", "${root}Windows\debug\netsetup.log", "${root}Windows\Panther\setuperr.log", "${root}Windows\Panther\UnattendGC\setuperr.log" -File -ErrorAction SilentlyContinue
        foreach ($file in $files) { Write-Host ''; Write-Host "--- $($file.FullName) ($($file.LastWriteTime.ToString('HH:mm:ss')))"; Get-Content -LiteralPath $file.FullName -Tail 120 -Encoding UTF8 | Write-Host }
        Write-Host ''
        Write-Host '--- Ouvertures de session refusées'
        Get-WinEvent -FilterHashtable @{ Path = "${root}Windows\System32\winevt\Logs\Security.evtx"; Id = 4625 } -MaxEvents 5 -ErrorAction SilentlyContinue | ForEach-Object { '{0:HH:mm:ss} {1}\{2} : {3} {4}, type {5}' -f $_.TimeCreated, $_.Properties[6].Value, $_.Properties[5].Value, ('0x{0:X8}' -f $_.Properties[7].Value), ('0x{0:X8}' -f $_.Properties[9].Value), $_.Properties[10].Value } | Write-Host
    }
    finally { Dismount-DiskImage -ImagePath $disk | Out-Null }
}

try {
    Write-Section 'Réseau de la machine virtuelle'
    if ($WithoutNetwork) { Write-Host 'Aucun : la machine est installée sans réseau.' }
    else {
        try {
            if ($joins) {
                Initialize-TestNetwork -DnsServer $script:DomainControllerAddress
                Confirm-That "Contrôleur de domaine d'essai prêt" { Wait-DomainController }
            }
            else { Initialize-TestNetwork }
        }
        catch { Write-Host "Réseau incomplet (la machine sera installée sans Internet) : $($_.Exception.Message)" }
    }

    Write-Section 'Création de la machine virtuelle'
    $disk = Join-Path $WorkDirectory 'disque.vhdx'
    if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force }
    if ($VirtualDisk) { New-VHD -Path $disk -ParentPath $VirtualDisk -Differencing | Out-Null } else { New-VHD -Path $disk -SizeBytes 100GB -Dynamic | Out-Null }
    $MemoryMegabytes = Get-VmMemory $MemoryMegabytes
    $network = if ($WithoutNetwork -or $LateNetwork) { @{} } else { @{ SwitchName = $script:NetworkName } }
    $unplugged = [bool]$LateNetwork -and -not $WithoutNetwork
    New-VM -Name $name -Generation 2 -MemoryStartupBytes ($MemoryMegabytes * 1MB) -VHDPath $disk -Path $WorkDirectory @network | Out-Null
    # Seconde carte, que le preset désigne par son adresse MAC ; débranchée, elle garde son adresse fixe.
    if (-not $WithoutNetwork) { Add-VMNetworkAdapter -VMName $name -Name 'Fixe' -StaticMacAddress '00155D00FE01' }
    Set-VM -Name $name -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
    if (-not $VirtualDisk) { Add-VMDvdDrive -VMName $name -Path $Iso }
    Set-VMFirmware -VMName $name -FirstBootDevice $(if ($VirtualDisk) { Get-VMHardDiskDrive -VMName $name } else { Get-VMDvdDrive -VMName $name }) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
    Start-TestMachine $name $MemoryMegabytes
    $started = Get-Date
    $limit = $started.AddMinutes($TimeoutMinutes)

    Write-Section 'Installation sans intervention'
    $session = $false
    $done = $false
    $lastPicture = [datetime]::MinValue
    $lastState = ''
    $lastLogon = ''
    $lastRefusal = ''
    $closed = New-Object System.Collections.Generic.List[string]
    $withoutAddress = $null
    $cut = $null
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
            $guest = Invoke-Guest $readState
            $done = $guest.Done
            $lastSession = Get-Date
            $logon = "utilisateur « $($guest.User) », ouverture automatique : $($guest.AutoLogon), RunOnce : $($guest.Commands)"
            if ($logon -ne $lastLogon) { Write-Host ('{0,5:N1} min : {1}' -f $minutes, $logon); $lastLogon = $logon }
            if ($PowerCut -and $null -eq $cut -and $guest.Setup -and $guest.Middle) {
                $cut = $minutes
                Write-Host ('{0,5:N1} min : courant coupé au milieu de la phase système' -f $minutes)
                Stop-VM -Name $name -TurnOff -Force
                Start-VM -Name $name
                continue
            }
            if (-not $session) { $session = $true; $firstSession = $minutes; Write-Host ('{0,5:N1} min : session PowerShell ouverte avec le compte {1}' -f $minutes, $account); Show-Screen 'session' -Always }
            if ($unplugged -and ($minutes - $firstSession -ge 10 -or -not $guest.Configuring)) {
                Show-Screen 'raccordement' -Always
                Connect-VMNetworkAdapter -VMName $name -SwitchName $script:NetworkName
                $unplugged = $false
                Write-Host ('{0,5:N1} min : carte réseau raccordée' -f $minutes)
                Confirm-That 'Configuration de Windows terminée sans réseau' { if ($guest.Configuring) { 'encore en cours après 10 minutes' } else { $true } }
            }
            if ($done) { Write-Host ('{0,5:N1} min : première ouverture de session terminée' -f $minutes); break }
            if (-not ($guest.User -or $guest.Configuring -or $guest.Setup) -and $guest.Uptime -ge 5) {
                # Un poste sans personne resterait là : l'échec est noté, puis l'essai fait ouvrir la session pour contrôler la suite.
                Write-Host ('{0,5:N1} min : aucune session ouverte 5 minutes après le démarrage' -f $minutes)
                Show-Screen 'session-fermee' -Always
                $closed.Add(('{0:N1} min ({1})' -f $minutes, $guest.AutoLogon))
                if ($closed.Count -gt 3) { break }
                Invoke-Guest {
                    param([string] $User, [string] $Secret)
                    $key = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
                    $values = @{ AutoAdminLogon = '1'; DefaultUserName = $User; DefaultDomainName = $env:COMPUTERNAME; DefaultPassword = $Secret }
                    foreach ($value in $values.Keys) { Set-ItemProperty -LiteralPath $key -Name $value -Value $values[$value] }
                    Set-ItemProperty -LiteralPath $key -Name AutoLogonCount -Value 5 -Type DWord
                    Restart-Computer -Force
                } @($account, $env:NTLIKE_ESSAI_MOTDEPASSE)
            }
        }
        catch {
            if (-not $session) {
                if ($_.Exception.Message -ne $lastRefusal) { $lastRefusal = $_.Exception.Message; Write-Host ('{0,5:N1} min : pas encore de session ({1})' -f $minutes, $lastRefusal) }
                # Une adresse 169.254 signale un réseau d'essai en panne : inutile d'attendre la fin du délai.
                $address = try { "$((Get-GuestIdentity).NetworkAddressIPv4)" } catch { '' }
                if ($WithoutNetwork -or $address -notlike '*169.254.*') { $withoutAddress = $null; continue }
                if (-not $withoutAddress) { $withoutAddress = Get-Date }
                if (((Get-Date) - $withoutAddress).TotalMinutes -lt 10) { continue }
                Write-Host "Le poste n'obtient aucune adresse du serveur DHCP depuis 10 minutes ($address) : arrêt."
                break
            }
            Write-Host ('{0,5:N1} min : session interrompue ({1})' -f $minutes, $_.Exception.Message)
            if (((Get-Date) - $lastSession).TotalMinutes -ge 12) { Write-Host 'Plus aucune session depuis 12 minutes : arrêt.'; break }
        }
    }
    Show-Screen 'fin' -Always
    Confirm-That 'Windows est installé et la première session est terminée' { [bool]$done } ('en {0:N0} min' -f ((Get-Date) - $started).TotalMinutes)
    Confirm-That 'Session ouverte sans personne après chaque redémarrage' { if ($closed.Count) { $closed -join ' ; ' } else { $true } }
    if ($PowerCut) { Confirm-That 'Courant coupé au milieu de la phase système' { if ($null -ne $cut) { $true } else { 'la phase était finie avant la coupure' } } }
    Show-GuestIdentity
    try { [void](Invoke-Guest { $env:COMPUTERNAME }) }
    catch {
        $reason = $_.Exception.Message
        Show-DiskLogs
        throw "Aucune session possible sur le poste : $reason"
    }

    if ($WithoutNetwork) {
        # Attendus sans réseau : la jonction au domaine échoue, les logiciels d'Internet sont reportés.
        $texts = @(Invoke-Guest { Get-ChildItem 'C:\Windows\Logs\NTLike' -Filter '*.result.json' -File | ForEach-Object { [IO.File]::ReadAllText($_.FullName) } })
        $steps = @($texts | ForEach-Object { ($_ | ConvertFrom-Json).steps } | ForEach-Object { $_ })
        foreach ($step in $steps) { Write-Host ('  {0,-9} {1,5} s  {2} {3}' -f $step.status, $step.seconds, $step.name, $step.message) }
        Confirm-That 'Étapes sans réseau : aucun autre échec' {
            $failed = @($steps | Where-Object { $_.status -eq 'Failed' -and "$($_.name) $($_.message)" -notmatch 'domaine|réseau|Internet' })
            if ($failed) { ($failed | ForEach-Object { "$($_.name) : $($_.message)" }) -join ' ; ' } else { $true }
        }
        Confirm-That 'Rapport du poste écrit sans réseau' {
            $text = Invoke-Guest { $file = 'C:\Windows\Logs\NTLike\Report.json'; if (Test-Path $file) { [IO.File]::ReadAllText($file) } }
            if ($text -and ("$text" | ConvertFrom-Json).verdict -in 'right', 'review', 'failed') { $true } else { 'absent' }
        }
        exit [Math]::Min(1, (Save-Checks $ReportDirectory $part))
    }

    Write-Section 'Redémarrage'
    Confirm-That 'Fichiers de réponses supprimés à la fin de la première session' {
        $cleanLimit = (Get-Date).AddMinutes(4)
        do {
            Start-Sleep -Seconds 20
            $left = @(Invoke-Guest { @('C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\Panther\Unattend\unattend.xml', 'C:\Windows\System32\Sysprep\unattend.xml', 'C:\unattend.xml', 'C:\autounattend.xml' | Where-Object { Test-Path -LiteralPath $_ }) })
        } while ($left -and (Get-Date) -lt $cleanLimit)
        if ($left) { $left -join ', ' } else { $true }
    }
    $guest = Invoke-Guest $readState
    Write-Host "Ouverture automatique : $($guest.AutoLogon)"
    Confirm-Equal 'Ouvertures automatiques restantes' "$($options.unattend.autoLogon.logonCount - 1)|" "$($guest.Count)|$($guest.Kept)"
    # Partage que le lecteur réseau T: attend à l'ouverture de session suivante.
    Invoke-Guest { $null = New-SmbShare -Name Essai -Path 'C:\Essai' -ReadAccess ([Security.Principal.SecurityIdentifier] 'S-1-1-0').Translate([Security.Principal.NTAccount]).Value -ErrorAction SilentlyContinue }
    $bootTime = { (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('s') }
    $before = "$(Invoke-Guest $bootTime)"
    Invoke-Guest { & shutdown.exe /r /t 5 | Out-Null }
    Confirm-That 'Le poste redémarre' {
        $restartLimit = (Get-Date).AddMinutes(10)
        while ((Get-Date) -lt $restartLimit) {
            Start-Sleep -Seconds 10
            try { if ("$(Invoke-Guest $bootTime)" -gt $before) { return $true } } catch { }
        }
        'aucune session en 10 minutes'
    }
    Show-Screen 'redemarrage' -Always

    Write-Section 'Contrôle du poste'
    Start-Sleep -Seconds 60
    $guest = Invoke-Guest $readState
    Write-Host "Ouverture automatique : $($guest.AutoLogon)"
    Confirm-That 'Session ouverte par la dernière ouverture automatique' { if ($guest.User -like "*\$account") { $true } else { "utilisateur « $($guest.User) »" } }
    $json = Invoke-Guest {
        param([string] $Account)
        $ProgressPreference = 'SilentlyContinue'
        function Read-Log([string] $Path) { if (Test-Path -LiteralPath $Path) { [IO.File]::ReadAllText($Path) } }
        $cs = Get-CimInstance Win32_ComputerSystem
        $os = Get-CimInstance Win32_OperatingSystem
        $sid = (Get-LocalUser -Name $Account).SID.Value
        $explorer = "Registry::HKEY_USERS\$sid\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced"
        [ordered]@{
            Ordinateur = $env:COMPUTERNAME; Groupe = $cs.Workgroup; DansUnDomaine = $cs.PartOfDomain; Domaine = $cs.Domain
            CanalSecurise = $(if ($cs.PartOfDomain) { try { Test-ComputerSecureChannel } catch { $_.Exception.Message } })
            Systeme = $os.Caption; Version = $os.Version; Langues = @($os.MUILanguages); Proprietaire = $os.RegisteredUser; Organisation = $os.Organization
            Culture = (Get-Culture).Name; LangueSysteme = (Get-WinSystemLocale).Name; Fuseau = (Get-TimeZone).Id
            Clavier = "$((Get-ItemProperty "Registry::HKEY_USERS\$sid\Keyboard Layout\Preload" -ErrorAction SilentlyContinue).'1')"
            Comptes = @(Get-LocalUser | ForEach-Object { '{0} ({1}) {2}' -f $_.Name, $_.FullName, $(if ($_.Enabled) { 'actif' } else { 'désactivé' }) })
            Administrateurs = @(([ADSI] "WinNT://./$((Get-LocalGroup -SID 'S-1-5-32-544').Name),group").psbase.Invoke('Members') | ForEach-Object {
                    $member = New-Object Security.Principal.SecurityIdentifier ([byte[]] $_.GetType().InvokeMember('objectSid', 'GetProperty', $null, $_, $null)), 0
                    try { $member.Translate([Security.Principal.NTAccount]).Value } catch { $member.Value }
                })
            Partitions = @(Get-Partition -DiskNumber 0 | ForEach-Object { '{0}: {1} {2:N0} Mo {3}' -f $_.PartitionNumber, $_.Type, ($_.Size / 1MB), $_.DriveLetter })
            Recuperation = (& reagentc.exe /info | Out-String)
            Applications = @(Get-AppxPackage -AllUsers | ForEach-Object Name | Sort-Object -Unique)
            Fonctionnalites = @(Get-WindowsOptionalFeature -Online | Where-Object FeatureName -in 'TelnetClient', 'NetFx3', 'WorkFolders-Client' | ForEach-Object { "$($_.FeatureName)=$($_.State)" })
            Services = @(Get-Service SysMain, RemoteRegistry, WSearch, TermService -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name)=$($_.StartType)" })
            Pilotes = @(Get-WindowsDriver -Online | ForEach-Object { Split-Path -Leaf $_.OriginalFileName })
            Logiciels = @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object DisplayName | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" })
            RegistreImporte = "$((Get-ItemProperty 'HKLM:\SOFTWARE\NTLike\Essai' -ErrorAction SilentlyContinue).'Importé')|$((Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\NTLike\Essai' -ErrorAction SilentlyContinue).Vue)"
            BureauDistance = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server').fDenyTSConnections
            ExtensionsVisibles = (Get-ItemProperty $explorer -ErrorAction SilentlyContinue).HideFileExt
            Essai = @(Get-ChildItem 'C:\Essai' -Recurse -File -ErrorAction SilentlyContinue | Where-Object Length -lt 1000 | ForEach-Object { '{0} : {1}' -f $_.FullName, "$(Get-Content -LiteralPath $_.FullName -TotalCount 1 -Encoding UTF8)" })
            SeptZip = @('C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe' | Where-Object { Test-Path -LiteralPath $_ })
            Reponses = @('C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\System32\Sysprep\unattend.xml', 'C:\unattend.xml' | Where-Object { Test-Path -LiteralPath $_ })
            Charge = @(Get-ChildItem 'C:\Windows\Setup\NTLike' -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object FullName)
            Taches = @(Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName) $($_.State)" })
            Declencheurs = @(
                if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\NTLikeLaunch') { 'service NTLikeLaunch' }
                foreach ($trigger in 'PreOobe', 'PostOobe') { if ((Get-ItemProperty "HKLM:\SYSTEM\Setup\FirstBoot\$trigger" -ErrorAction SilentlyContinue).NTLike) { "FirstBoot\$trigger" } }
                if (Get-ScheduledTask -TaskPath '\NTLike\' -TaskName PostSetupLaunch -ErrorAction SilentlyContinue) { 'tâche PostSetupLaunch' }
            )
            EcranOuverture = $(try { Add-Type -AssemblyName System.Drawing; $picture = New-Object System.Drawing.Bitmap 'C:\Windows\Web\Screen\img100.jpg'; $pixel = $picture.GetPixel(5, 5); '{0},{1},{2}' -f $pixel.R, $pixel.G, $pixel.B; $picture.Dispose() } catch { $_.Exception.Message })
            EmpreinteEcran = "$((Get-FileHash -LiteralPath 'C:\Windows\Web\Screen\img100.jpg' -ErrorAction SilentlyContinue).Hash)"
            FondEcran = "$((Get-ItemProperty "Registry::HKEY_USERS\$sid\Control Panel\Desktop" -ErrorAction SilentlyContinue).WallPaper)"
            Variables = @('NTLIKE_ESSAI', 'Path' | ForEach-Object { '{0}={1}' -f $_, [Environment]::GetEnvironmentVariable($_, 'Machine') })
            Autorisation = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp').UserAuthentication
            CertificatsRacine = @(Get-ChildItem Cert:\LocalMachine\Root | ForEach-Object Thumbprint)
            CertificatsPersonnels = @(Get-ChildItem Cert:\LocalMachine\My | ForEach-Object { '{0} {1}' -f $_.Subject, $_.HasPrivateKey })
            Hote = "$((Resolve-DnsName essai-hote.ntlike.test -Type A -ErrorAction SilentlyContinue).IPAddress)"
            Parefeu = @(Get-NetFirewallRule -DisplayName 'Essai*' -ErrorAction SilentlyContinue | ForEach-Object { '{0} {1} {2} {3}' -f $_.DisplayName, $_.Direction, $_.Action, "$(($_ | Get-NetFirewallPortFilter).LocalPort -join ',')" })
            ServiceAjoute = "$(Get-CimInstance Win32_Service -Filter "Name='EssaiService'" | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.DisplayName, $_.StartMode, $_.StartName, $_.PathName })"
            TachesEssai = @(Get-ScheduledTask -TaskPath '\Essai\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName) $($_.State)" })
            Polices = @(Add-Type -AssemblyName System.Drawing; (New-Object System.Drawing.Text.InstalledFontCollection).Families | Where-Object Name -like 'DejaVu*' | ForEach-Object Name)
            Imprimantes = @(Get-Printer -ErrorAction SilentlyContinue | ForEach-Object { '{0} | {1} | {2}' -f $_.Name, $_.DriverName, $_.PortName })
            StrategieOrdinateur = "$((Get-ItemProperty 'HKLM:\SOFTWARE\Policies\NTLike\Essai' -ErrorAction SilentlyContinue).Ordinateur)"
            StrategieUtilisateur = "$((Get-ItemProperty "Registry::HKEY_USERS\$sid\Software\Policies\NTLike\Essai" -ErrorAction SilentlyContinue).Utilisateur)"
            Alimentation = (& powercfg.exe /getactivescheme | Out-String)
            Hibernation = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Power').HibernateEnabled
            ProfilsWifi = @(Get-ChildItem 'C:\ProgramData\Microsoft\Wlansvc\Profiles' -Recurse -File -Force -ErrorAction SilentlyContinue).Count
            ErreursServices = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Level = 1, 2 } -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Message)" } | Sort-Object -Unique)
            ErreursTaches = @(Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-TaskScheduler/Operational'; Level = 1, 2 } -MaxEvents 40 -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Message)" } | Sort-Object -Unique)
            ToutesTaches = @(Get-ScheduledTask | ForEach-Object { '{0}{1}|{2}' -f $_.TaskPath, $_.TaskName, $_.State })
            TousServices = @(Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services' | ForEach-Object PSChildName)
            ApplicationsSysteme = @(Get-ChildItem 'C:\Windows\SystemApps' -Directory -Force | ForEach-Object Name)
            PilotesOrigine = @(Get-ChildItem 'C:\Windows\INF' -Filter *.inf -File -Force | ForEach-Object Name)
            WebView2 = Test-Path 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application'
            Redemarrages = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1074 } -Oldest -ErrorAction SilentlyContinue | ForEach-Object { '{0:HH:mm:ss} {1} : {2}' -f $_.TimeCreated, $_.ProviderName, (($_.Properties | ForEach-Object Value) -join ' ; ') })
            CommandesSession = @(Select-String -LiteralPath 'C:\Windows\Panther\UnattendGC\setupact.log' -Pattern 'FirstLogon', 'SynchronousCommand', 'RunOnce', 'AutoLogon', 'reboot' -ErrorAction SilentlyContinue | Select-Object -Last 80 | ForEach-Object Line)
            Cartes = @(Get-NetAdapter | ForEach-Object { '{0} | {1} | {2}' -f $_.Name, $_.MacAddress, $_.Status })
            AdressesFixes = @(Get-NetIPAddress -PrefixOrigin Manual -ErrorAction SilentlyContinue | Where-Object InterfaceAlias -like 'Essai*' | ForEach-Object { '{0} | {1}/{2}' -f $_.InterfaceAlias, $_.IPAddress, $_.PrefixLength })
            ServeursDns = @(Get-DnsClientServerAddress -InterfaceAlias 'Essai fixe' -AddressFamily IPv4 -ErrorAction SilentlyContinue | ForEach-Object ServerAddresses)
            LiaisonIPv6 = "$((Get-NetAdapterBinding -Name 'Essai fixe' -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue).Enabled)"
            NetBios = "$((Get-CimInstance Win32_NetworkAdapterConfiguration -Filter "InterfaceIndex=$((Get-NetAdapter -Name Essai -ErrorAction SilentlyContinue).ifIndex -as [int])").TcpipNetbiosOptions)"
            TypeReseau = "$((Get-NetConnectionProfile -InterfaceAlias Essai -ErrorAction SilentlyContinue).NetworkCategory)"
            ProxyServices = (& netsh.exe winhttp show proxy | Out-String)
            ProxyComptes = "$((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue).ProxyServer)|$((Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue).ProxySettingsPerUser)"
            Lecteurs = @(Get-Content -LiteralPath (Join-Path (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath 'AppData\Local\NTLike\NetworkDrives.log') -Encoding UTF8 -ErrorAction SilentlyContinue)
            Adresses = @(Get-NetIPAddress -AddressFamily IPv4 | ForEach-Object IPAddress)
            ErreursInstallation = "$(Get-Content 'C:\Windows\Panther\setuperr.log' -Tail 25 -ErrorAction SilentlyContinue | Out-String)$(Get-Content 'C:\Windows\Panther\UnattendGC\setuperr.log' -Tail 25 -ErrorAction SilentlyContinue | Out-String)"
            Journaux = @(Get-ChildItem 'C:\Windows\Logs\NTLike', 'C:\Windows\debug\netsetup.log' -File -ErrorAction SilentlyContinue | Where-Object Name -notlike '*transcript*' | ForEach-Object { [ordered]@{ Nom = $_.Name; Texte = (Read-Log $_.FullName) } })
        } | ConvertTo-Json -Depth 6
    } @($account)
    $facts = "$json" | ConvertFrom-Json
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "poste-$part.json"), "$json", (New-Object System.Text.UTF8Encoding $false))
    foreach ($property in $facts.PSObject.Properties) {
        if ($property.Name -in 'Journaux', 'ToutesTaches', 'TousServices', 'ApplicationsSysteme', 'PilotesOrigine', 'CertificatsRacine') { continue }
        $separator = if ($property.Name -in 'Redemarrages', 'CommandesSession') { "`n    " } else { ' | ' }
        Write-Host ('  {0} : {1}' -f $property.Name, ((@($property.Value) | ForEach-Object { "$_".Trim() }) -join $separator))
    }
    foreach ($log in $facts.Journaux) { Write-Host ''; Write-Host "--- $($log.Nom)"; Write-Host $log.Texte }

    Confirm-That "Nom de l'ordinateur" { if ($facts.Ordinateur -match '^ESSAI-[A-Z0-9]{5}$') { $true } else { $facts.Ordinateur } } $facts.Ordinateur
    if ($joins) {
        Confirm-Equal 'Poste membre du domaine' $options.domain.domain $facts.Domaine
        Confirm-Equal 'Canal sécurisé avec le domaine' $true $facts.CanalSecurise
        Confirm-That "Compte ordinateur dans l'unité d'organisation, sous son nom définitif" {
            $computers = @(Find-DomainComputer '*')
            $found = $computers | Where-Object { $_.Nom -eq $facts.Ordinateur -and $_.Chemin -eq "CN=$($facts.Ordinateur),$($options.domain.organizationalUnit)" -and $_.NomDns -eq "$($facts.Ordinateur).$($options.domain.domain)" }
            if ($found -and ($VirtualDisk -or $computers.Count -eq 1)) { $true } else { ($computers | ForEach-Object { "$($_.Chemin) ($($_.NomDns))" }) -join ' ; ' }
        }
        foreach ($group in $options.domain.localAdministrators) { Confirm-That "Administrateur local venu du domaine : $group" { if ($group -in $facts.Administrateurs) { $true } else { $facts.Administrateurs -join ', ' } } }
        Confirm-That 'Session ouverte avec un compte du domaine' {
            $user = New-Credential 'ESSAI\technicien' $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE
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
    $build = [int]($facts.Version -split '\.')[2]
    $recovery = @(Get-RemovalBundles $options $build | Where-Object id -eq 'windows-re').Count -eq 0
    if ($recovery) { Confirm-That 'Partition de récupération active' { if ($facts.Recuperation -match 'Enabled|Activé') { $true } else { $facts.Recuperation } } }
    Confirm-Equal 'Bureau à distance autorisé' 0 $facts.BureauDistance

    Write-Section 'Retraits toujours effectifs'
    Confirm-Removed 'Applications absentes' $facts.Applications (Get-RemovalPatterns $options 'removeAppx' $build)
    Confirm-Removed 'Applications système absentes' $facts.ApplicationsSysteme (Get-RemovalPatterns $options 'removeSystemApps' $build)
    Confirm-Removed 'Tâches absentes' $facts.ToutesTaches (Get-RemovalPatterns $options 'removeTasks' $build) { ($_ -split '\|')[0] }
    Confirm-Removed 'Services absents' $facts.TousServices (Get-RemovalPatterns $options 'removeServices' $build)
    Confirm-Removed "Pilotes d'origine absents" $facts.PilotesOrigine (Get-RemovalPatterns $options 'removeInboxDrivers' $build)
    foreach ($task in $options.components.disableTasks) { Confirm-That "Tâche désactivée : $task" { $state = $facts.ToutesTaches | Where-Object { ($_ -split '\|')[0] -like $task }; if ("$state" -like '*|Disabled') { $true } else { "$state" } } }
    $paths = @(Get-RemovalPatterns $options 'removePaths' $build | Where-Object { $_ -notlike '!*' })
    Confirm-That 'Fichiers et dossiers absents' {
        # Windows recrée les dossiers de données de ProgramData à son démarrage ; WebView2, gardé, recrée EdgeCore à chaque mise à jour.
        $left = @(Invoke-Guest { param([string[]] $Paths) $Paths | ForEach-Object { Get-Item -Path (Join-Path 'C:\' $_) -Force -ErrorAction SilentlyContinue } | ForEach-Object FullName } @(, $paths) | Where-Object { $_ -notlike 'C:\ProgramData\*' -and -not ($facts.WebView2 -and $_ -eq 'C:\Program Files (x86)\Microsoft\EdgeCore') })
        if ($left) { $left -join ', ' } else { $true }
    }

    Write-Section 'Ajouts'
    $root = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, [IO.File]::ReadAllBytes((Join-Path $inputs 'Certificats\racine.cer')))
    Confirm-That 'Certificat racine approuvé' { $root.Thumbprint -in $facts.CertificatsRacine }
    Confirm-That 'Certificat du poste avec sa clé' { 'CN=NTLike Essai Poste True' -in $facts.CertificatsPersonnels }
    Confirm-That 'Carte réseau choisie par son adresse MAC' { if (@($facts.Cartes | Where-Object { $_ -like 'Essai fixe | 00-15-5D-00-FE-01 | *' }).Count -eq 1) { $true } else { $facts.Cartes -join ' ; ' } }
    Confirm-That 'Adresse fixe' { if ('Essai fixe | 192.0.2.50/24' -in $facts.AdressesFixes) { $true } else { $facts.AdressesFixes -join ' ; ' } }
    Confirm-Equal 'Serveur DNS de la carte' '192.0.2.53' ($facts.ServeursDns -join ',')
    Confirm-Equal 'IPv6 retiré de la carte' 'False' $facts.LiaisonIPv6
    Confirm-That 'Première carte connectée renommée' { if (@($facts.Cartes | Where-Object { $_ -like 'Essai | *' }).Count -eq 1) { $true } else { $facts.Cartes -join ' ; ' } }
    Confirm-Equal 'NetBIOS désactivé' '2' $facts.NetBios
    Confirm-That 'Type de réseau' { if ($facts.TypeReseau -in 'Private', 'DomainAuthenticated') { $true } else { $facts.TypeReseau } } $facts.TypeReseau
    Confirm-That 'Proxy des services' { if ($facts.ProxyServices.Contains('proxy.ntlike.test:3128')) { $true } else { $facts.ProxyServices } }
    Confirm-Equal 'Proxy de tous les comptes' 'proxy.ntlike.test:3128|0' $facts.ProxyComptes
    Confirm-That 'Lecteur réseau connecté' { if (@($facts.Lecteurs | Where-Object { $_ -like '*T: connecté à \\localhost\Essai.' }).Count -ge 1) { $true } else { $facts.Lecteurs -join ' ; ' } }
    Confirm-Equal 'Fichier hosts' $options.additions.hosts[0].address $facts.Hote
    foreach ($rule in $options.additions.firewallRules) { Confirm-That "Règle du pare-feu : $($rule.name)" { @($facts.Parefeu | Where-Object { $_ -like "$($rule.name) *" }).Count -eq 1 } }
    Confirm-That 'Variable NTLIKE_ESSAI' { "NTLIKE_ESSAI=$($options.additions.environmentVariables[0].value)" -in $facts.Variables }
    Confirm-That 'Variable Path complétée' { $path = $facts.Variables | Where-Object { $_ -like 'Path=*' }; if ($path -like '*C:\Windows\system32;*' -and $path.Contains('C:\Essai\outils')) { $true } else { $path } }
    Confirm-That 'Service ajouté' { if ($facts.ServiceAjoute -like "$($options.additions.services[0].displayName)|Manual|NT AUTHORITY\LocalService|*") { $true } else { $facts.ServiceAjoute } }
    foreach ($task in 'Démarrage', 'Importée') { Confirm-That "Tâche ajoutée : $task" { @($facts.TachesEssai | Where-Object { $_ -like "$task *" }).Count -eq 1 } }
    Confirm-That 'Police utilisable' { 'DejaVu Sans Mono' -in $facts.Polices }
    if ($options.additions.printers) { Confirm-That 'Imprimante ajoutée' { $found = @($facts.Imprimantes | Where-Object { $_ -like "$($options.additions.printers[0].name) | *" }); if ($found.Count -eq 1) { $true } else { $facts.Imprimantes -join ' ; ' } } }
    Confirm-Equal "Stratégie de l'ordinateur" 1 $facts.StrategieOrdinateur
    Confirm-Equal "Stratégie de l'utilisateur" 'stratégie é' $facts.StrategieUtilisateur
    Confirm-That "Mode d'alimentation" { if ($facts.Alimentation -match '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c') { $true } else { $facts.Alimentation } }
    Confirm-Equal 'Veille prolongée désactivée' 0 $facts.Hibernation
    Confirm-That "Fond d'écran" { if ($facts.FondEcran) { $true } else { 'non défini' } } $facts.FondEcran
    # Couleur de fond de Images\verrouillage.jpg (New-TestInputs.ps1), à la compression JPEG près.
    Confirm-That "Écran de verrouillage" {
        $wanted = 127, 29, 29
        $seen = "$($facts.EcranOuverture)" -split ','
        if ($seen.Count -eq 3 -and -not @(0..2 | Where-Object { [Math]::Abs([int]$seen[$_] - $wanted[$_]) -gt 12 }).Count) { $true } else { "$($facts.EcranOuverture)" }
    } $facts.EcranOuverture
    $picture = Join-Path $ReportDirectory 'ecran-verrouillage.txt'
    if (Test-Path -LiteralPath $picture) { Write-Host "MESURE : image de l'écran de verrouillage $(if ([IO.File]::ReadAllText($picture) -eq $facts.EmpreinteEcran) { 'inchangée depuis la construction' } else { 'remplacée depuis la construction' })" }
    Confirm-Equal 'Fragment du fichier de réponses (authentification réseau du Bureau à distance)' 0 $facts.Autorisation

    Write-Section 'Personnalisation et post-installation'
    foreach ($expected in 'TelnetClient=Enabled', 'NetFx3=Enabled', 'WorkFolders-Client=Disabled') { Confirm-That "Fonctionnalité $expected" { @($facts.Fonctionnalites | Where-Object { $_ -like "$expected*" }).Count -eq 1 } }
    foreach ($expected in 'SysMain=Disabled', 'RemoteRegistry=Manual') { Confirm-That "Service $expected" { $expected -in $facts.Services } }
    Confirm-Equal 'Extensions de fichiers visibles' 0 $facts.ExtensionsVisibles
    foreach ($file in 'specialize.txt', 'premiere-session.txt', 'commande.txt', 'systeme.txt', 'session-cmd.txt', 'racine.txt', 'lisez-moi.txt', 'été.txt', 'tache-demarrage.txt', 'tache-importee.txt') {
        Confirm-That "Témoin $file" { @($facts.Essai | Where-Object { $_ -like "*\$file : *" }).Count -ge 1 }
    }
    Confirm-That 'Script système exécuté par SYSTEM' { $line = $facts.Essai | Where-Object { $_ -like '*systeme.txt*' }; if ($line -match 'Syst|SYSTEM') { $true } else { "$line" } }
    foreach ($path in 'C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe') { Confirm-That "Logiciel installé : $path" { $path -in $facts.SeptZip } }
    foreach ($software in $options.postSetup.software | Where-Object kind -in 'winget', 'chocolatey') {
        $short = ($software.name -split ' \(')[0]
        Confirm-That "Logiciel installé depuis Internet : $($software.name)" { @($facts.Logiciels | Where-Object { $_.Contains($short) }).Count -ge 1 }
    }
    foreach ($result in $facts.Journaux | Where-Object Nom -like '*.result.json') {
        Confirm-That "Étapes réussies : $($result.Nom)" {
            $steps = @(($result.Texte | ConvertFrom-Json).steps | Where-Object { $_.status -eq 'Failed' })
            if ($steps) { ($steps | ForEach-Object { "$($_.name) : $($_.message)" }) -join ' ; ' } else { $true }
        }
    }
    $results = @{}
    foreach ($log in $facts.Journaux | Where-Object Nom -like '*.result.json') { $results[($log.Nom -replace '\.result\.json$', '')] = $log.Texte | ConvertFrom-Json }
    $witness = { param([string] $File) $line = @($facts.Essai | Where-Object { $_ -like "*\$File : *" })[0]; if ($line) { $line.Substring($line.IndexOf(' : ') + 3).Trim() } }
    $launch = if ($options.postSetup.launch) { "$($options.postSetup.launch)" } else { 'automatic' }
    $triggers = @{ automatic = 'SetupComplete', 'PostOobe', 'Startup'; setupComplete = @('SetupComplete'); afterOobe = 'PostOobe', 'Startup'; beforeOobe = 'Specialize', 'PreOobe', 'Startup'; firstLogon = @('Startup') }[$launch]
    $used = @([regex]::Matches("$(($facts.Journaux | Where-Object Nom -eq 'PostSetup.log').Texte)", 'Déclencheur : (\w+)\.') | ForEach-Object { $_.Groups[1].Value })
    Confirm-That "Phase système lancée une seule fois ($launch)" { if ($used.Count -eq 1 -and $used[0] -in $triggers) { $true } else { "déclencheurs : $($used -join ', ')" } } "$used"
    Confirm-That 'Déclencheurs retirés' { if ($facts.Declencheurs) { $facts.Declencheurs -join ', ' } else { $true } }
    foreach ($journal in @($results.Keys)) {
        Confirm-That "Aucune étape exécutée deux fois : $journal" {
            $twice = @($results[$journal].steps | Group-Object name | Where-Object Count -gt 1 | ForEach-Object Name)
            if ($twice) { $twice -join ' ; ' } else { $true }
        }
    }
    foreach ($skipped in @{ Nom = 'Condition refusée'; Raison = 'condition non remplie' }, @{ Nom = '7-Zip (déjà présent)'; Raison = 'déjà présent' }) {
        Confirm-That "Ignoré : $($skipped.Nom)" {
            $step = $results['PostSetup'].steps | Where-Object { "$($_.name)".EndsWith(" : $($skipped.Nom)") }
            if ($step.status -eq 'Skipped' -and $step.message -like "*$($skipped.Raison)*") { $true } else { "$($step.status) : $($step.message)" }
        }
    }
    Confirm-That 'Condition refusée : rien exécuté' { $null -eq (& $witness 'condition-refusee.txt') }
    foreach ($file in 'condition-remplie.txt', 'avant-redemarrage.txt', 'avant-session.txt', 'archive.7z') { Confirm-That "Témoin $file" { $null -ne (& $witness $file) } }
    $starts = @(1..3 | ForEach-Object { & $witness "demarrage-$_.txt" })
    Confirm-That 'Redémarrages au milieu des logiciels' { $starts.Count -eq 3 -and $starts[0] -lt $starts[1] -and $starts[1] -lt $starts[2] } ($starts -join ', ')
    Confirm-That 'Redémarrages de la phase système (2 demandés)' { if ($results['PostSetup'].restarts -ge 2) { $true } else { "$($results['PostSetup'].restarts)" } } $results['PostSetup'].restarts
    Confirm-That 'Redémarrages de la première session (1 demandé)' { if ($results['FirstLogon'].restarts -ge 1) { $true } else { "$($results['FirstLogon'].restarts)" } } $results['FirstLogon'].restarts
    Confirm-Equal 'Argument secret reçu en entier' $env:NTLIKE_ESSAI_MOTDEPASSE.Length (& $witness 'secret.txt')
    Confirm-Equal 'Fichiers .reg importés (64 bits|32 bits)' 'valeur é|32' $facts.RegistreImporte
    # Rapport du poste : refait après la première session, contre ce que l'essai a constaté.
    $script:computerReport = $null
    Confirm-That 'Rapport du poste : conforme' {
        $reportLimit = (Get-Date).AddMinutes(20)
        do {
            $text = Invoke-Guest { $file = 'C:\Windows\Logs\NTLike\Report.json'; if (Test-Path $file) { [IO.File]::ReadAllText($file) } }
            if ($text) {
                [IO.File]::WriteAllText((Join-Path $ReportDirectory "rapport-$part.json"), "$text", (New-Object System.Text.UTF8Encoding $false))
                $script:computerReport = "$text" | ConvertFrom-Json
                if ($script:computerReport.verdict -eq 'right') { return $true }
                if (-not @($script:computerReport.waiting).Count) { break }
            }
            Start-Sleep -Seconds 30
        } while ((Get-Date) -lt $reportLimit)
        if (-not $script:computerReport) { return 'absent' }
        "$($script:computerReport.verdict) : $((@($script:computerReport.reasons) + @($script:computerReport.waiting)) -join ' ; ')"
    }
    if ($script:computerReport) {
        Confirm-Equal 'Rapport du poste : nom' (Invoke-Guest { $env:COMPUTERNAME }) $script:computerReport.name.current
        Confirm-Equal 'Rapport du poste : image' (Invoke-Guest { (Get-ItemProperty 'HKLM:\SOFTWARE\NTLike\Build' -ErrorAction SilentlyContinue).Id }) $script:computerReport.image.id
        foreach ($phase in 'PostSetup', 'FirstLogon') { Confirm-That "Rapport du poste : phase $phase" { $phase -in @($script:computerReport.phases | ForEach-Object name) } }
        Confirm-That 'Rapport du poste : aucun mot de passe' {
            $written = [IO.File]::ReadAllText((Join-Path $ReportDirectory "rapport-$part.json"))
            $known = @($env:NTLIKE_ESSAI_MOTDEPASSE, $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE | Where-Object { $_ })
            if ($known | Where-Object { $written.Contains($_) }) { 'mot de passe trouvé' } else { $true }
        }
        Confirm-That 'Rapport du poste : logiciels' {
            $expected = @($options.postSetup.software | Where-Object { $_.enabled -ne $false } | ForEach-Object name)
            $absent = @($expected | Where-Object { $_ -notin @($script:computerReport.software | ForEach-Object name) })
            if ($absent) { "absents : $($absent -join ' ; ')" } else { $true }
        }
    }
    # Mot de passe de la dernière ouverture automatique : effacé par la tâche de report, dans les minutes qui la suivent.
    Confirm-That "Mot de passe de l'ouverture automatique effacé" {
        $passwordLimit = (Get-Date).AddMinutes(15)
        do {
            $state = Invoke-Guest {
                $logon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
                [pscustomobject]@{
                    Registre = [bool]$logon.PSObject.Properties['DefaultPassword']
                    Taches = @(Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object TaskName) -join ', '
                }
            }
            if (-not $state.Registre -and -not $state.Taches) { return $true }
            Start-Sleep -Seconds 20
        } while ((Get-Date) -lt $passwordLimit)
        "valeur DefaultPassword $(if ($state.Registre) { 'présente' } else { 'absente' }), tâches : $($state.Taches)"
    }
    $secrets = @{}
    foreach ($secret in 'NTLIKE_ESSAI_MOTDEPASSE', 'NTLIKE_ESSAI_MOTDEPASSE_DOMAINE') { if ([Environment]::GetEnvironmentVariable($secret)) { $secrets[$secret] = [Environment]::GetEnvironmentVariable($secret) } }
    Confirm-That 'Aucun mot de passe sur le poste : fichiers, registre, journaux, tâches, secret LSA' {
        $places = @(Invoke-Guest { param([string] $Search, [hashtable] $Secrets) & ([scriptblock]::Create($Search)) -Secrets $Secrets } @([IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\src\Ntlike.Core\Templates\Trials\Find-Secrets.ps1')), $secrets))
        if ($places) { ($places | ForEach-Object { "$($_.Lieu) ($($_.Forme), $($_.Secret))" }) -join ' ; ' } else { $true }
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
exit [Math]::Min(1, (Save-Checks $ReportDirectory $part))
