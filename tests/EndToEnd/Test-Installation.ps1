<#
.SYNOPSIS
  Installe l'ISO produite dans une machine virtuelle Hyper-V, sans intervention, puis contrôle le poste obtenu.
  Avec -VirtualDisk, la machine démarre directement sur le disque virtuel produit (ouvert en lecture seule).
  Avec -LateNetwork, sa carte réseau n'est raccordée qu'une fois Windows configuré, ou quand la phase système attend le réseau depuis une
  minute et demie : aucune page ne doit réclamer Internet, et cette phase doit attendre, puis continuer.
  Avec -WithoutNetwork, elle n'est jamais raccordée : seule la fin de l'installation, sans personne, est contrôlée.
  Avec -PowerCut, le courant est coupé pendant l'étape « Étape coupée » de la phase système, que Invoke-FullTest.ps1 active.
  Avec -AskedName, le preset fait demander le nom pendant l'installation : un nom refusé, puis celui-ci, sont tapés au clavier de la
  machine. Seulement des lettres placées de même sur les claviers français, anglais et allemand : la disposition de cette passe est inconnue.
.DESCRIPTION
  La machine n'a ni TPM ni démarrage sécurisé exigé : le contournement des vérifications de Windows 11 est donc essayé pour de vrai.
  Le poste est interrogé par PowerShell Direct avec le compte créé par le fichier de réponses.
  Si le preset joint un domaine, celui-ci doit être le domaine d'essai (domain\Start-DomainController.ps1).
  L'écran est imprimé dans le journal (JPEG en base64) à chaque changement notable, comme tout ce qui sert à comprendre un échec : les
  fichiers du rapport ne se téléchargent pas toujours.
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
    [ValidatePattern('^[B-LN-PR-VX]*$')] [string] $AskedName = '',
    [switch] $KeepMachine
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
. (Join-Path $PSScriptRoot 'Removals.ps1')
$vmName = 'ntlike-essai'
$kind = if ($VirtualDisk) { 'disque-virtuel' } else { 'installation' }
$inputs = Split-Path -Parent $Preset
$options = [IO.File]::ReadAllText($Preset, $script:Utf8) | ConvertFrom-Json
$account = $options.unattend.localAccounts[0].name
$joins = "$($options.domain.mode)" -eq 'postSetup'
$removes = [bool]$options.components.PSObject.Properties['removeBundles']
$disk = Join-Path $WorkDirectory 'disque.vhdx'
$screens = Join-Path $ReportDirectory "ecrans-$kind"
New-Item -ItemType Directory -Force -Path $screens, $WorkDirectory | Out-Null

function New-Credential([string] $User, [string] $Secret) { New-Object System.Management.Automation.PSCredential $User, (ConvertTo-SecureString $Secret -AsPlainText -Force) }
# « .\compte » désigne toujours le compte local ; sans « .\ », un poste membre d'un domaine cherche le compte dans le domaine.
$credentials = New-Object System.Collections.Generic.List[pscredential]
$credentials.Add((New-Credential ".\$account" $env:NTLIKE_ESSAI_MOTDEPASSE))
$credentials.Add((New-Credential $account $env:NTLIKE_ESSAI_MOTDEPASSE))
if ($joins) { $credentials.Add((New-Credential 'ESSAI\technicien' $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE)) }

# Ce que chaque partie laisse aux suivantes.
$script:LastScreen = $null
$script:Begun = $null                 # démarrage de la machine
$script:Minutes = 0                   # écoulées depuis
$script:Memory = $MemoryMegabytes
$script:Running = $script:Reachable = $script:Finished = $false
$script:Shared = $script:Restarted = $script:LastLogon = $false
$script:Awaited = $false              # carte raccordée pendant que la phase système l'attendait
$script:Cut = ''                      # coupure faite par l'essai, ou étape déjà interrompue par Windows
$script:Named = -not $AskedName        # question du nom finie, ou absente
$script:Build = 0                     # version de Windows installée
$script:Removed = @()                 # ensembles que le preset y retire
$script:Facts = $null
$script:Classes = @()                 # valeurs HKCU\Software\Classes attendues

# --- Machine virtuelle ---

function Show-Screen([string] $Label, [switch] $Always) {
    $file = Join-Path $screens "$Label.jpg"
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $vmName -Path $file 2>&1 | Out-Null
    if (-not (Test-Path -LiteralPath $file)) { return }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if (-not $Always -and $hash -eq $script:LastScreen) { return }
    $script:LastScreen = $hash
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

function Write-Step([string] $Text) { Write-Host ('{0,5:N1} min : {1}' -f $script:Minutes, $Text) }

function Remove-TestMachine {
    if (Get-VM -Name $vmName -ErrorAction SilentlyContinue) {
        Stop-VM -Name $vmName -TurnOff -Force -ErrorAction SilentlyContinue
        Remove-VM -Name $vmName -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force -ErrorAction SilentlyContinue }
}

# Windows installé, l'ISO ne sert plus : elle démarre sans rien demander et réinstallerait tout si la machine redémarrait dessus.
function Remove-Media {
    try { Get-VMDvdDrive -VMName $vmName | Set-VMDvdDrive -Path $null }
    catch { Write-Host "ISO encore dans le lecteur : $($_.Exception.Message)" }
}

# Exécute un bloc dans la machine avec le premier compte accepté ; celui-ci est essayé d'abord la fois suivante.
function Invoke-Guest([scriptblock] $Block, [object[]] $Arguments = @(), [int] $Tries = 1) {
    for ($try = 1; ; $try++) {
        $refusal = $null
        foreach ($credential in $credentials.ToArray()) {
            try { $result = Invoke-Command -VMName $vmName -Credential $credential -ScriptBlock $Block -ArgumentList $Arguments -ErrorAction Stop }
            catch {
                if (-not $refusal) { $refusal = $_ }
                if ("$($_.Exception.Message)" -match 'credential|identification') { continue }
                $refusal = $_
                break
            }
            if ($credential -ne $credentials[0]) {
                Write-Host "Compte utilisé pour les sessions : $($credential.UserName)"
                [void]$credentials.Remove($credential)
                $credentials.Insert(0, $credential)
            }
            return $result
        }
        if ($try -ge $Tries) { throw $refusal }
        Start-Sleep -Seconds 10
    }
}

# Ce que Windows dit de lui-même à Hyper-V, sans ouvrir de session.
function Show-GuestIdentity {
    try {
        $computer = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$vmName'"
        foreach ($item in (Get-CimAssociatedInstance -InputObject $computer -ResultClassName Msvm_KvpExchangeComponent).GuestIntrinsicExchangeItems) {
            $values = @{}
            foreach ($property in ([xml]$item).INSTANCE.PROPERTY) { $values[$property.NAME] = $property.VALUE }
            if ($values.Name -in 'FullyQualifiedDomainName', 'OSName', 'OSBuildNumber') { Write-Host "  $($values.Name) : $($values.Data)" }
        }
    }
    catch { Write-Host "  Informations de la machine illisibles : $($_.Exception.Message)" }
}

# Valeur que la machine publie pour Hyper-V, sans ouvrir de session ; vide si elle n'est pas là.
function Get-GuestValue([string] $Name) {
    try {
        $computer = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$vmName'"
        foreach ($item in (Get-CimAssociatedInstance -InputObject $computer -ResultClassName Msvm_KvpExchangeComponent).GuestExchangeItems) {
            $values = @{}
            foreach ($property in ([xml]$item).INSTANCE.PROPERTY) { $values[$property.NAME] = $property.VALUE }
            if ($values.Name -eq $Name) { return "$($values.Data)" }
        }
    }
    catch { Write-Host "  Valeurs de la machine illisibles : $($_.Exception.Message)" }
    ''
}

# Remplace le contenu de la case (Fin, puis Retour arrière) et le valide avec Entrée.
function Send-Name([string] $Name, [string] $Label) {
    $id = (Get-VM -Name $vmName).Id.ToString()
    $keyboard = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_Keyboard -Filter "SystemName='$id'"
    $press = { param([int[]] $Codes) foreach ($code in $Codes) { Invoke-CimMethod -InputObject $keyboard -MethodName TypeKey -Arguments @{ keyCode = [uint32]$code } | Out-Null; Start-Sleep -Milliseconds 60 } }
    & $press (@(35) + @(8) * 20 + @($Name.ToUpperInvariant().ToCharArray() | ForEach-Object { [int]$_ }))
    Start-Sleep -Seconds 1
    Show-Screen "$Label-saisi" -Always
    & $press 13
    Start-Sleep -Seconds 2
}

# Aucune session possible : les journaux sont lus sur le disque de la machine éteinte, monté en écriture pour que NTFS répare ce que
# l'arrêt brutal a laissé.
function Show-DiskLogs {
    Stop-VM -Name $vmName -TurnOff -Force -ErrorAction SilentlyContinue
    $number = (Mount-DiskImage -ImagePath $disk -PassThru | Get-DiskImage).Number
    try {
        $root = $null
        foreach ($attempt in 1..10) {
            foreach ($partition in Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Where-Object Size -gt 10GB) {
                $letter = "$($partition.DriveLetter)".Trim([char[]] @(0, 32))
                # $WINDOWS.~BT : journaux du programme d'installation, tant qu'il n'a pas fini.
                if ($letter -and ((Test-Path -LiteralPath "${letter}:\Windows\System32") -or (Test-Path -LiteralPath "${letter}:\`$WINDOWS.~BT"))) { $root = "${letter}:\" }
                elseif (-not $letter) { Add-PartitionAccessPath -DiskNumber $number -PartitionNumber $partition.PartitionNumber -AssignDriveLetter -ErrorAction SilentlyContinue }
            }
            if ($root) { break }
            Start-Sleep -Seconds 1
        }
        if (-not $root) {
            Write-Host 'Aucune installation de Windows sur le disque de la machine :'
            Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | ForEach-Object { '  {0} : {1}, {2:N0} Mo' -f $_.PartitionNumber, $_.Type, ($_.Size / 1MB) } | Write-Host
            return
        }
        $files = Get-ChildItem -Path "${root}Windows\Logs\NTLike\*", "${root}Windows\debug\netsetup.log", "${root}Windows\Panther\setuperr.log", "${root}Windows\Panther\UnattendGC\setup*.log", "${root}`$WINDOWS.~BT\Sources\Panther\setup*.log", "${root}Users\*\AppData\Local\NTLike\*", "${root}Users\*\AppData\Local\Temp\NTLike\*" -File -ErrorAction SilentlyContinue
        foreach ($file in $files) { Write-Host ''; Write-Host "--- $($file.FullName) ($($file.LastWriteTime.ToString('HH:mm:ss')))"; Get-Content -LiteralPath $file.FullName -Tail 120 -Encoding UTF8 | Write-Host }
        Write-Host ''
        Write-Host '--- Ouvertures de session refusées'
        Get-WinEvent -FilterHashtable @{ Path = "${root}Windows\System32\winevt\Logs\Security.evtx"; Id = 4625 } -MaxEvents 5 -ErrorAction SilentlyContinue | ForEach-Object { '{0:HH:mm:ss} {1}\{2} : {3} {4}, type {5}' -f $_.TimeCreated, $_.Properties[6].Value, $_.Properties[5].Value, ('0x{0:X8}' -f $_.Properties[7].Value), ('0x{0:X8}' -f $_.Properties[9].Value), $_.Properties[10].Value } | Write-Host
    }
    finally { Dismount-DiskImage -ImagePath $disk | Out-Null }
}

# --- Blocs exécutés dans la machine (Windows PowerShell 5.1) ---

# État du poste pendant l'installation. Get-Content partage le fichier : la lecture ne gêne pas le programme qui l'écrit.
$readState = {
    $ProgressPreference = 'SilentlyContinue'
    function Read-Text([string] $Path) { if (Test-Path -LiteralPath $Path) { "$(Get-Content -LiteralPath $Path -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)" } }
    $logs = 'C:\Windows\Logs\NTLike'
    $now = Get-Date
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime
    $logon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    # Écrit à chaque passage : la première session n'est terminée que si aucun redémarrage n'est en attente.
    $result = try { Read-Text "$logs\FirstLogon.result.json" | ConvertFrom-Json } catch { $null }
    # Depuis quand la phase système attend le réseau.
    $waiting = 0
    $mark = "$(Read-Text "$logs\PostSetup.log")" -split '\r?\n' | Where-Object { $_ -match '^\S+ \S+ \[\w+\] (>>>|<<<) Attente du réseau' } | Select-Object -Last 1
    if ("$mark" -like '*>>>*') { $waiting = ($now - [datetime]::ParseExact($mark.Substring(0, 19), 'yyyy-MM-dd HH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)).TotalSeconds }
    $step = Get-Item -LiteralPath 'C:\Essai\etape-coupee.txt' -ErrorAction SilentlyContinue
    $text = if ($step) { Read-Text $step.FullName } else { '' }
    [pscustomobject]@{
        Done = [bool]($result -and -not $result.restartPending)
        User = "$((Get-CimInstance Win32_ComputerSystem).UserName)"
        Uptime = ($now - $boot).TotalMinutes
        Configuring = [bool](Get-ItemProperty 'HKLM:\SYSTEM\Setup').OOBEInProgress -or "$($logon.DefaultUserName)" -like 'defaultuser*'
        Setup = Test-Path -LiteralPath 'C:\Windows\Setup\NTLike\State\PostSetup.resume.json'
        Waiting = $waiting
        Starts = [regex]::Matches("$text", 'debut').Count
        Ends = [regex]::Matches("$text", 'fin').Count
        StepAge = $(if ($step) { ($now - $step.LastWriteTime).TotalSeconds } else { 0 })
        Count = "$($logon.AutoLogonCount)"
        Kept = "$($logon.NTLikeAutoLogonCount)"
        AutoLogon = 'actif {0}, reste {1}, mis de côté {2}, compte {3}\{4}, mot de passe {5}' -f $logon.AutoAdminLogon, $logon.AutoLogonCount, $logon.NTLikeAutoLogonCount, $logon.DefaultDomainName, $logon.DefaultUserName, $(if ($logon.PSObject.Properties['DefaultPassword']) { 'présent' } else { 'absent' })
        Boot = $boot.ToUniversalTime().ToString('s')
        Size = [long](Get-ChildItem -Path "$logs\*" -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
    }
}

# Fait ouvrir la session que Windows n'a pas ouverte seul.
$openSession = {
    param([string] $User, [string] $Secret)
    $key = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
    $values = @{ AutoAdminLogon = '1'; DefaultUserName = $User; DefaultDomainName = $env:COMPUTERNAME; DefaultPassword = $Secret }
    foreach ($value in $values.Keys) { Set-ItemProperty -LiteralPath $key -Name $value -Value $values[$value] }
    Set-ItemProperty -LiteralPath $key -Name AutoLogonCount -Value 5 -Type DWord
    Restart-Computer -Force
}

# Relevé du poste : chaque fait est lu à part, celui qui échoue est nommé dans « Illisibles » sans faire perdre les autres.
$readFacts = {
    param([string] $Account, [string[]] $Paths, [string[]] $Classes)
    $ProgressPreference = 'SilentlyContinue'
    $ErrorActionPreference = 'Stop'
    $sid = (Get-LocalUser -Name $Account).SID.Value
    $user = "Registry::HKEY_USERS\$sid"
    $cs = Get-CimInstance Win32_ComputerSystem
    $os = Get-CimInstance Win32_OperatingSystem
    function Get-Value([string] $Key, [string] $Name) { (Get-ItemProperty -LiteralPath $Key -ErrorAction SilentlyContinue).$Name }
    function Get-Events([hashtable] $Filter, [int] $Count = 60) { Get-WinEvent -FilterHashtable $Filter -MaxEvents $Count -ErrorAction SilentlyContinue }
    function Get-Pixel([string] $Path) {
        Add-Type -AssemblyName System.Drawing
        $picture = New-Object System.Drawing.Bitmap $Path
        try { $pixel = $picture.GetPixel(5, 5); '{0},{1},{2}' -f $pixel.R, $pixel.G, $pixel.B } finally { $picture.Dispose() }
    }
    function Get-Picture([string] $Path) {
        Add-Type -AssemblyName System.Drawing
        $picture = New-Object System.Drawing.Bitmap $Path
        try { '{0}x{1}|{2}' -f $picture.Width, $picture.Height, (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash } finally { $picture.Dispose() }
    }
    # Un programme qui écrit sur sa sortie d'erreur ne doit pas arrêter le relevé.
    function Get-Output([scriptblock] $Block) { $ErrorActionPreference = 'Continue'; & $Block 2>&1 | Out-String }
    $profileFolder = Get-Value "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" 'ProfileImagePath'
    $guid = { param([string] $Card) (Get-NetAdapter -Name $Card).InterfaceGuid }
    $facts = [ordered]@{
        Ordinateur = { $env:COMPUTERNAME }
        Groupe = { $cs.Workgroup }
        DansUnDomaine = { $cs.PartOfDomain }
        Domaine = { $cs.Domain }
        CanalSecurise = { if ($cs.PartOfDomain) { Test-ComputerSecureChannel } }
        Systeme = { $os.Caption }
        Version = { $os.Version }
        Langues = { $os.MUILanguages }
        Proprietaire = { $os.RegisteredUser }
        Organisation = { $os.Organization }
        Culture = { (Get-Culture).Name }
        LangueSysteme = { (Get-WinSystemLocale).Name }
        Fuseau = { (Get-TimeZone).Id }
        Clavier = { Get-Value "$user\Keyboard Layout\Preload" '1' }
        Comptes = { Get-LocalUser | ForEach-Object { '{0} ({1}) {2}' -f $_.Name, $_.FullName, $(if ($_.Enabled) { 'actif' } else { 'désactivé' }) } }
        AdministrateurIntegre = { Get-LocalUser | Where-Object { "$($_.SID)" -like 'S-1-5-21-*-500' } | ForEach-Object { if ($_.Enabled) { 'actif' } else { 'désactivé' } } }
        Administrateurs = {
            ([ADSI] "WinNT://./$((Get-LocalGroup -SID 'S-1-5-32-544').Name),group").psbase.Invoke('Members') | ForEach-Object {
                $member = $_
                $read = { param([string] $Name) $member.GetType().InvokeMember($Name, 'GetProperty', $null, $member, $null) }
                try { (New-Object Security.Principal.SecurityIdentifier ([byte[]] (& $read 'objectSid')), 0).Translate([Security.Principal.NTAccount]).Value }
                catch { ((& $read 'ADsPath') -split '/' | Select-Object -Last 2) -join '\' }
            }
        }
        Partitions = { Get-Partition -DiskNumber 0 | ForEach-Object { '{0}: {1} {2:N0} Mo {3}' -f $_.PartitionNumber, $_.Type, ($_.Size / 1MB), $_.DriveLetter } }
        Recuperation = { Get-Output { reagentc.exe /info } }
        Applications = { Get-AppxPackage -AllUsers | ForEach-Object Name | Sort-Object -Unique }
        Fonctionnalites = { Get-WindowsOptionalFeature -Online | Where-Object FeatureName -in 'TelnetClient', 'NetFx3', 'WorkFolders-Client' | ForEach-Object { "$($_.FeatureName)=$($_.State)" } }
        Services = { Get-Service SysMain, RemoteRegistry, WSearch, TermService -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name)=$($_.StartType)" } }
        Pilotes = { Get-WindowsDriver -Online | ForEach-Object { Split-Path -Leaf $_.OriginalFileName } }
        Logiciels = { Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object DisplayName | ForEach-Object { "$($_.DisplayName) $($_.DisplayVersion)" } }
        RegistreImporte = { '{0}|{1}' -f (Get-Value 'HKLM:\SOFTWARE\NTLike\Essai' 'Importé'), (Get-Value 'HKLM:\SOFTWARE\WOW6432Node\NTLike\Essai' 'Vue') }
        BureauDistance = { Get-Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' 'fDenyTSConnections' }
        ExtensionsVisibles = { Get-Value "$user\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced" 'HideFileExt' }
        Essai = { Get-ChildItem 'C:\Essai' -Recurse -File -ErrorAction SilentlyContinue | Where-Object Length -lt 1000 | ForEach-Object { '{0} : {1}' -f $_.FullName, "$(Get-Content -LiteralPath $_.FullName -TotalCount 1 -Encoding UTF8 -ErrorAction SilentlyContinue)" } }
        CommandeDirecte = { Get-Content -LiteralPath 'C:\Essai\commande.txt' -ErrorAction SilentlyContinue }
        EtapeCoupee = { Get-Content -LiteralPath 'C:\Essai\etape-coupee.txt' -ErrorAction SilentlyContinue }
        TemoinUtilisateur = { Get-Content -LiteralPath (Join-Path $profileFolder 'AppData\Local\Essai\utilisateur.txt') -ErrorAction SilentlyContinue }
        # HKCU\Software\Classes a sa propre ruche, à côté de celle du compte.
        ClassesCompte = {
            foreach ($value in $Classes) {
                $key, $name = $value.Split('|')[0, 1]
                $item = Get-Item -LiteralPath "${user}_Classes\$key" -ErrorAction SilentlyContinue
                if ($item -and $null -ne $item.GetValue($name)) { '{0}|{1}|{2}' -f $key, $name, $item.GetValue($name) }
            }
        }
        RunCompte = {
            if (-not (Test-Path -LiteralPath $user)) { 'NTLike : registre du compte non chargé' }
            $run = Get-Item -LiteralPath "$user\Software\Microsoft\Windows\CurrentVersion\Run" -ErrorAction SilentlyContinue
            if ($run) { $run.GetValueNames() }
        }
        ActiveSetup = {
            Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Active Setup\Installed Components' | Where-Object { "$($_.GetValue('StubPath'))" -like '*UserFirstLogon*' } | ForEach-Object {
                '{0} : machine {1}, compte {2}' -f $_.PSChildName, $_.GetValue('Version'), (Get-Value "$user\Software\Microsoft\Active Setup\Installed Components\$($_.PSChildName)" 'Version')
            }
        }
        SeptZip = { 'C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe' | Where-Object { Test-Path -LiteralPath $_ } }
        Charge = { Get-ChildItem 'C:\Windows\Setup\NTLike' -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object FullName }
        Declencheurs = {
            if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\NTLikeLaunch') { 'service NTLikeLaunch' }
            foreach ($moment in 'PreOobe', 'PostOobe') { if (Get-Value "HKLM:\SYSTEM\Setup\FirstBoot\$moment" 'NTLike') { "FirstBoot\$moment" } }
            if (Get-ScheduledTask -TaskPath '\NTLike\' -TaskName PostSetupLaunch -ErrorAction SilentlyContinue) { 'tâche PostSetupLaunch' }
        }
        Taches = { Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object { $info = $_ | Get-ScheduledTaskInfo -ErrorAction SilentlyContinue; '{0} {1}, lancée {2}, code {3}' -f $_.TaskName, $_.State, $info.LastRunTime, $info.LastTaskResult } }
        EtatInstallation = { $setup = Get-ItemProperty 'HKLM:\SYSTEM\Setup'; foreach ($name in 'OOBEInProgress', 'SystemSetupInProgress', 'SetupPhase', 'SetupType', 'CmdLine') { "$name=$($setup.$name)" } }
        EcranOuverture = { Get-Pixel 'C:\Windows\Web\Screen\img100.jpg' }
        EmpreinteEcran = { (Get-FileHash -LiteralPath 'C:\Windows\Web\Screen\img100.jpg').Hash }
        FondEcran = { Get-Value "$user\Control Panel\Desktop" 'WallPaper' }
        ImageFond = { Get-Picture 'C:\Windows\Web\Wallpaper\Windows\img0.jpg' }
        ImageEcran = { Get-Picture 'C:\Windows\Web\Screen\img100.jpg' }
        CouleurFond = { Get-Pixel (Get-Value "$user\Control Panel\Desktop" 'WallPaper') }
        Variables = { foreach ($name in 'NTLIKE_ESSAI', 'Path') { '{0}={1}' -f $name, [Environment]::GetEnvironmentVariable($name, 'Machine') } }
        Autorisation = { Get-Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp' 'UserAuthentication' }
        CertificatsRacine = { Get-ChildItem Cert:\LocalMachine\Root | ForEach-Object Thumbprint }
        CertificatsPersonnels = { Get-ChildItem Cert:\LocalMachine\My | ForEach-Object { '{0} {1}' -f $_.Subject, $_.HasPrivateKey } }
        Hote = { (Resolve-DnsName essai-hote.ntlike.test -Type A -ErrorAction SilentlyContinue).IPAddress }
        Parefeu = { Get-NetFirewallRule -DisplayName 'Essai*' -ErrorAction SilentlyContinue | ForEach-Object { '{0} {1} {2} {3}' -f $_.DisplayName, $_.Direction, $_.Action, "$(($_ | Get-NetFirewallPortFilter).LocalPort -join ',')" } }
        ServiceAjoute = { Get-CimInstance Win32_Service -Filter "Name='EssaiService'" | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.DisplayName, $_.StartMode, $_.StartName, $_.PathName } }
        TachesEssai = { Get-ScheduledTask -TaskPath '\Essai\' -ErrorAction SilentlyContinue | ForEach-Object { "$($_.TaskName) $($_.State)" } }
        Polices = { Add-Type -AssemblyName System.Drawing; (New-Object System.Drawing.Text.InstalledFontCollection).Families | Where-Object Name -like 'DejaVu*' | ForEach-Object Name }
        Imprimantes = { Get-Printer -ErrorAction SilentlyContinue | ForEach-Object { '{0} | {1} | {2}' -f $_.Name, $_.DriverName, $_.PortName } }
        StrategieOrdinateur = { Get-Value 'HKLM:\SOFTWARE\Policies\NTLike\Essai' 'Ordinateur' }
        StrategieUtilisateur = { Get-Value "$user\Software\Policies\NTLike\Essai" 'Utilisateur' }
        Alimentation = { Get-Output { powercfg.exe /getactivescheme } }
        Hibernation = { Get-Value 'HKLM:\SYSTEM\CurrentControlSet\Control\Power' 'HibernateEnabled' }
        ProfilsWifi = { @(Get-ChildItem 'C:\ProgramData\Microsoft\Wlansvc\Profiles' -Recurse -File -Force -ErrorAction SilentlyContinue).Count }
        Cartes = { Get-NetAdapter | ForEach-Object { '{0} | {1} | {2}' -f $_.Name, $_.MacAddress, $_.Status } }
        # Une adresse posée sur une carte débranchée n'est pas toujours rendue par Get-NetIPAddress : le registre fait foi.
        CarteFixe = { $card = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$(& $guid 'Essai fixe')"; 'DHCP {0} | {1}/{2} | DNS {3}' -f $card.EnableDHCP, ($card.IPAddress -join ','), ($card.SubnetMask -join ','), $card.NameServer }
        # Carte débranchée : Windows garde EnableDHCP à 1 et note dans DisableDhcpOnConnect qu'il le retirera au raccordement.
        CarteFixeDhcp = { $card = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$(& $guid 'Essai fixe')"; 'DHCP retiré au raccordement {0} | interface {1}' -f $card.DisableDhcpOnConnect, (Get-NetIPInterface -InterfaceAlias 'Essai fixe' -AddressFamily IPv4 -ErrorAction SilentlyContinue).Dhcp }
        AdressesFixes = { Get-NetIPAddress -InterfaceAlias 'Essai fixe' -ErrorAction SilentlyContinue | ForEach-Object { '{0}/{1} {2}' -f $_.IPAddress, $_.PrefixLength, $_.AddressState } }
        LiaisonIPv6 = { (Get-NetAdapterBinding -Name 'Essai fixe' -ComponentID ms_tcpip6).Enabled }
        NetBios = { Get-Value "HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_$(& $guid 'Essai')" 'NetbiosOptions' }
        TypeReseau = { (Get-NetConnectionProfile -InterfaceAlias Essai -ErrorAction SilentlyContinue).NetworkCategory | ForEach-Object { "$_" } }
        ProxyServices = { Get-Output { netsh.exe winhttp show proxy } }
        ProxyComptes = { '{0}|{1}' -f (Get-Value 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Internet Settings' 'ProxyServer'), (Get-Value 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\Internet Settings' 'ProxySettingsPerUser') }
        Adresses = { Get-NetIPAddress -AddressFamily IPv4 | ForEach-Object IPAddress }
        ToutesTaches = { Get-ScheduledTask | ForEach-Object { '{0}{1}|{2}' -f $_.TaskPath, $_.TaskName, $_.State } }
        TousServices = { Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Services' | ForEach-Object PSChildName }
        ApplicationsSysteme = { Get-ChildItem 'C:\Windows\SystemApps' -Directory -Force | ForEach-Object Name }
        PilotesOrigine = { Get-ChildItem 'C:\Windows\INF' -Filter *.inf -File -Force | ForEach-Object Name }
        WebView2 = { Test-Path 'C:\Program Files (x86)\Microsoft\EdgeWebView\Application' }
        Restes = { $Paths | Where-Object { $_ } | ForEach-Object { Get-Item -Path (Join-Path 'C:\' $_) -Force -ErrorAction SilentlyContinue } | ForEach-Object FullName }
        ErreursServices = { Get-Events @{ LogName = 'System'; ProviderName = 'Service Control Manager'; Level = 1, 2 } | ForEach-Object Message | Sort-Object -Unique }
        ErreursTaches = { Get-Events @{ LogName = 'Microsoft-Windows-TaskScheduler/Operational'; Level = 1, 2 } | ForEach-Object Message | Sort-Object -Unique }
        # 1074 : redémarrage demandé ; 12 : démarrage ; 41 et 6008 : arrêt sans prévenir. Dans l'ordre du journal : l'heure peut reculer.
        Redemarrages = {
            @(Get-Events @{ LogName = 'System'; Id = 1074, 6008, 41 }) + @(Get-Events @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-General'; Id = 12 }) | Sort-Object RecordId | ForEach-Object {
                '{0:HH:mm:ss} {1} {2}, n° {3} : {4}' -f $_.TimeCreated, $_.Id, $_.ProviderName, $_.RecordId, (($_.Properties | Select-Object -First 7 | ForEach-Object Value) -join ' ; ')
            }
        }
        # Horloge changée de plus d'une minute : Hyper-V donne l'heure de son fuseau à la machine, qui la corrige après son démarrage.
        Horloge = {
            Get-Events @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-General'; Id = 1 } 500 | Sort-Object RecordId | ForEach-Object {
                $times = @($_.Properties | ForEach-Object Value | Where-Object { $_ -is [datetime] })
                if ($times.Count -ge 2 -and [Math]::Abs(($times[0] - $times[1]).TotalMinutes) -ge 1) { '{0:HH:mm:ss} au lieu de {1:HH:mm:ss}, n° {2}' -f $times[0], $times[1], $_.RecordId }
            }
        }
        DeroulementWindows = { Select-String -LiteralPath 'C:\Windows\Panther\UnattendGC\setupact.log' -Pattern 'FirstBoot', 'PreOobe', 'PostOobe', 'SetupComplete', 'FirstLogon', 'SynchronousCommand', 'RunOnce', 'AutoLogon', 'reboot' -ErrorAction SilentlyContinue | Select-Object -Last 80 | ForEach-Object Line }
        # Commandes des clés Run et RunOnce, lues et lancées à chaque ouverture de session.
        CommandesExplorateur = { Get-WinEvent -FilterHashtable @{ LogName = 'Microsoft-Windows-Shell-Core/Operational'; Id = 9705, 9706, 9707, 9708 } -MaxEvents 80 -ErrorAction SilentlyContinue | Sort-Object TimeCreated | ForEach-Object { '{0:HH:mm:ss} {1} {2}' -f $_.TimeCreated, $_.Id, ("$($_.Message)" -split "`n")[0].Trim() } }
        ErreursInstallation = { foreach ($file in 'C:\Windows\Panther\setuperr.log', 'C:\Windows\Panther\UnattendGC\setuperr.log') { Get-Content -LiteralPath $file -Tail 25 -ErrorAction SilentlyContinue | Where-Object { $_ } } }
        Journaux = {
            Get-ChildItem -Path 'C:\Windows\Logs\NTLike\*', 'C:\Windows\debug\netsetup.log', "$profileFolder\AppData\Local\NTLike\*", "$profileFolder\AppData\Local\Temp\NTLike\*" -File -ErrorAction SilentlyContinue | Where-Object Name -notlike '*transcript*' | ForEach-Object {
                $lines = @{}
                # Le détail d'une installation MSI n'est utile qu'à sa fin.
                if ($_.Name -like 'msi-*') { $lines.Tail = 40 }
                [ordered]@{ Nom = $_.Name; Texte = (Get-Content -LiteralPath $_.FullName -Encoding UTF8 -ErrorAction SilentlyContinue @lines | ForEach-Object { "$_" }) -join "`n" }
            }
        }
    }
    $result = [ordered]@{}
    $unreadable = @()
    foreach ($fact in @($facts.Keys)) {
        $values = @()
        # Un texte lu dans un fichier porte des propriétés que ConvertTo-Json écrirait : seul le texte est gardé.
        try { $values = @(& $facts[$fact] | ForEach-Object { if ($_ -is [string]) { "$_" } else { $_ } }) }
        catch { $unreadable += "$fact : $($_.Exception.Message)" }
        $result[$fact] = if ($values.Count -gt 1) { $values } elseif ($values.Count) { $values[0] } else { $null }
    }
    $result['Illisibles'] = $unreadable
    $result | ConvertTo-Json -Depth 6
}

# Adresses demandées par WinHTTP, comme le font les services : 0x80072EE7 si la demande est partie vers le proxy, dont le nom n'existe pas.
$readProxy = {
    param([string[]] $Urls)
    foreach ($url in $Urls) {
        $answer = try {
            $request = New-Object -ComObject WinHttp.WinHttpRequest.5.1
            $request.SetTimeouts(5000, 5000, 5000, 5000)
            $request.Open('GET', $url, $false)
            $request.Send()
            "$($request.Status)"
        }
        catch { '0x{0:X8}' -f $_.Exception.GetBaseException().HResult }
        "$url|$answer"
    }
}

# Lecteurs réseau de la session ouverte : leur journal, et ce que le serveur de fichiers de Windows en dit.
$readDrives = {
    param([string] $Account)
    $sid = (Get-LocalUser -Name $Account).SID.Value
    $folder = (Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
    foreach ($line in Get-Content -LiteralPath (Join-Path $folder 'AppData\Local\NTLike\NetworkDrives.log') -Encoding UTF8 -ErrorAction SilentlyContinue) { "$line" }
    foreach ($session in Get-SmbSession -ErrorAction SilentlyContinue) { 'session de partage : {0}' -f $session.ClientUserName }
}

# Journal du script de chaque utilisateur, dans le profil du compte.
$readUserLog = {
    param([string] $Account)
    $sid = (Get-LocalUser -Name $Account).SID.Value
    $folder = (Get-ItemProperty -LiteralPath "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid").ProfileImagePath
    foreach ($line in Get-Content -LiteralPath (Join-Path $folder 'AppData\Local\NTLike\UserFirstLogon.log') -Encoding UTF8 -ErrorAction SilentlyContinue) { "$line" }
}

# Fenêtres visibles de la session, et processus du script des lecteurs réseau. Lancé par une tâche, qui ouvre une console : il se relance
# sans fenêtre, puis attend que celle-ci soit fermée.
$listWindows = {
    param([switch] $Relance)
    if (-not $Relance) {
        $start = New-Object System.Diagnostics.ProcessStartInfo -ArgumentList @((Get-Process -Id $PID).Path, ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Relance' -f $PSCommandPath))
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $null = [System.Diagnostics.Process]::Start($start)
        exit 0
    }
    Start-Sleep -Seconds 15
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class FenetresVisibles {
    delegate bool Suite(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Suite next, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    public static List<string> Lire() {
        var lines = new List<string>();
        EnumWindows(delegate(IntPtr window, IntPtr data) {
            if (!IsWindowVisible(window)) return true;
            var title = new StringBuilder(256);
            var name = new StringBuilder(256);
            GetWindowText(window, title, 256);
            GetClassName(window, name, 256);
            uint id;
            GetWindowThreadProcessId(window, out id);
            string process;
            try { process = System.Diagnostics.Process.GetProcessById((int)id).ProcessName; } catch (Exception) { process = "?"; }
            lines.Add("fenêtre|" + name + "|" + process + "|" + title);
            return true;
        }, IntPtr.Zero);
        return lines;
    }
}
'@
    $lines = @([FenetresVisibles]::Lire()) + @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -like '*Network\Drives.ps1*' } | ForEach-Object { "lecteurs|$($_.ProcessId)" })
    Set-Content -LiteralPath "$PSScriptRoot\fenetres.tmp" -Value $lines -Encoding UTF8
    Move-Item -LiteralPath "$PSScriptRoot\fenetres.tmp" -Destination "$PSScriptRoot\fenetres.txt"
}

# Exécute $listWindows dans la session ouverte du compte ; une minute et demie au plus.
$readWindows = {
    param([string] $Account, [string] $Text)
    $folder = 'C:\ProgramData\NTLikeEssai'
    $file = Join-Path $folder 'fenetres.txt'
    $null = New-Item -ItemType Directory -Force -Path $folder
    Set-Content -LiteralPath (Join-Path $folder 'fenetres.ps1') -Value $Text -Encoding UTF8
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$folder\fenetres.ps1`""
    $principal = New-ScheduledTaskPrincipal -UserId "$env:COMPUTERNAME\$Account" -LogonType Interactive -RunLevel Highest
    $null = Register-ScheduledTask -TaskName NTLikeEssaiFenetres -Action $action -Principal $principal -Force
    try {
        Start-ScheduledTask -TaskName NTLikeEssaiFenetres
        for ($turn = 0; $turn -lt 90 -and -not (Test-Path -LiteralPath $file); $turn++) { Start-Sleep -Seconds 1 }
        foreach ($line in Get-Content -LiteralPath $file -Encoding UTF8 -ErrorAction SilentlyContinue) { "$line" }
    }
    finally {
        Unregister-ScheduledTask -TaskName NTLikeEssaiFenetres -Confirm:$false -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Carte à adresse fixe une fois raccordée, et première carte.
$readCards = {
    $card = Get-NetAdapter -Name 'Essai fixe'
    $values = Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($card.InterfaceGuid)"
    $read = { param([string] $Name) "$((Get-NetAdapter -Name $Name).Status)"; Get-NetIPAddress -InterfaceAlias $Name -AddressFamily IPv4 -ErrorAction SilentlyContinue | ForEach-Object { '{0} {1}' -f $_.IPAddress, $_.AddressState } }
    [pscustomobject]@{ Dhcp = "$($values.EnableDHCP)"; Fixe = @(& $read 'Essai fixe'); Premiere = @(& $read 'Essai') }
}

# Rapport du poste, refait à la demande, avec ce qui permet de le juger : journaux des phases et périphériques en erreur d'après Windows.
$readReport = {
    $ProgressPreference = 'SilentlyContinue'
    $logs = 'C:\Windows\Logs\NTLike'
    $read = { param([string] $Path) if (Test-Path -LiteralPath $Path) { "$(Get-Content -LiteralPath $Path -Raw -Encoding UTF8)" } }
    # Un texte vide, et non rien : une valeur absente reviendrait de la machine sous la forme d'un objet.
    $before = "$(& $read "$logs\Report.json")"
    $line = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File 'C:\Windows\Setup\NTLike\Report\Report.ps1' 2>&1 | Out-String
    [pscustomobject]@{
        Before = $before
        Line = $line.Trim()
        Code = $LASTEXITCODE
        Text = "$(& $read "$logs\Report.json")"
        Results = @(Get-ChildItem -Path "$logs\*.result.json" -File | ForEach-Object { & $read $_.FullName })
        Devices = @(Get-CimInstance Win32_PnPEntity | Where-Object { $_.ConfigManagerErrorCode -notin 0, 22, 45 } | ForEach-Object { '{0} (code {1})' -f $_.Name, $_.ConfigManagerErrorCode })
        Computer = $env:COMPUTERNAME
        Image = "$((Get-ItemProperty 'HKLM:\SOFTWARE\NTLike\Build' -ErrorAction SilentlyContinue).Id)"
    }
}

# --- Contrôles ---

# Étapes d'une phase, lues dans son fichier de résultat.
function Get-Steps([string[]] $Texts) { foreach ($text in $Texts) { if ($text) { ($text | ConvertFrom-Json).steps } } }

function Join-Failures([object[]] $Steps) { ($Steps | ForEach-Object { "$($_.name) : $($_.message)" }) -join ' ; ' }

# Couleur d'un point, à la compression JPEG près.
function Test-Color([string] $Seen, [int[]] $Wanted) {
    $values = $Seen -split ','
    $values.Count -eq 3 -and -not @(0..2 | Where-Object { [Math]::Abs([int]$values[$_] - $Wanted[$_]) -gt 12 }).Count
}

# L'adresse fixe est posée, et DHCP retiré ou à retirer au raccordement.
function Test-FixedCard([string] $Card, [string] $Dhcp, [string] $Address) { $Card -like "DHCP ? | $Address | *" -and ($Card -like 'DHCP 0 |*' -or $Dhcp -like 'DHCP retiré au raccordement 1 |*') }

# La carte raccordée n'a que son adresse fixe, active, et n'en demande pas d'autre.
function Test-PluggedCard($Cards, [string] $Address) { $Cards.Dhcp -eq '0' -and (@($Cards.Fixe) -join ' ; ') -eq "Up ; $Address Preferred" }

# Fenêtres de console parmi celles que $listWindows a vues : celle de Windows, et celle du Terminal.
function Find-ConsoleWindow([string[]] $Lines) { $Lines | Where-Object { $_ -match '^fenêtre\|((ConsoleWindowClass|CASCADIA_HOSTING_WINDOW_CLASS)\||[^|]*\|WindowsTerminal\|)' } }

# Valeurs de HKCU\Software\Classes que les réglages du preset donnent à chaque utilisateur : « clé|nom|donnée ».
function Get-UserClasses([string[]] $Tweaks, [int] $Build) {
    $catalog = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\src\Ntlike.Core\Catalog\Data\tweaks.json'), $script:Utf8) | ConvertFrom-Json
    foreach ($tweak in $catalog.tweaks | Where-Object { $_.id -in $Tweaks }) {
        if (($tweak.minBuild -and $Build -lt $tweak.minBuild) -or ($tweak.maxBuild -and $Build -gt $tweak.maxBuild)) { continue }
        foreach ($operation in $tweak.operations | Where-Object { $_.key -like 'HKCU\Software\Classes\*' -and (-not $_.kind -or $_.kind -eq 'setValue') }) {
            '{0}|{1}|{2}' -f ($operation.key -replace '^HKCU\\Software\\Classes\\', ''), $operation.name, $operation.data
        }
    }
}

# L'image choisie dans le preset est celle du poste, à l'octet près.
function Confirm-Picture([string] $Name, [string] $Chosen, [string] $Seen) {
    Confirm-That $Name {
        Add-Type -AssemblyName System.Drawing
        $path = $Chosen.Replace('{preset}', $inputs)
        $picture = New-Object System.Drawing.Bitmap $path
        try { $wanted = '{0}x{1}|{2}' -f $picture.Width, $picture.Height, (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash } finally { $picture.Dispose() }
        if ($Seen -eq $wanted) { $true } else { "$Seen au lieu de $wanted" }
    } $Seen
}

# Le rapport que NTLike laisse sur le poste, comparé avec les journaux des phases et avec Windows.
function Confirm-Report {
    $answer = Invoke-Guest $readReport -Tries 3
    Write-Host $answer.Line
    Confirm-That 'Rapport du poste : écrit sans être demandé' { if ($answer.Before) { $true } else { 'Report.json absent' } }
    if (-not $answer.Text) { Add-Check 'Rapport du poste : refait à la demande' 'ECHEC' "code $($answer.Code), Report.json absent"; return }
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "rapport-$kind.json"), "$($answer.Text)", $script:Utf8)
    Confirm-Equal 'Rapport du poste : refait à la demande' 0 $answer.Code
    $report = "$($answer.Text)" | ConvertFrom-Json
    Write-Host ('Verdict : {0} ; raisons : {1} ; en attente : {2}' -f $report.verdict, ($report.reasons -join ' ; '), ($report.waiting -join ' ; '))
    # Le rapport dit une fois, avec son dernier état, un logiciel que les phases ont pu reprendre.
    $steps = @(Get-Steps $answer.Results)
    $failed = @($steps | Where-Object { $_.status -eq 'Failed' -and $_.name -notmatch '^Logiciel' })
    $absent = @($report.software | Where-Object state -in 'Failed', 'Missing')
    $expected = if ($failed.Count -or $absent.Count) { 'failed' } elseif ($answer.Devices -or $report.waiting) { 'review' } else { 'right' }
    Confirm-That 'Rapport du poste : verdict' {
        if ($report.verdict -eq $expected) { $true } else { "« $($report.verdict) » au lieu de « $expected » ; étapes en échec : $(Join-Failures $failed) ; périphériques : $($answer.Devices -join ', ') ; raisons données : $($report.reasons -join ' ; ')" }
    } $report.verdict
    Confirm-That 'Rapport du poste : périphériques en erreur' {
        $seen = @($report.devices | ForEach-Object name)
        if ($seen.Count -eq @($answer.Devices).Count) { $true } else { "rapport : $($seen -join ', ') ; Windows : $($answer.Devices -join ', ')" }
    } "$(@($answer.Devices).Count)"
    Confirm-Equal 'Rapport du poste : nom' $answer.Computer $report.name.current
    if ($AskedName) { Confirm-Equal 'Rapport du poste : nom attendu, celui qui a été saisi' $AskedName $report.name.expected }
    Confirm-That 'Rapport du poste : image' { if ($answer.Image -and $report.image.id -eq $answer.Image) { $true } else { "« $($report.image.id) » au lieu de « $($answer.Image) »" } }
    foreach ($phase in 'PostSetup', 'FirstLogon') { Confirm-That "Rapport du poste : phase $phase" { $phase -in @($report.phases | ForEach-Object name) } }
    Confirm-That 'Rapport du poste : logiciels' {
        $wrong = foreach ($software in $options.postSetup.software | Where-Object { -not $_.PSObject.Properties['enabled'] -or $_.enabled }) {
            $said = @($report.software | Where-Object name -eq $software.name | ForEach-Object state)
            $logged = @($steps | Where-Object { "$($_.name)".EndsWith(" : $($software.name)") } | ForEach-Object status)
            if (-not $said) { "$($software.name) absent" } elseif ($logged -and $said[0] -notin $logged) { "$($software.name) : $said au lieu de $($logged -join ', ')" }
        }
        if ($wrong) { $wrong -join ' ; ' } else { $true }
    }
    Confirm-That 'Rapport du poste : aucun mot de passe' {
        if ($env:NTLIKE_ESSAI_MOTDEPASSE, $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE | Where-Object { $_ -and "$($answer.Text)".Contains($_) }) { 'mot de passe trouvé' } else { $true }
    }
}

try {
    Invoke-Part 'Réseau de la machine virtuelle' {
        if ($WithoutNetwork) { Write-Host 'Aucun : la machine est installée sans réseau.'; return }
        if ($joins) {
            Initialize-TestNetwork -DnsServer $script:DomainControllerAddress
            Confirm-That "Contrôleur de domaine d'essai prêt" { Wait-DomainController }
        }
        else { Initialize-TestNetwork }
    }

    Invoke-Part 'Création de la machine virtuelle' {
        Remove-TestMachine
        if ($VirtualDisk) { New-VHD -Path $disk -ParentPath $VirtualDisk -Differencing | Out-Null } else { New-VHD -Path $disk -SizeBytes 100GB -Dynamic | Out-Null }
        $script:Memory = Get-VmMemory $MemoryMegabytes
        $network = if ($WithoutNetwork -or $LateNetwork) { @{} } else { @{ SwitchName = $script:NetworkName } }
        New-VM -Name $vmName -Generation 2 -MemoryStartupBytes ($script:Memory * 1MB) -VHDPath $disk -Path $WorkDirectory @network | Out-Null
        # Seconde carte, que le preset désigne par son adresse MAC ; débranchée, elle garde son adresse fixe.
        if (-not $WithoutNetwork) { Add-VMNetworkAdapter -VMName $vmName -Name 'Fixe' -StaticMacAddress '00155D00FE01' }
        Set-VM -Name $vmName -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
        if (-not $VirtualDisk) { Add-VMDvdDrive -VMName $vmName -Path $Iso }
        Set-VMFirmware -VMName $vmName -FirstBootDevice $(if ($VirtualDisk) { Get-VMHardDiskDrive -VMName $vmName } else { Get-VMDvdDrive -VMName $vmName }) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
        Start-TestMachine $vmName $script:Memory
        $script:Begun = Get-Date
        $script:Running = $true
    }

    Invoke-Part 'Installation sans intervention' {
        $answered = $false                                   # Windows a déjà répondu à Hyper-V
        $opened = $null                                      # minute de la première session PowerShell
        $heard = $moved = $picture = 0.0                     # minutes de la dernière session, du dernier changement, de la dernière image
        $lastState = $lastLogon = $lastRefusal = $activity = ''
        $refusals = 0                                        # refus de Hyper-V de suite
        $unplugged = [bool]$LateNetwork -and -not $WithoutNetwork
        $asked = $typed = $null                              # question du nom : minute du premier essai (négative tant que Windows n'a pas répondu à Hyper-V, le délai repart ensuite), et du dernier
        $tries = 0
        $closed = New-Object System.Collections.Generic.List[string]
        while ($script:Minutes -lt $TimeoutMinutes) {
            Start-Sleep -Seconds 15
            $script:Minutes = ((Get-Date) - $script:Begun).TotalMinutes
            # Un refus passager de Hyper-V ne fait pas perdre l'essai : le tour suivant recommence.
            try {
                $vm = Get-VM -Name $vmName
                $state = '{0}, {1}' -f $vm.State, $vm.Heartbeat
                if ($state -ne $lastState) { Write-Step $state; $lastState = $state }
                if ("$($vm.State)" -eq 'Off') { Start-TestMachine $vmName $script:Memory; continue }
                $refusals = 0
            }
            catch {
                Write-Step "refus de Hyper-V ($($_.Exception.Message))"
                if (++$refusals -ge 8) { throw }
                continue
            }
            if ($script:Minutes - $picture -ge 2.5) { Show-Screen ('{0:000}-min' -f [int]$script:Minutes); $picture = $script:Minutes }
            $guest = $null
            if ("$($vm.Heartbeat)" -like 'Ok*') {
                $answered = $true
                try { $guest = Invoke-Guest $readState }
                catch { if ($_.Exception.Message -ne $lastRefusal) { $lastRefusal = $_.Exception.Message; Write-Step "pas de session ($lastRefusal)" } }
            }
            if (-not $script:Named) {
                # Une session n'est possible qu'une fois les comptes créés, bien après la question.
                if ($guest -or ($answered -and (Get-GuestValue 'NTLikeNom'))) { $script:Named = $true; Write-Step "question du nom finie, après $tries réponses" }
                # La fenêtre ne se voit pas d'ici : la réponse est retapée chaque minute dès que Windows a démarré, ou aurait dû le faire.
                elseif ($answered -or $script:Minutes -ge $(if ($VirtualDisk) { 3 } else { 9 })) {
                    if ($null -eq $asked -or ($answered -and $asked -lt 0)) { $asked = if ($answered) { $script:Minutes } else { -$script:Minutes } }
                    if ($script:Minutes - [Math]::Abs($asked) -ge 10) { Write-Step "question du nom toujours sans réponse après 10 minutes et $tries essais : arrêt"; Show-Screen 'question-absente' -Always; break }
                    if ($null -eq $typed -or $script:Minutes - $typed -ge 1) {
                        $typed = $script:Minutes
                        $tries++
                        Show-Screen "question-$tries" -Always
                        try { Send-Name 'B' "question-$tries-refus"; Send-Name $AskedName "question-$tries-nom" }
                        catch { Write-Step "clavier de la machine refusé ($($_.Exception.Message))" }
                    }
                }
            }
            if (-not $guest) {
                if (-not $answered) {
                    # Windows répond vers la septième minute. Un disque encore vide : son programme d'installation attend quelqu'un, l'écran dit pourquoi.
                    $written = (Get-Item -LiteralPath $disk).Length / 1GB
                    if ($script:Minutes -ge $(if ($written -lt 1) { 12 } else { 30 })) { Write-Step ('aucune réponse de Windows, {0:N1} Go sur le disque : arrêt' -f $written); break }
                }
                elseif ($null -eq $opened) { if ($script:Minutes -ge 35) { Write-Step 'aucune session depuis le démarrage : arrêt'; break } }
                elseif ($script:Minutes - $heard -ge 12) { Write-Step 'plus aucune session depuis 12 minutes : arrêt'; break }
                continue
            }
            $heard = $script:Minutes
            $lastRefusal = ''
            $logon = "utilisateur « $($guest.User) », ouverture automatique : $($guest.AutoLogon)"
            if ($logon -ne $lastLogon) { Write-Step $logon; $lastLogon = $logon }
            if ($null -eq $opened) {
                $opened = $script:Minutes
                Write-Step "première session PowerShell, avec le compte $account"
                Show-Screen 'session' -Always
                Remove-Media
            }
            if ($guest.Done) { Write-Step 'première ouverture de session terminée'; $script:Finished = $true; break }

            if ($PowerCut -and -not $script:Cut) {
                # La seconde fois, l'étape finit aussitôt : elle n'est presque jamais vue en cours.
                if ($guest.Starts -gt 1) { $script:Cut = 'Windows'; Write-Step 'étape déjà interrompue par Windows : le courant reste' }
                elseif ($guest.Starts -and -not $guest.Ends -and $guest.StepAge -ge 10) {
                    # Le tour suivant remet le courant.
                    try { Stop-VM -Name $vmName -TurnOff -Force }
                    catch { Write-Step "coupure refusée ($($_.Exception.Message))"; continue }
                    $script:Cut = 'essai'
                    Write-Step ("courant coupé {0:N0} s après le début de l'étape" -f $guest.StepAge)
                    Remove-Media
                    continue
                }
            }

            if ($unplugged) {
                # La phase système attend le réseau trois minutes au plus.
                $entered = $guest.User -like "*\$account"
                if ($entered -or $guest.Waiting -ge 90 -or $script:Minutes - $opened -ge 10) {
                    Show-Screen 'raccordement' -Always
                    $unplugged = $false
                    try { Get-VMNetworkAdapter -VMName $vmName | Where-Object Name -ne 'Fixe' | Connect-VMNetworkAdapter -SwitchName $script:NetworkName }
                    catch { Add-Check 'Carte réseau raccordée' 'ECHEC' $_.Exception.Message }
                    $script:Awaited = $guest.Waiting -gt 0
                    Write-Step ('carte réseau raccordée, attendue par la phase système depuis {0:N0} s' -f $guest.Waiting)
                    if ($entered -or -not $guest.Configuring) { Add-Check 'Configuration de Windows terminée sans réseau' 'OK' }
                    elseif ($guest.Waiting) { Add-Check 'Configuration de Windows terminée sans réseau' 'IGNORE' 'la phase système attendait le réseau avant la fin' }
                    else {
                        Add-Check 'Configuration de Windows terminée sans réseau' 'ECHEC' 'encore en cours après 10 minutes'
                        # Une page attend sans doute quelqu'un. Au démarrage suivant, le réseau est là : la suite peut être contrôlée.
                        if (-not $guest.Setup) { try { Invoke-Guest { Restart-Computer -Force } } catch { Write-Step "session interrompue ($($_.Exception.Message))" } }
                    }
                }
            }

            if (-not ($guest.User -or $guest.Configuring -or $guest.Setup) -and $guest.Uptime -ge 5) {
                # Un poste sans personne resterait là : l'échec est noté, puis l'essai fait ouvrir la session pour contrôler la suite.
                Write-Step 'aucune session ouverte 5 minutes après le démarrage'
                Show-Screen 'session-fermee' -Always
                $closed.Add(('{0:N1} min ({1})' -f $script:Minutes, $guest.AutoLogon))
                if ($closed.Count -gt 3) { break }
                try { Invoke-Guest $openSession @($account, $env:NTLIKE_ESSAI_MOTDEPASSE) } catch { Write-Step "session interrompue ($($_.Exception.Message))" }
            }

            $now = "$($guest.Boot)|$logon|$($guest.Size)"
            if ($now -ne $activity) { $activity = $now; $moved = $script:Minutes }
            elseif ($script:Minutes - $moved -ge 15) { Write-Step 'plus rien ne change depuis 15 minutes : arrêt'; break }
        }
        Show-Screen 'fin' -Always
        if ($AskedName) { Confirm-That "Nom demandé pendant l'installation" { if ($script:Named) { $true } else { "aucune réponse prise en $tries essais ; état de la machine : $lastState" } } "$tries essais" }
        Confirm-That 'Windows est installé et la première session est terminée' { $script:Finished } ('en {0:N0} min' -f $script:Minutes)
        Confirm-That 'Session ouverte sans personne après chaque redémarrage' { if ($closed.Count) { $closed -join ' ; ' } elseif ($null -eq $opened) { 'aucune session' } else { $true } }
        if ($PowerCut) {
            if ($script:Cut -eq 'Windows') { Add-Check "Courant coupé pendant l'étape" 'IGNORE' "Windows a lui-même redémarré pendant l'étape" }
            else { Confirm-That "Courant coupé pendant l'étape" { if ($script:Cut) { $true } else { "l'étape n'a pas été vue en cours" } } }
        }
        try {
            $script:Build = [int](Invoke-Guest { (Get-CimInstance Win32_OperatingSystem).BuildNumber } -Tries 6)
            $script:Reachable = $true
        }
        catch {
            Add-Check 'Poste accessible' 'ECHEC' $_.Exception.Message
            Show-GuestIdentity
            Show-DiskLogs
        }
    } $script:Running

    if ($WithoutNetwork) {
        Invoke-Part 'Fin sans réseau' {
            # Attendus sans réseau : la jonction au domaine attend, les logiciels d'Internet sont reportés.
            $steps = @(Get-Steps (Invoke-Guest { Get-ChildItem -Path 'C:\Windows\Logs\NTLike\*.result.json' -File | ForEach-Object { "$(Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8)" } } -Tries 3))
            foreach ($step in $steps) { Write-Host ('  {0,-9} {1,5} s  {2} {3}' -f $step.status, $step.seconds, $step.name, $step.message) }
            Confirm-None 'Étapes sans réseau : aucun autre échec' @($steps | Where-Object { $_.status -eq 'Failed' -and "$($_.name) $($_.message)" -notmatch 'domaine|réseau|Internet' } | ForEach-Object { "$($_.name) : $($_.message)" }) $steps.Count 'étapes'
            Confirm-Report
        } $script:Reachable
    }
    else {
        Invoke-Part 'Redémarrage' {
            Confirm-That 'Fichiers de réponses supprimés à la fin de la première session' {
                $limit = (Get-Date).AddMinutes(4)
                do {
                    $left = @(Invoke-Guest { @('C:\Windows\Panther\unattend.xml', 'C:\Windows\Panther\unattend-original.xml', 'C:\Windows\Panther\Unattend\unattend.xml', 'C:\Windows\System32\Sysprep\unattend.xml', 'C:\unattend.xml', 'C:\autounattend.xml') | Where-Object { Test-Path -LiteralPath $_ } } -Tries 3)
                    if (-not $left) { return $true }
                    Start-Sleep -Seconds 20
                } while ((Get-Date) -lt $limit)
                $left -join ', '
            }
            $guest = Invoke-Guest $readState -Tries 3
            Write-Host "Ouverture automatique : $($guest.AutoLogon)"
            Confirm-Equal 'Ouvertures automatiques restantes' "$($options.unattend.autoLogon.logonCount - 1)|" "$($guest.Count)|$($guest.Kept)"
            # Partage que le lecteur réseau T: attend à l'ouverture de session suivante.
            try {
                Invoke-Guest { $null = New-SmbShare -Name Essai -Path 'C:\Essai' -ReadAccess ([Security.Principal.SecurityIdentifier] 'S-1-1-0').Translate([Security.Principal.NTAccount]).Value }
                $script:Shared = $true
            }
            catch { Write-Host "Partage non créé : $($_.Exception.Message)" }
            Invoke-Guest { & shutdown.exe /r /t 5 | Out-Null }
            Confirm-That 'Le poste redémarre' {
                $limit = (Get-Date).AddMinutes(10)
                while ((Get-Date) -lt $limit) {
                    Start-Sleep -Seconds 10
                    # L'heure du démarrage suit les corrections de l'horloge : une seconde de plus n'est pas un redémarrage.
                    try { if ([datetime](Invoke-Guest $readState).Boot -gt ([datetime]$guest.Boot).AddSeconds(20)) { $script:Restarted = $true; return $true } } catch { }
                }
                'aucune session en 10 minutes'
            }
            if (-not $script:Restarted) { return }
            Confirm-That 'Session ouverte par la dernière ouverture automatique' {
                $limit = (Get-Date).AddMinutes(4)
                $seen = $guest
                do {
                    Start-Sleep -Seconds 10
                    try { $seen = Invoke-Guest $readState } catch { continue }
                    if ($seen.User -like "*\$account") { Write-Host "Ouverture automatique : $($seen.AutoLogon)"; $script:LastLogon = $true; return $true }
                } while ((Get-Date) -lt $limit)
                "utilisateur « $($seen.User) », $($seen.AutoLogon)"
            }
            if ($script:LastLogon) {
                Confirm-That 'Script de chaque utilisateur : terminé sans erreur' {
                    $limit = (Get-Date).AddMinutes(2)
                    do {
                        $lines = @(Invoke-Guest $readUserLog @($account) -Tries 3)
                        if (@($lines | Where-Object { $_ -like '*===== NTLike UserFirstLogon : fin (code 0)*' }).Count) { return $true }
                        Start-Sleep -Seconds 10
                    } while ((Get-Date) -lt $limit)
                    if ($lines) { ($lines | Select-Object -Last 3) -join ' ; ' } else { 'aucun journal' }
                }
                # Le script des lecteurs réseau attend cinq minutes le serveur absent du lecteur S: : il travaille encore.
                $windows = @(try { Invoke-Guest $readWindows @($account, $listWindows.ToString()) } catch { Write-Host "Fenêtres illisibles : $($_.Exception.Message)" })
                $windows | ForEach-Object { "  $_" } | Write-Host
                $consoles = @(Find-ConsoleWindow $windows)
                if (-not @($windows | Where-Object { $_ -like 'fenêtre|*' }).Count) { Add-Check 'Aucune fenêtre de console dans la session' 'ECHEC' 'aucune fenêtre lue' }
                elseif ($consoles.Count) { Add-Check 'Aucune fenêtre de console dans la session' 'ECHEC' ($consoles -join ' ; ') }
                elseif (-not @($windows | Where-Object { $_ -like 'lecteurs|*' }).Count) { Add-Check 'Aucune fenêtre de console dans la session' 'IGNORE' 'le script des lecteurs réseau ne travaillait pas' }
                else { Add-Check 'Aucune fenêtre de console dans la session' 'OK' 'le script des lecteurs réseau travaillait' }
            }
            Show-Screen 'redemarrage' -Always
        } $script:Finished

        Invoke-Part 'Relevé du poste' {
            if ($removes) { $script:Removed = @(Get-RemovalBundles $options $script:Build) }
            $paths = @(if ($removes) { Get-RemovalPatterns $options 'removePaths' $script:Build | Where-Object { $_ -notlike '!*' } })
            $script:Classes = @(Get-UserClasses $options.registry.tweaks $script:Build)
            $json = "$(Invoke-Guest $readFacts @($account, $paths, $script:Classes) -Tries 3)"
            [IO.File]::WriteAllText((Join-Path $ReportDirectory "poste-$kind.json"), $json, $script:Utf8)
            $script:Facts = $json | ConvertFrom-Json
            foreach ($property in $script:Facts.PSObject.Properties) {
                if ($property.Name -in 'Journaux', 'ToutesTaches', 'TousServices', 'ApplicationsSysteme', 'PilotesOrigine', 'CertificatsRacine', 'Illisibles') { continue }
                $separator = if ($property.Name -in 'Taches', 'Redemarrages', 'Horloge', 'DeroulementWindows', 'CommandesExplorateur', 'ErreursInstallation') { "`n    " } else { ' | ' }
                Write-Host ('  {0} : {1}' -f $property.Name, ((@($property.Value) | ForEach-Object { "$_".Trim() }) -join $separator))
            }
            foreach ($log in @($script:Facts.Journaux)) { Write-Host ''; Write-Host "--- $($log.Nom)"; Write-Host $log.Texte }
            Confirm-None 'Relevé complet' @($script:Facts.Illisibles) @($script:Facts.PSObject.Properties).Count 'relevés'
        } $script:Reachable
        $known = $null -ne $script:Facts

        Invoke-Part 'Identité' {
            if ($AskedName) {
                Confirm-Equal "Nom de l'ordinateur, celui qui a été saisi" $AskedName $facts.Ordinateur
                $texts = @{}
                foreach ($log in @($facts.Journaux)) { $texts[$log.Nom] = "$($log.Texte)" }
                Confirm-That 'Nom refusé, puis demandé de nouveau' { if ($texts['ComputerName.log'] -match 'Nom refusé : b ') { $true } else { "ComputerName.log : $($texts['ComputerName.log'])" } }
                Confirm-Equal 'Question du nom posée une seule fois' 1 ([regex]::Matches("$($texts['ComputerName.log'])", 'Nom saisi : ').Count)
                Write-Host "MESURE : nom saisi $(if ($texts['PostSetup.log'] -match 'porte le nom saisi') { "pris par Windows pendant l'installation" } else { 'donné au premier démarrage' })"
            }
            else { Confirm-That "Nom de l'ordinateur" { if ($facts.Ordinateur -match '^ESSAI-[A-Z0-9]{5}$') { $true } else { $facts.Ordinateur } } $facts.Ordinateur }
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
                    $who = "$(Invoke-Command -VMName $vmName -Credential $user -ScriptBlock { [Security.Principal.WindowsIdentity]::GetCurrent().Name } -ErrorAction Stop)"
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
                Confirm-That "Compte $($user.name) créé" { if (@($facts.Comptes | Where-Object { $_ -like "$($user.name) (*) actif" }).Count -eq 1) { $true } else { $facts.Comptes -join ' ; ' } }
                $member = @($facts.Administrateurs | Where-Object { $_ -like "*\$($user.name)" }).Count -eq 1
                Confirm-That "Compte $($user.name) $(if ($user.isAdministrator) { 'administrateur' } else { 'standard' })" { if ($member -eq [bool]$user.isAdministrator) { $true } else { $facts.Administrateurs -join ' ; ' } }
            }
            Confirm-Equal 'Administrateur intégré' 'actif' $facts.AdministrateurIntegre
            if (-not @($script:Removed | Where-Object id -eq 'windows-re').Count) { Confirm-That 'Partition de récupération active' { if ($facts.Recuperation -match 'Enabled|Activé') { $true } else { $facts.Recuperation } } }
            Confirm-Equal 'Bureau à distance autorisé' 0 $facts.BureauDistance
        } $known

        if ($removes) {
            Invoke-Part 'Retraits toujours effectifs' {
                $build = $script:Build
                Confirm-Removed 'Applications absentes' $facts.Applications (Get-RemovalPatterns $options 'removeAppx' $build)
                Confirm-Removed 'Applications système absentes' $facts.ApplicationsSysteme (Get-RemovalPatterns $options 'removeSystemApps' $build)
                Confirm-Removed 'Tâches absentes' $facts.ToutesTaches (Get-RemovalPatterns $options 'removeTasks' $build) { ($_ -split '\|')[0] }
                Confirm-Removed 'Services absents' $facts.TousServices (Get-RemovalPatterns $options 'removeServices' $build)
                Confirm-Removed "Pilotes d'origine absents" $facts.PilotesOrigine (Get-RemovalPatterns $options 'removeInboxDrivers' $build)
                foreach ($task in $options.components.disableTasks) { Confirm-That "Tâche désactivée : $task" { $state = $facts.ToutesTaches | Where-Object { ($_ -split '\|')[0] -like $task }; if ("$state" -like '*|Disabled') { $true } else { "$state" } } }
                # Windows recrée les dossiers de données de ProgramData à son démarrage ; WebView2, gardé, recrée EdgeCore à chaque mise à jour.
                $left = @($facts.Restes | Where-Object { $_ -and $_ -notlike 'C:\ProgramData\*' -and -not ($facts.WebView2 -and $_ -eq 'C:\Program Files (x86)\Microsoft\EdgeCore') })
                Confirm-None 'Fichiers et dossiers absents' $left @(Get-RemovalPatterns $options 'removePaths' $build).Count 'motifs'
            } $known
        }

        Invoke-Part 'Ajouts' {
            $root = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 (, [IO.File]::ReadAllBytes((Join-Path $inputs 'Certificats\racine.cer')))
            Confirm-That 'Certificat racine approuvé' { $root.Thumbprint -in $facts.CertificatsRacine }
            Confirm-That 'Certificat du poste avec sa clé' { if ('CN=NTLike Essai Poste True' -in $facts.CertificatsPersonnels) { $true } else { $facts.CertificatsPersonnels -join ' ; ' } }
            Confirm-Equal 'Fichier hosts' $options.additions.hosts[0].address $facts.Hote
            foreach ($rule in $options.additions.firewallRules) { Confirm-That "Règle du pare-feu : $($rule.name)" { if (@($facts.Parefeu | Where-Object { $_ -like "$($rule.name) *" }).Count -eq 1) { $true } else { $facts.Parefeu -join ' ; ' } } }
            Confirm-That 'Variable NTLIKE_ESSAI' { if ("NTLIKE_ESSAI=$($options.additions.environmentVariables[0].value)" -in $facts.Variables) { $true } else { $facts.Variables -join ' ; ' } }
            Confirm-That 'Variable Path complétée' { $path = "$($facts.Variables | Where-Object { $_ -like 'Path=*' })"; if ($path -like '*C:\Windows\system32;*' -and $path.Contains('C:\Essai\outils')) { $true } else { $path } }
            Confirm-That 'Service ajouté' { if ($facts.ServiceAjoute -like "$($options.additions.services[0].displayName)|Manual|NT AUTHORITY\LocalService|*") { $true } else { $facts.ServiceAjoute } }
            foreach ($task in 'Démarrage', 'Importée') { Confirm-That "Tâche ajoutée : $task" { if (@($facts.TachesEssai | Where-Object { $_ -like "$task *" }).Count -eq 1) { $true } else { $facts.TachesEssai -join ' ; ' } } }
            Confirm-That 'Police utilisable' { 'DejaVu Sans Mono' -in $facts.Polices }
            foreach ($printer in $options.additions.printers) { Confirm-That "Imprimante ajoutée : $($printer.name)" { if (@($facts.Imprimantes | Where-Object { $_ -like "$($printer.name) | *" }).Count -eq 1) { $true } else { $facts.Imprimantes -join ' ; ' } } }
            Confirm-Equal "Stratégie de l'ordinateur" 1 $facts.StrategieOrdinateur
            Confirm-Equal "Stratégie de l'utilisateur" 'stratégie é' $facts.StrategieUtilisateur
            Confirm-That "Mode d'alimentation" { if ($facts.Alimentation -match '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c') { $true } else { $facts.Alimentation } }
            Confirm-Equal 'Veille prolongée désactivée' 0 $facts.Hibernation
            # Couleurs de fond de Images\fond.jpg et Images\verrouillage.jpg (New-TestInputs.ps1).
            Confirm-That "Fond d'écran" { if (Test-Color $facts.CouleurFond (22, 101, 52)) { $true } else { "$($facts.CouleurFond) dans $($facts.FondEcran)" } } $facts.FondEcran
            Confirm-That 'Écran de verrouillage' { if (Test-Color $facts.EcranOuverture (127, 29, 29)) { $true } else { "$($facts.EcranOuverture)" } } $facts.EcranOuverture
            Confirm-Picture "Fond d'écran : image choisie, entière" $options.settings.appearance.wallpaper $facts.ImageFond
            Confirm-Picture 'Écran de verrouillage : image choisie, entière' $options.settings.appearance.lockScreen $facts.ImageEcran
            $picture = Join-Path $ReportDirectory 'ecran-verrouillage.txt'
            if (Test-Path -LiteralPath $picture) { Write-Host "MESURE : image de l'écran de verrouillage $(if ([IO.File]::ReadAllText($picture) -eq $facts.EmpreinteEcran) { 'inchangée depuis la construction' } else { 'remplacée depuis la construction' })" }
            Confirm-Equal 'Fragment du fichier de réponses (authentification réseau du Bureau à distance)' 0 $facts.Autorisation
        } $known

        Invoke-Part 'Réseau du poste' {
            Confirm-That 'Carte réseau choisie par son adresse MAC' { if (@($facts.Cartes | Where-Object { $_ -like 'Essai fixe | 00-15-5D-00-FE-01 | *' }).Count -eq 1) { $true } else { $facts.Cartes -join ' ; ' } }
            Confirm-That 'Adresse fixe' { if (Test-FixedCard $facts.CarteFixe $facts.CarteFixeDhcp '192.0.2.50/255.255.255.0') { $true } else { "$($facts.CarteFixe) ; $($facts.CarteFixeDhcp) ; $($facts.AdressesFixes -join ' ; ')" } } "$($facts.CarteFixe) ; $($facts.CarteFixeDhcp)"
            Confirm-That 'Serveur DNS de la carte' { if ($facts.CarteFixe -like '* | DNS 192.0.2.53') { $true } else { $facts.CarteFixe } }
            Confirm-Equal 'IPv6 retiré de la carte' 'False' $facts.LiaisonIPv6
            Confirm-That 'Première carte connectée renommée' { if (@($facts.Cartes | Where-Object { $_ -like 'Essai | *' }).Count -eq 1) { $true } else { $facts.Cartes -join ' ; ' } }
            Confirm-Equal 'NetBIOS désactivé' 2 $facts.NetBios
            if ($facts.TypeReseau -eq 'DomainAuthenticated') { Add-Check 'Type de réseau' 'IGNORE' 'celui du domaine, qui ne se choisit pas' }
            else {
                # NTLike ne le pose que sur une carte connectée : la phase système a pu passer avant qu'elle le soit.
                Confirm-That 'Type de réseau' {
                    $seen = Invoke-Guest {
                        $line = & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File 'C:\Windows\Setup\NTLike\Network\Adapters.ps1' 2>&1 | Out-String
                        "$((Get-NetConnectionProfile -InterfaceAlias Essai -ErrorAction SilentlyContinue).NetworkCategory), code $LASTEXITCODE $line".Trim()
                    }
                    if ($seen -like 'Private, code 0*') { $true } else { $seen }
                } "$($facts.TypeReseau) au relevé"
            }
            Confirm-Equal 'Proxy de tous les comptes' "$($options.additions.proxy.server)|0" $facts.ProxyComptes
            Confirm-That 'Proxy des services' { if ("$($facts.ProxyServices)".Contains($options.additions.proxy.server)) { $true } else { $facts.ProxyServices } }
            $answers = @{}
            foreach ($line in Invoke-Guest $readProxy @(, @('http://192.0.2.77/', 'http://www.msftconnecttest.com/connecttest.txt', 'http://10.0.0.77/'))) { $answers[$line.Split('|')[0]] = $line.Split('|')[1] }
            Write-Host "Réponses de WinHTTP : $(($answers.GetEnumerator() | ForEach-Object { "$($_.Key) $($_.Value)" }) -join ' ; ')"
            switch ($answers['http://192.0.2.77/']) {
                '0x80072EE7' { Add-Check 'Proxy des services : utilisé' 'OK' }
                '0x80072EE2' { Add-Check 'Proxy des services : utilisé' 'IGNORE' 'délai dépassé, sans dire si le proxy a été cherché' }
                default { Add-Check 'Proxy des services : utilisé' 'ECHEC' "réponse $_" }
            }
            Confirm-Equal 'Proxy des services : exception « *.com »' 200 $answers['http://www.msftconnecttest.com/connecttest.txt']
            Write-Host "MESURE : exception « 10.* » $(if ($answers['http://10.0.0.77/'] -eq '0x80072EE7') { 'non suivie' } else { 'suivie' }) par WinHTTP"
            if (-not ($script:Shared -and $script:LastLogon)) { Add-Check 'Lecteur réseau connecté' 'IGNORE' "pas de partage, ou pas de session ouverte depuis"; return }
            Confirm-That 'Lecteur réseau connecté' {
                $limit = (Get-Date).AddMinutes(2)
                do {
                    $lines = @(Invoke-Guest $readDrives @($account) -Tries 3)
                    if (@($lines | Where-Object { $_ -like '*T: connecté à \\localhost\Essai.' }).Count) { return $true }
                    Start-Sleep -Seconds 15
                } while ((Get-Date) -lt $limit)
                $lines -join ' ; '
            }
            $drives = @(Invoke-Guest $readDrives @($account) -Tries 3 | Where-Object { $_ -like 'session de partage : *' })
            $seen = @($drives | Where-Object { $_ -like '*\Visiteur' }).Count
            Add-Check 'Partage ouvert avec le compte du lecteur' $(if ($seen) { 'OK' } else { 'IGNORE' }) $(if ($drives) { $drives -join ' ; ' } else { 'aucune session de partage vue par Windows' })
        } $known

        Invoke-Part 'Carte à adresse fixe raccordée' {
            # Le réseau de l'essai distribue des adresses : la carte ne doit pas en prendre.
            Connect-VMNetworkAdapter -VMName $vmName -Name 'Fixe' -SwitchName $script:NetworkName
            try {
                $limit = (Get-Date).AddSeconds(90)
                do {
                    Start-Sleep -Seconds 5
                    $cards = Invoke-Guest $readCards -Tries 3
                } while (-not (Test-PluggedCard $cards '192.0.2.50') -and (Get-Date) -lt $limit)
                $seen = "DHCP $($cards.Dhcp) | $(@($cards.Fixe) -join ' ; ')"
                Confirm-That 'Adresse fixe, et elle seule, une fois la carte raccordée' { if (Test-PluggedCard $cards '192.0.2.50') { $true } else { $seen } } $seen
                Confirm-That 'Première carte toujours connectée' { @($cards.Premiere)[0] -eq 'Up' -and @($cards.Premiere | Where-Object { $_ -like '192.168.77.* Preferred' }).Count -eq 1 } (@($cards.Premiere) -join ' ; ')
            }
            finally { Disconnect-VMNetworkAdapter -VMName $vmName -Name 'Fixe' }
        } $known

        Invoke-Part 'Personnalisation et post-installation' {
            foreach ($expected in 'TelnetClient=Enabled', 'NetFx3=Enabled', 'WorkFolders-Client=Disabled') { Confirm-That "Fonctionnalité $expected" { if (@($facts.Fonctionnalites | Where-Object { $_ -like "$expected*" }).Count -eq 1) { $true } else { $facts.Fonctionnalites -join ' ; ' } } }
            foreach ($expected in 'SysMain=Disabled', 'RemoteRegistry=Manual') { Confirm-That "Service $expected" { if ($expected -in $facts.Services) { $true } else { $facts.Services -join ' ; ' } } }
            Confirm-Equal 'Extensions de fichiers visibles' 0 $facts.ExtensionsVisibles
            $witness = { param([string] $File) $line = $facts.Essai | Where-Object { $_ -like "*\$File : *" } | Select-Object -First 1; if ($line) { $line.Substring($line.IndexOf(' : ') + 3).Trim() } }
            foreach ($file in 'specialize.txt', 'premiere-session.txt', 'commande.txt', 'systeme.txt', 'session-cmd.txt', 'racine.txt', 'lisez-moi.txt', 'été.txt', 'tache-demarrage.txt', 'tache-importee.txt', 'condition-remplie.txt', 'avant-redemarrage.txt', 'avant-session.txt', 'archive.7z') {
                Confirm-That "Témoin $file" { $null -ne (& $witness $file) }
            }
            Confirm-That 'Condition refusée : rien exécuté' { $null -eq (& $witness 'condition-refusee.txt') }
            Confirm-That 'Script système exécuté par SYSTEM' { $line = "$(& $witness 'systeme.txt')"; if ($line -match 'Syst|SYSTEM') { $true } else { $line } }
            Confirm-Equal 'Script de chaque utilisateur' $account $facts.TemoinUtilisateur
            Confirm-That 'Script de chaque utilisateur : rien à relancer' { $left = @($facts.RunCompte | Where-Object { $_ -like 'NTLike*' }); if ($left.Count) { $left -join ', ' } else { $true } }
            Confirm-None 'Réglages HKCU\Software\Classes du compte' @($script:Classes | Where-Object { $_ -notin @($facts.ClassesCompte) }) $script:Classes.Count 'valeurs' -Optional
            Confirm-Equal 'Argument secret reçu en entier' $env:NTLIKE_ESSAI_MOTDEPASSE.Length (& $witness 'secret.txt')
            Confirm-Equal 'Fichiers .reg importés (64 bits|32 bits)' 'valeur é|32' $facts.RegistreImporte
            foreach ($path in 'C:\Program Files\7-Zip\7z.exe', 'C:\Essai\7-Zip\7z.exe') { Confirm-That "Logiciel installé : $path" { $path -in $facts.SeptZip } }
            foreach ($software in $options.postSetup.software | Where-Object kind -in 'winget', 'chocolatey') {
                $short = ($software.name -split ' \(')[0]
                Confirm-That "Logiciel installé depuis Internet : $($software.name)" { if (@($facts.Logiciels | Where-Object { $_.Contains($short) }).Count) { $true } else { $facts.Logiciels -join ' ; ' } }
            }

            # Ce que NTLike dit de chaque phase, contre ce que Windows et les témoins montrent.
            $results = @{}
            foreach ($log in @($facts.Journaux) | Where-Object Nom -like '*.result.json') { $results[($log.Nom -replace '\.result\.json$', '')] = $log.Texte | ConvertFrom-Json }
            foreach ($journal in @($results.Keys)) {
                $steps = @($results[$journal].steps)
                Confirm-None "Étapes réussies : $journal" @($steps | Where-Object status -eq 'Failed' | ForEach-Object { "$($_.name) : $($_.message)" }) $steps.Count 'étapes'
                Confirm-None "Aucune étape inscrite deux fois : $journal" @($steps | Group-Object name | Where-Object Count -gt 1 | ForEach-Object Name) $steps.Count 'étapes'
            }
            foreach ($journal in 'PostSetup', 'FirstLogon') {
                if ($results[$journal]) { continue }
                Add-Check "Étapes réussies : $journal" 'ECHEC' 'aucun résultat écrit'
                $results[$journal] = [pscustomobject]@{ steps = @(); restarts = 0 }
            }
            Confirm-Equal 'Commande directe exécutée une seule fois' 1 @($facts.CommandeDirecte | Where-Object { $_ }).Count
            $system = $results['PostSetup']
            foreach ($skipped in @{ Nom = 'Condition refusée'; Raison = 'condition non remplie' }, @{ Nom = '7-Zip (déjà présent)'; Raison = 'déjà présent' }) {
                Confirm-That "Ignoré : $($skipped.Nom)" {
                    $step = $system.steps | Where-Object { "$($_.name)".EndsWith(" : $($skipped.Nom)") }
                    if (-not $step) { 'étape absente' } elseif ($step.status -eq 'Skipped' -and $step.message -like "*$($skipped.Raison)*") { $true } else { "$($step.status) : $($step.message)" }
                }
            }
            $log = "$(@($facts.Journaux) | Where-Object Nom -eq 'PostSetup.log' | ForEach-Object Texte)"
            $launch = if ($options.postSetup.PSObject.Properties['launch']) { "$($options.postSetup.launch)" } else { 'automatic' }
            $triggers = @{ automatic = 'SetupComplete', 'PostOobe', 'Startup'; setupComplete = @('SetupComplete'); afterOobe = 'PostOobe', 'Startup'; beforeOobe = 'Specialize', 'PreOobe', 'Startup'; firstLogon = @('Startup') }[$launch]
            $used = @([regex]::Matches($log, 'Déclencheur : (\w+)\.') | ForEach-Object { $_.Groups[1].Value })
            Confirm-That "Phase système lancée une seule fois ($launch)" { if ($used.Count -eq 1 -and $used[0] -in $triggers) { $true } else { "déclencheurs : $($used -join ', ')" } } "$used"
            Confirm-That 'Déclencheurs retirés' { if ($facts.Declencheurs) { $facts.Declencheurs -join ', ' } else { $true } }
            if ($script:Awaited) {
                Confirm-That 'Phase système : réseau attendu, puis trouvé' {
                    $first = [regex]::Match($log, '<<< Attente du réseau : (\w+) \((\d+) s\)')
                    if ($log -match 'Réseau indisponible après') { "abandonné : $($Matches[0])" }
                    elseif ($first.Groups[1].Value -eq 'réussie' -and [int]$first.Groups[2].Value -gt 0) { $true }
                    else { "première attente : $($first.Value)" }
                }
            }
            $starts = @(1..3 | ForEach-Object { & $witness "demarrage-$_.txt" })
            Confirm-That 'Redémarrages au milieu des logiciels' { if ($starts.Count -eq 3 -and $starts[0] -lt $starts[1] -and $starts[1] -lt $starts[2]) { $true } else { $starts -join ', ' } } ($starts -join ', ')
            Confirm-That 'Interruptions de la phase système (2 au moins)' { if ($system.restarts -ge 2) { $true } else { "$($system.restarts)" } } $system.restarts
            Confirm-That 'Redémarrages de la première session (1 au moins)' { if ($results['FirstLogon'].restarts -ge 1) { $true } else { "$($results['FirstLogon'].restarts)" } } $results['FirstLogon'].restarts
            if ($script:Cut) {
                $lines = @($facts.EtapeCoupee | ForEach-Object { "$_".Trim() })
                Confirm-Equal 'Étape coupée : allée au bout une seule fois' 1 @($lines | Where-Object { $_ -eq 'fin' }).Count
                Confirm-That 'Étape coupée : reprise et réussie' {
                    $step = $system.steps | Where-Object { "$($_.name)".EndsWith(' : Étape coupée') }
                    if (-not $step) { 'étape absente' } elseif ($step.status -eq 'Succeeded' -and $log -match "Étape coupée[^\r\n]{1,4}: l'étape recommence") { $true } else { "$($step.status) : $($step.message)" }
                } ('commencée {0} fois' -f @($lines | Where-Object { $_ -eq 'debut' }).Count)
                if ($script:Cut -eq 'essai') { Confirm-That 'Coupure vue par Windows (événement 41)' { @($facts.Redemarrages | Where-Object { $_ -match '^\S+ 41 Microsoft-Windows-Kernel-Power,' }).Count -ge 1 } }
            }
        } $known

        Invoke-Part "Fin de l'ouverture automatique" {
            # La tâche de report efface le mot de passe dans les minutes qui suivent la dernière ouverture, puis se retire.
            Confirm-That 'Tâches provisoires retirées' {
                $limit = (Get-Date).AddMinutes(15)
                do {
                    $left = @(Invoke-Guest { Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object TaskName } -Tries 3 | Where-Object { $_ -notin 'NetworkDrives', 'Report' })
                    if (-not $left) { return $true }
                    Start-Sleep -Seconds 20
                } while ((Get-Date) -lt $limit)
                "après 15 minutes : $($left -join ', ')"
            }
            $guest = Invoke-Guest $readState -Tries 3
            Write-Host "Ouverture automatique : $($guest.AutoLogon)"
            Confirm-That 'Mot de passe absent du registre de Winlogon' { if ($guest.AutoLogon -like '*mot de passe absent') { $true } else { $guest.AutoLogon } }
            Invoke-Guest { "$(Get-Content -LiteralPath 'C:\Windows\Logs\NTLike\Deferred.log' -Tail 30 -Encoding UTF8 -ErrorAction SilentlyContinue | Out-String)" } -Tries 3 | Write-Host
        } $script:LastLogon

        Invoke-Part 'Rapport du poste' { Confirm-Report } $script:Finished

        Invoke-Part 'Mots de passe' {
            $secrets = @{}
            foreach ($secret in 'NTLIKE_ESSAI_MOTDEPASSE', 'NTLIKE_ESSAI_MOTDEPASSE_DOMAINE') { if ([Environment]::GetEnvironmentVariable($secret)) { $secrets[$secret] = [Environment]::GetEnvironmentVariable($secret) } }
            Confirm-That 'Aucun mot de passe sur le poste : fichiers, registre, journaux, tâches, secret LSA' {
                # Les fichiers de Windows et des logiciels gardent leur date, plus ancienne que l'installation : ils ne sont pas lus.
                $places = @(Invoke-Guest { param([string] $Search, [hashtable] $Secrets) & ([scriptblock]::Create($Search)) -Secrets $Secrets -Since (Get-Date).AddHours(-12) } @([IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\src\Ntlike.Core\Templates\Trials\Find-Secrets.ps1')), $secrets))
                if ($places) { ($places | ForEach-Object { "$($_.Lieu) ($($_.Forme), $($_.Secret))" }) -join ' ; ' } else { $true }
            }
        } $script:LastLogon
    }
}
finally { if (-not $KeepMachine) { Remove-TestMachine } }
exit [Math]::Min(1, (Save-Checks $ReportDirectory $kind))
