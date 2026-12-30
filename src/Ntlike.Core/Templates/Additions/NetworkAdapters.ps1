
# Règle les cartes réseau : passe specialize (-Setup), puis début de la post-installation. Le script reste sur le poste : un poste
# copié d'une machine de référence le relance avec son propre fichier de réponses.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ntlErrors = New-Object System.Collections.ArrayList
$ntlState = Join-Path $PSScriptRoot 'Adapters.state'
# Chaque attente compte ses tours : l'horloge est souvent remise à l'heure à l'arrivée du réseau.

if (-not (Get-Command -Name Write-NtlikeLog -ErrorAction SilentlyContinue)) {
    function Write-NtlikeLog {
        param([string]$Message, [string]$Level = 'Info')
        try {
            $ntlDirectory = [Environment]::ExpandEnvironmentVariables($NtlLogDirectory)
            if (-not (Test-Path -LiteralPath $ntlDirectory)) { $null = New-Item -ItemType Directory -Path $ntlDirectory -Force }
            $ntlLine = '{0} [{1}] {2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Level.ToUpperInvariant(), $Message
            Add-Content -LiteralPath (Join-Path $ntlDirectory 'NetworkAdapters.log') -Value $ntlLine -Encoding UTF8
        }
        catch { }
    }
}

# L'étoile et le point d'interrogation sont les seuls caractères génériques : un nom de carte peut contenir des crochets.
function Test-NtlPattern([string]$Text, [string]$Pattern) {
    return $Text -like ($Pattern -replace '([`\[\]])', '`$1')
}

function Invoke-NtlSetting([string]$Label, [scriptblock]$Action) {
    try { & $Action }
    catch {
        $null = $ntlErrors.Add($Label + ' : ' + $_.Exception.Message)
        Write-NtlikeLog -Message ($Label + ' : ' + $_.Exception.Message) -Level Warning
    }
}

function Invoke-NtlNetsh([string]$Arguments, [switch]$Optional) {
    $ntlWords = $Arguments.Split(' ')
    $ntlOutput = (& netsh.exe @ntlWords | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -and -not $Optional) { throw ('netsh ' + $Arguments + ' : ' + $ntlOutput) }
}

function Get-NtlMac($Card) { return ([string]$Card.MacAddress).Replace(':', '-').ToUpperInvariant() }

function Get-NtlCards([switch]$Physical) {
    if ($Physical) { return @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Sort-Object -Property ifIndex) }
    return @(Get-NetAdapter -ErrorAction SilentlyContinue | Sort-Object -Property ifIndex)
}

# Connectées d'abord, puis les cartes à câble.
function Get-NtlPreferred($Cards) {
    return @($Cards | Sort-Object -Property @{ Expression = { if ($_.Status -eq 'Up') { 0 } else { 1 } } }, @{ Expression = { if ([string]$_.PhysicalMediaType -eq '802.3') { 0 } else { 1 } } }, ifIndex)
}

function Test-NtlComputer($Item) {
    if ($Item.Computers.Count -eq 0) { return $true }
    $ntlNames = @($env:COMPUTERNAME)
    $ntlNames += [string](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' -Name ComputerName -ErrorAction SilentlyContinue).ComputerName
    $ntlNames += ([string](Get-CimInstance -ClassName Win32_BIOS -ErrorAction SilentlyContinue).SerialNumber).Trim()
    $ntlNames += @(Get-NtlCards | ForEach-Object { Get-NtlMac $_ })
    foreach ($ntlPattern in $Item.Computers) {
        foreach ($ntlName in $ntlNames) { if ($ntlName -and (Test-NtlPattern $ntlName $ntlPattern)) { return $true } }
    }
    return $false
}

function Select-NtlCards($Item, [int]$Index, $Used, $Known) {
    # Cartes choisies au passage précédent : leur nom ou l'état de leur câble a pu changer depuis.
    $ntlMacs = @($Known | Where-Object { $_.Index -eq $Index } | ForEach-Object { $_.Mac })
    if ($ntlMacs.Count -gt 0) {
        $ntlFound = @(Get-NtlCards | Where-Object { $ntlMacs -contains (Get-NtlMac $_) -and $Used -notcontains $_.ifIndex })
        if ($ntlFound.Count -gt 0) { return $ntlFound }
    }

    if ($Item.Mac) {
        $ntlFound = @(Get-NtlCards -Physical | Where-Object { (Get-NtlMac $_) -eq $Item.Mac })
        if ($ntlFound.Count -eq 0) { $ntlFound = @(Get-NtlCards | Where-Object { (Get-NtlMac $_) -eq $Item.Mac }) }
    }
    elseif ($Item.Match) {
        $ntlFound = @(Get-NtlCards | Where-Object { (Test-NtlPattern $_.Name $Item.Match) -or (Test-NtlPattern $_.InterfaceDescription $Item.Match) })
    }
    else {
        for ($ntlTry = 0; $ntlTry -lt 20; $ntlTry++) {
            $ntlFound = @(Get-NtlCards -Physical | Where-Object { $Used -notcontains $_.ifIndex })
            $ntlUp = @($ntlFound | Where-Object { $_.Status -eq 'Up' })
            if ($ntlFound.Count -eq 0 -or $ntlUp.Count -gt 0) { break }
            Start-Sleep -Seconds 1
        }
        return @(Get-NtlPreferred $ntlFound | Select-Object -First 1)
    }

    $ntlFound = @($ntlFound | Where-Object { $Used -notcontains $_.ifIndex })
    # Une adresse ou un nom ne sert qu'à une carte.
    if ($Item.Ipv4.Count + $Item.Ipv6.Count -gt 0 -or $Item.NewName) { return @(Get-NtlPreferred $ntlFound | Select-Object -First 1) }
    return $ntlFound
}

function Set-NtlAddresses($Item, [int]$Index) {
    $ntlName = 'name=' + $Index
    $ntlOnCard = 'interface=' + $Index
    $ntlFirst = 0
    if (-not $Item.Dhcp -and $Item.Ipv4.Count -gt 0) {
        $ntlAddress, $ntlMask = $Item.Ipv4[0].Split(' ')
        $ntlGateway = 'none'
        if ($Item.Gateways4.Count -gt 0) { $ntlGateway = $Item.Gateways4[0] }
        $ntlCommand = "interface ipv4 set address $ntlName source=static address=$ntlAddress mask=$ntlMask gateway=$ntlGateway"
        try { Invoke-NtlNetsh $ntlCommand }
        catch {
            # « L'objet existe déjà » : adresse ou passerelle gardée d'un réglage précédent.
            Invoke-NtlNetsh "interface ipv4 set address $ntlName source=dhcp" -Optional
            Invoke-NtlNetsh $ntlCommand
        }
        $ntlFirst = 1
    }
    elseif (-not $Item.Dhcp) {
        Set-NetIPInterface -InterfaceIndex $Index -AddressFamily IPv4 -Dhcp Disabled
    }
    else {
        $ntlCurrent = Get-NetIPInterface -InterfaceIndex $Index -AddressFamily IPv4 -ErrorAction SilentlyContinue
        if (-not $ntlCurrent -or [string]$ntlCurrent.Dhcp -ne 'Enabled') { Invoke-NtlNetsh "interface ipv4 set address $ntlName source=dhcp" }
        if ($Item.Ipv4.Count -gt 0) { Invoke-NtlNetsh "interface ipv4 set interface $ntlOnCard dhcpstaticipcoexistence=enabled" }
    }

    # Retirée avant d'être ajoutée : le script passe deux fois.
    foreach ($ntlPair in @($Item.Ipv4 | Select-Object -Skip $ntlFirst)) {
        $ntlAddress, $ntlMask = $ntlPair.Split(' ')
        Invoke-NtlNetsh "interface ipv4 delete address $ntlName address=$ntlAddress" -Optional
        Invoke-NtlNetsh "interface ipv4 add address $ntlName address=$ntlAddress mask=$ntlMask"
    }
    foreach ($ntlGateway in @($Item.Gateways4 | Select-Object -Skip $ntlFirst)) {
        Invoke-NtlNetsh "interface ipv4 delete route prefix=0.0.0.0/0 $ntlOnCard nexthop=$ntlGateway" -Optional
        Invoke-NtlNetsh "interface ipv4 add route prefix=0.0.0.0/0 $ntlOnCard nexthop=$ntlGateway"
    }
    foreach ($ntlPrefix in $Item.Ipv6) {
        Invoke-NtlNetsh ("interface ipv6 delete address $ntlOnCard address=" + $ntlPrefix.Split('/')[0]) -Optional
        Invoke-NtlNetsh "interface ipv6 add address $ntlOnCard address=$ntlPrefix"
    }
    foreach ($ntlGateway in $Item.Gateways6) {
        Invoke-NtlNetsh "interface ipv6 delete route prefix=::/0 $ntlOnCard nexthop=$ntlGateway" -Optional
        Invoke-NtlNetsh "interface ipv6 add route prefix=::/0 $ntlOnCard nexthop=$ntlGateway"
    }
}

function Set-NtlDnsServers([string]$Family, $Servers, [int]$Index) {
    for ($ntlRank = 0; $ntlRank -lt $Servers.Count; $ntlRank++) {
        $ntlServer = $Servers[$ntlRank]
        if ($ntlRank -eq 0) { Invoke-NtlNetsh "interface $Family set dnsservers name=$Index source=static address=$ntlServer validate=no" }
        else { Invoke-NtlNetsh "interface $Family add dnsservers name=$Index address=$ntlServer index=$($ntlRank + 1) validate=no" }
    }
}

function Disable-NtlNetBios($Card) {
    $ntlKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\NetBT\Parameters\Interfaces\Tcpip_' + $Card.InterfaceGuid
    if (-not (Test-Path -LiteralPath $ntlKey)) { $null = New-Item -Path $ntlKey -Force }
    $null = New-ItemProperty -LiteralPath $ntlKey -Name NetbiosOptions -Value 2 -PropertyType DWord -Force
    # Prise en compte immédiate ; refusée par une carte sans adresse, qui lira le registre.
    $ntlConfiguration = Get-CimInstance -ClassName Win32_NetworkAdapterConfiguration -Filter ('InterfaceIndex=' + $Card.ifIndex) -ErrorAction SilentlyContinue
    if ($ntlConfiguration) { $null = Invoke-CimMethod -InputObject $ntlConfiguration -MethodName SetTcpipNetbios -Arguments @{ TcpipNetbiosOptions = [uint32]2 } -ErrorAction SilentlyContinue }
}

function Set-NtlCategory($Item, $Card) {
    # Windows classe un réseau quelques secondes après la connexion de la carte. Un poste installé sans câble n'est pas en échec.
    $ntlTries = if ($Card.Status -eq 'Up') { 30 } else { 3 }
    for ($ntlTry = 0; $ntlTry -lt $ntlTries; $ntlTry++) {
        $ntlNetwork = Get-NetConnectionProfile -InterfaceIndex $Card.ifIndex -ErrorAction SilentlyContinue
        if ($ntlNetwork) { break }
        Start-Sleep -Seconds 2
    }
    if (-not $ntlNetwork) {
        Write-NtlikeLog -Message ('Type de réseau inchangé : ' + $Card.Name + ' sans réseau.') -Level Warning
        return
    }
    if ([string]$ntlNetwork.NetworkCategory -ne 'DomainAuthenticated') { Set-NetConnectionProfile -InterfaceIndex $Card.ifIndex -NetworkCategory $Item.Category }
}

function Set-NtlCard($Item, $Card, [string]$FirstName) {
    $ntlIndex = [int]$Card.ifIndex
    $ntlLabel = 'Carte ' + $Card.Name
    $ntlFailures = $ntlErrors.Count
    $ntlKeys = @($FirstName, (Get-NtlMac $Card))
    $ntlAnswers = { param($List) @($List | Where-Object { $ntlKeys -contains $_ }).Count -gt 0 }

    # Les noms donnés à ces commandes acceptent des motifs.
    $ntlEscaped = [System.Management.Automation.WildcardPattern]::Escape($Card.Name)

    if ($null -ne $Item.Vlan -and [string]$Card.VlanID -ne [string]$Item.Vlan) {
        Invoke-NtlSetting "$ntlLabel, VLAN" {
            Set-NetAdapter -InputObject $Card -VlanID $Item.Vlan -Confirm:$false
            # La carte redémarre.
            for ($ntlTry = 0; $ntlTry -lt 10 -and -not (Get-NetIPInterface -InterfaceIndex $ntlIndex -ErrorAction SilentlyContinue); $ntlTry++) { Start-Sleep -Seconds 1 }
        }
    }
    if ($Item.DisableIpv6) { Invoke-NtlSetting "$ntlLabel, IPv6" { Disable-NetAdapterBinding -Name $ntlEscaped -ComponentID ms_tcpip6 } }
    if ($Item.WakeOnLan) { Invoke-NtlSetting "$ntlLabel, réveil par le réseau" { Set-NetAdapterPowerManagement -Name $ntlEscaped -WakeOnMagicPacket Enabled } }
    foreach ($ntlFamily in @('ipv4', 'ipv6')) {
        # IPv6 peut aussi être retiré de tout l'ordinateur.
        if ($ntlFamily -eq 'ipv6' -and ($Item.DisableIpv6 -or -not (Get-NetIPInterface -InterfaceIndex $ntlIndex -AddressFamily IPv6 -ErrorAction SilentlyContinue))) { continue }
        if ($null -ne $Item.Metric) { Invoke-NtlSetting "$ntlLabel, métrique" { Invoke-NtlNetsh "interface $ntlFamily set interface interface=$ntlIndex metric=$($Item.Metric)" } }
        # 1280 est la plus petite valeur d'IPv6.
        if ($null -ne $Item.Mtu -and ($ntlFamily -eq 'ipv4' -or $Item.Mtu -ge 1280)) { Invoke-NtlSetting "$ntlLabel, MTU" { Invoke-NtlNetsh "interface $ntlFamily set subinterface interface=$ntlIndex mtu=$($Item.Mtu) store=persistent" } }
    }
    if (& $ntlAnswers $NtlAnswered.Addresses) { Write-NtlikeLog -Message "$ntlLabel : adresses du fichier de réponses gardées." }
    else { Invoke-NtlSetting "$ntlLabel, adresses" { Set-NtlAddresses $Item $ntlIndex } }
    if (& $ntlAnswers $NtlAnswered.Dns) { Write-NtlikeLog -Message "$ntlLabel : serveurs DNS du fichier de réponses gardés." }
    else {
        if ($Item.Dns4.Count + $Item.Dns6.Count -gt 0) {
            Invoke-NtlSetting "$ntlLabel, serveurs DNS" { Set-NtlDnsServers 'ipv4' $Item.Dns4 $ntlIndex; Set-NtlDnsServers 'ipv6' $Item.Dns6 $ntlIndex }
        }
        if ($Item.Suffix) { Invoke-NtlSetting "$ntlLabel, suffixe DNS" { Set-DnsClient -InterfaceIndex $ntlIndex -ConnectionSpecificSuffix $Item.Suffix } }
    }
    if ($Item.DisableNetBios -and -not (& $ntlAnswers $NtlAnswered.NetBios)) { Invoke-NtlSetting "$ntlLabel, NetBIOS" { Disable-NtlNetBios $Card } }
    if ($Item.NewName -and $Card.Name -cne $Item.NewName) { Invoke-NtlSetting "$ntlLabel, nom" { Rename-NetAdapter -InputObject $Card -NewName $Item.NewName } }
    if ($Item.Category -and -not $Setup) { Invoke-NtlSetting "$ntlLabel, type de réseau" { Set-NtlCategory $Item $Card } }
    if ($ntlErrors.Count -eq $ntlFailures) { Write-NtlikeLog -Message "$ntlLabel réglée ($(Get-NtlMac $Card))." }
}

try {
    for ($ntlTry = 0; $ntlTry -lt 30 -and @(Get-NtlCards).Count -eq 0; $ntlTry++) { Start-Sleep -Seconds 1 }

    $ntlKnown = @()
    if (Test-Path -LiteralPath $ntlState) {
        $ntlKnown = @(Get-Content -LiteralPath $ntlState -Encoding UTF8 | Where-Object { $_ } | ForEach-Object {
            $ntlIndexText, $ntlMac, $ntlName = $_.Split('|')
            New-Object PSObject -Property @{ Index = [int]$ntlIndexText; Mac = $ntlMac; Name = $ntlName }
        })
    }

    $ntlUsed = @()
    $ntlChosen = @()
    for ($ntlRow = 0; $ntlRow -lt $NtlAdapters.Count; $ntlRow++) {
        $ntlItem = $NtlAdapters[$ntlRow]
        if (-not (Test-NtlComputer $ntlItem)) { continue }
        $ntlCards = @(Select-NtlCards $ntlItem $ntlRow $ntlUsed $ntlKnown)
        if ($ntlCards.Count -eq 0) {
            # Une adresse MAC désigne souvent la carte d'un autre poste.
            if (-not $ntlItem.Mac) { Write-NtlikeLog -Message ('Aucune carte ne correspond à ' + $(if ($ntlItem.Match) { $ntlItem.Match } else { '« première carte »' }) + '.') -Level Warning }
            continue
        }
        foreach ($ntlCard in $ntlCards) {
            $ntlUsed += $ntlCard.ifIndex
            $ntlFirstName = [string]$ntlCard.Name
            $ntlBefore = @($ntlKnown | Where-Object { $_.Mac -eq (Get-NtlMac $ntlCard) })
            if ($ntlBefore.Count -gt 0) { $ntlFirstName = $ntlBefore[0].Name }
            $ntlChosen += '{0}|{1}|{2}' -f $ntlRow, (Get-NtlMac $ntlCard), $ntlFirstName
            Set-NtlCard $ntlItem $ntlCard $ntlFirstName
        }
    }
    Set-Content -LiteralPath $ntlState -Value $ntlChosen -Encoding UTF8
}
catch {
    $null = $ntlErrors.Add($_.Exception.Message)
    Write-NtlikeLog -Message ('Cartes réseau : ' + $_.Exception.Message) -Level Warning
}

# Pendant l'installation, une carte mal réglée ne doit pas arrêter Windows.
if ($ntlErrors.Count -gt 0 -and -not $Setup) { throw ('Cartes réseau : ' + ($ntlErrors -join ' ; ')) }
