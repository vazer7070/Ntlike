# Fonctions communes aux scripts de l'essai complet (à charger avec « . .\Common.ps1 »).
# Compatible Windows PowerShell 5.1 et PowerShell 7.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$OutputEncoding = New-Object System.Text.UTF8Encoding $false

if (-not (Test-Path Variable:script:Checks)) { $script:Checks = New-Object 'System.Collections.Generic.List[object]' }
$script:Clock = [Diagnostics.Stopwatch]::StartNew()

function Write-Section([string] $Title) {
    Write-Host ''
    Write-Host ('=== [{0:hh\:mm\:ss}] {1} ===' -f $script:Clock.Elapsed, $Title)
}

function Add-Check {
    param(
        [Parameter(Mandatory)] [string] $Name,
        [Parameter(Mandatory)] [ValidateSet('OK', 'ECHEC', 'IGNORE')] [string] $State,
        [string] $Detail
    )
    $script:Checks.Add([pscustomobject]@{ Nom = $Name; Etat = $State; Detail = $Detail })
    $line = '[{0}] {1}' -f $State.PadRight(6), $Name
    if ($Detail) { $line += " : $Detail" }
    Write-Host $line
}

# Contrôle : le bloc renvoie $true (réussite) ou autre chose (affiché comme explication de l'échec).
# Le bloc lit les variables de l'appelant : celles d'ici ont des noms qu'il n'emploie pas.
function Confirm-That {
    param([Parameter(Mandatory)] [string] $ConfirmLabel, [Parameter(Mandatory)] [scriptblock] $ConfirmTest, [string] $ConfirmDetail)
    try {
        $confirmValue = & $ConfirmTest
        if ($confirmValue -is [bool] -and $confirmValue) { Add-Check $ConfirmLabel 'OK' $ConfirmDetail }
        else { Add-Check $ConfirmLabel 'ECHEC' $(if ($confirmValue -is [bool] -or $null -eq $confirmValue) { $ConfirmDetail } else { ($confirmValue | Out-String).Trim() }) }
    }
    catch { Add-Check $ConfirmLabel 'ECHEC' "erreur : $($_.Exception.Message)" }
}

function Confirm-Equal {
    param([Parameter(Mandatory)] [string] $Name, $Expected, $Actual)
    if ("$Expected" -eq "$Actual") { Add-Check $Name 'OK' "$Actual" }
    else { Add-Check $Name 'ECHEC' "attendu « $Expected », obtenu « $Actual »" }
}

# Enregistre les contrôles de ce script dans le rapport commun et renvoie le nombre d'échecs.
function Save-Checks([Parameter(Mandatory)] [string] $ReportDirectory, [Parameter(Mandatory)] [string] $Part) {
    New-Item -ItemType Directory -Force -Path $ReportDirectory | Out-Null
    $path = Join-Path $ReportDirectory "$Part.controles.json"
    $json = ConvertTo-Json -InputObject @($script:Checks.ToArray()) -Depth 4
    [IO.File]::WriteAllText($path, $json, (New-Object System.Text.UTF8Encoding $false))
    $failed = @($script:Checks | Where-Object Etat -eq 'ECHEC')
    Write-Host ''
    Write-Host ('{0} : {1} contrôles, {2} échec(s), {3} ignoré(s)' -f $Part, $script:Checks.Count, $failed.Count, @($script:Checks | Where-Object Etat -eq 'IGNORE').Count)
    foreach ($check in $failed) { Write-Host ('  - {0} : {1}' -f $check.Nom, $check.Detail) }
    $failed.Count
}

# Lance un programme, affiche et enregistre sa sortie, et renvoie son code de sortie.
function Invoke-Logged {
    param([Parameter(Mandatory)] [string] $FilePath, [string[]] $Arguments = @(), [string] $LogFile, [switch] $Quiet)
    Write-Host ('> {0} {1}' -f (Split-Path -Leaf $FilePath), ($Arguments -join ' '))
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $FilePath @Arguments 2>&1 | ForEach-Object {
            # Des programmes de Windows écrivent en UTF-16 dans un tube (wdsutil) : un caractère nul suit chaque lettre.
            $text = "$_".Replace([string][char]0, '')
            if ($LogFile) { [IO.File]::AppendAllText($LogFile, $text + [Environment]::NewLine, (New-Object System.Text.UTF8Encoding $false)) }
            if (-not $Quiet) { Write-Host $text }
        }
        $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
}

# Téléchargement, recommencé quand le serveur ne répond pas, coupe la connexion ou n'envoie plus rien pendant une minute.
function Save-Download([Parameter(Mandatory)] [string] $Url, [Parameter(Mandatory)] [string] $Path) {
    if (Test-Path -LiteralPath $Path) { return }
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    & curl.exe --fail --location --silent --show-error --connect-timeout 30 --speed-limit 1000 --speed-time 60 --retry 5 --retry-all-errors --retry-delay 5 --output "$Path.partiel" $Url
    if ($LASTEXITCODE -ne 0) { throw "Téléchargement impossible ($LASTEXITCODE) : $Url" }
    Move-Item -LiteralPath "$Path.partiel" -Destination $Path
}

# Réseau des machines virtuelles de l'essai : commutateur interne, traduction d'adresses et DHCP sur cet ordinateur.
$script:NetworkName = 'ntlike-essai'
$script:NetworkGateway = '192.168.77.1'
$script:DomainName = 'essai.ntlike.test'
$script:DomainControllerAddress = '192.168.77.10'

function Initialize-TestNetwork([string[]] $DnsServer = @('1.1.1.1', '8.8.8.8')) {
    $alias = "vEthernet ($script:NetworkName)"
    if (-not (Get-VMSwitch -Name $script:NetworkName -ErrorAction SilentlyContinue)) { New-VMSwitch -Name $script:NetworkName -SwitchType Internal | Out-Null }
    $adapter = Get-NetAdapter -Name $alias
    if (-not (Get-NetIPAddress -InterfaceIndex $adapter.ifIndex -IPAddress $script:NetworkGateway -ErrorAction SilentlyContinue)) {
        New-NetIPAddress -InterfaceIndex $adapter.ifIndex -IPAddress $script:NetworkGateway -PrefixLength 24 | Out-Null
    }
    if (-not (Get-NetNat -Name $script:NetworkName -ErrorAction SilentlyContinue)) { New-NetNat -Name $script:NetworkName -InternalIPInterfaceAddressPrefix 192.168.77.0/24 | Out-Null }
    $role = Install-WindowsFeature DHCP -IncludeManagementTools
    if (-not (Get-Command Get-DhcpServerv4Scope -ErrorAction SilentlyContinue)) {
        throw "Le rôle DHCP est incomplet ($($role.ExitCode)) : un rôle retiré avant lui attend un redémarrage de cet ordinateur."
    }
    if (-not (Get-DhcpServerv4Scope -ScopeId 192.168.77.0 -ErrorAction SilentlyContinue)) {
        Add-DhcpServerv4Scope -Name $script:NetworkName -StartRange 192.168.77.50 -EndRange 192.168.77.99 -SubnetMask 255.255.255.0
    }
    Set-DhcpServerv4OptionValue -ScopeId 192.168.77.0 -Router $script:NetworkGateway -DnsServer $DnsServer -Force
    Set-DhcpServerv4Binding -InterfaceAlias $alias -BindingState $true
    # WDS prend le port 67 par défaut : sur le même ordinateur, le serveur DHCP ne répond plus.
    if (Get-Service WDSServer -ErrorAction SilentlyContinue) {
        & wdsutil.exe /Set-Server /UseDhcpPorts:No /DhcpOption60:Yes | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "wdsutil a renvoyé $LASTEXITCODE : le port du serveur DHCP reste pris par WDS." }
        Restart-Service WDSServer -Force
    }
    Restart-Service DHCPServer
    Write-Host "Réseau 192.168.77.0/24 : DHCP et traduction d'adresses prêts (DNS : $($DnsServer -join ', '))."
}

# Mémoire à donner à une machine virtuelle : ce qui est demandé, réduit à ce que l'hôte peut encore fournir.
function Get-VmMemory([Parameter(Mandatory)] [int] $Wanted, [int] $Minimum = 2048, [int] $Reserve = 400) {
    [GC]::Collect()
    $os = Get-CimInstance Win32_OperatingSystem
    $free = [int]($os.FreePhysicalMemory / 1KB)
    $megabytes = [Math]::Max($Minimum, [Math]::Min($Wanted, [Math]::Floor(($free - $Reserve) / 128) * 128))
    Write-Host ('Mémoire : {0:N0} Mo libres sur {1:N0} ; {2:N0} Mo pour la machine virtuelle.' -f $free, ($os.TotalVisibleMemorySize / 1KB), $megabytes)
    if ($megabytes -lt $Wanted) {
        Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 8 | ForEach-Object { '  {0,6:N0} Mo  {1}' -f ($_.WorkingSet64 / 1MB), $_.ProcessName } | Write-Host
    }
    [int] $megabytes
}

# Démarre une machine virtuelle en réduisant sa mémoire tant que l'hôte n'en a pas assez.
function Start-TestMachine([Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [int] $Megabytes, [int] $Minimum = 1536) {
    while ($true) {
        Set-VMMemory -VMName $Name -StartupBytes ($Megabytes * 1MB)
        try { Start-VM -Name $Name -ErrorAction Stop; Write-Host "Machine $Name démarrée avec $Megabytes Mo."; return }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8007000E|memory|mémoire' -or $Megabytes - 256 -lt $Minimum) { throw }
            $Megabytes -= 256
            Start-Sleep -Seconds 5
        }
    }
}

# Attend que le contrôleur de domaine d'essai publie ses enregistrements et que le compte de jonction puisse s'authentifier.
function Wait-DomainController([int] $TimeoutMinutes = 20) {
    $limit = (Get-Date).AddMinutes($TimeoutMinutes)
    $reason = ''
    while ((Get-Date) -lt $limit) {
        try {
            $null = Resolve-DnsName "_ldap._tcp.dc._msdcs.$script:DomainName" -Type SRV -Server $script:DomainControllerAddress -DnsOnly -ErrorAction Stop
            $null = Find-DomainComputer '*'
            return $true
        }
        catch { $reason = $_.Exception.Message; Start-Sleep -Seconds 10 }
    }
    foreach ($log in 'installation.log', 'domaine.log') {
        Write-Host "--- Contrôleur de domaine : $log"
        try {
            $text = (New-Object Net.WebClient).DownloadString("http://${script:DomainControllerAddress}:8099/$log")
            ($text -split "`n" | Select-Object -Last 60) -join "`n" | Write-Host
        }
        catch { Write-Host "Illisible : $($_.Exception.Message)" }
    }
    throw "Contrôleur de domaine indisponible après $TimeoutMinutes min : $reason"
}

# Comptes ordinateurs de l'unité d'organisation « Postes », lus avec le compte de jonction.
function Find-DomainComputer([string] $Name) {
    $root = New-Object System.DirectoryServices.DirectoryEntry "LDAP://$script:DomainControllerAddress/OU=Postes,DC=essai,DC=ntlike,DC=test", 'ESSAI\jonction', $env:NTLIKE_ESSAI_MOTDEPASSE_DOMAINE
    try {
        $searcher = New-Object System.DirectoryServices.DirectorySearcher $root, "(&(objectCategory=computer)(name=$Name))", @('name', 'dNSHostName', 'distinguishedName', 'operatingSystem', 'userAccountControl')
        foreach ($entry in $searcher.FindAll()) {
            [pscustomobject]@{
                Nom = "$($entry.Properties['name'])"; NomDns = "$($entry.Properties['dnshostname'])"
                Chemin = "$($entry.Properties['distinguishedname'])"; Systeme = "$($entry.Properties['operatingsystem'])"
            }
        }
    }
    finally { $root.Dispose() }
}
