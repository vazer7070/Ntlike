<#
.SYNOPSIS
  Démarre par le réseau de vraies machines Hyper-V, une BIOS et une UEFI, sur un vrai serveur Windows : une ligne par contrôle.
.DESCRIPTION
  DHCP, WDS et IIS sont sur cet ordinateur, et les machines sur un commutateur interne. WDS donne d'abord seul son image de démarrage.
  Il sert ensuite iPXE (Set-NtlikeWdsBoot.ps1), avec le réglage d'origine puis sans touche à presser ; l'entrée « Windows (WDS) » lui
  rend la machine ; enfin le script de NTLike pour le DHCP de Windows Server le remplace. Ce que chaque machine demande vient du journal
  de WDS et d'un témoin web que le script iPXE appelle. Vingt minutes.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe à essayer.
.PARAMETER Image
  ISO de Windows, chemin ou adresse : son boot.wim est importé dans WDS si cet ordinateur n'a pas de Windows RE.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $WorkDirectory = (Join-Path $env:SystemDrive '\ntlike-postes'),
    [string] $ReportDirectory,
    [string] $Image,
    [int] $Port = 8099,
    [int] $WitnessPort = 8098
)
$tests = Split-Path -Parent $PSScriptRoot
. (Join-Path $tests 'Common.ps1')
. (Join-Path $tests 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath

$wdsUtil = Join-Path $env:SystemRoot 'System32\wdsutil.exe'
$windowsShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$bootPrograms = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE\Providers\BINLSVC\BootPrograms'
$address = $script:NetworkGateway
$scope = '192.168.77.0'
$alias = "vEthernet ($script:NetworkName)"
$pxe = Join-Path $WorkDirectory 'PXE'
$web = Join-Path $pxe 'Essai-Postes'
$capture = Join-Path $WorkDirectory 'dhcp.etl'
# La touche est celle que WDS attend : F12, ou Entrée en UEFI.
$bios = [pscustomobject]@{ Name = 'ntlike-bios'; Title = 'BIOS'; Generation = 1; Mac = '024E544C1001'; Key = 123; Id = '' }
$uefi = [pscustomobject]@{ Name = 'ntlike-uefi'; Title = 'UEFI'; Generation = 2; Mac = '024E544C1002'; Key = 13; Id = '' }
$both = $bios, $uefi
$script:remoteInstall = ''
$script:addresses = @{}
$script:events = New-Object 'System.Collections.Generic.HashSet[string]'
$script:journals = @()
$script:screens = @{}
$script:seen = New-Object 'System.Collections.Concurrent.ConcurrentQueue[string]'
$script:listener = $null
$script:ready = $false
$script:bootImage = $false
$script:alone = @{}

# --- Serveur ---

function Restart-Wds {
    foreach ($attempt in 1..24) { if ("$((Get-Service -Name WDSServer).Status)" -notlike '*Pending') { break }; Start-Sleep -Seconds 5 }
    Restart-Service -Name WDSServer -Force
}

function Set-Wds([string[]] $Arguments) {
    $code = Invoke-Logged $wdsUtil (@('/Set-Server') + $Arguments)
    Restart-Wds
    if ($code -ne 0) { throw "wdsutil $($Arguments -join ' ') : code $code" }
}

# Un script de NTLike, lancé comme par une tâche planifiée : Windows PowerShell 5.1, avec ses propres modules.
function Invoke-ServerScript([string] $Name, [string[]] $Arguments = @()) {
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { Invoke-Logged $windowsShell (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $pxe $Name)) + $Arguments) }
    finally { $env:PSModulePath = $modules }
}

# Écrit un preset de démarrage réseau et les fichiers que NTLike en tire.
function Write-Files([hashtable] $Options) {
    $preset = Join-Path $WorkDirectory 'essai.ntlike.json'
    $all = @{ enabled = $true; serverAddress = $address } + $Options
    [IO.File]::WriteAllText($preset, (ConvertTo-Json @{ schemaVersion = 1; name = 'Essai-Postes'; system = 'linux'; deployment = @{ pxe = $all } } -Depth 6), $script:Utf8)
    $code = Invoke-Logged $Program @('pxe', 'config', $preset, '-o', $pxe)
    if ($code -ne 0) { throw "ntlike pxe config : code $code" }
    if (-not (Test-Path -LiteralPath (Join-Path $pxe 'ipxe'))) {
        $code = Invoke-Logged $Program @('pxe', 'files', $preset, '-o', (Join-Path $pxe 'ipxe'), '--yes')
        if ($code -ne 0) { throw "ntlike pxe files : code $code" }
    }
}

# Menu de NTLike servi par WDS, avec l'entrée démarrée sans choix.
function Publish-Menu([string] $Entry) {
    Write-Files @{ dhcpServers = 'wds'; wds = @{ iis = $true; menuSeconds = 3; defaultEntry = $Entry }; linux = @{ enabled = $true; url = "http://${address}:$Port/linux/essai" } }
    $code = Invoke-ServerScript 'Set-NtlikeWdsBoot.ps1'
    if ($code -ne 0) { throw "Set-NtlikeWdsBoot.ps1 : code $code" }
}

function Get-BootStore([string] $Filter) { @(Get-ChildItem -LiteralPath (Join-Path $script:remoteInstall 'Tmp') -Filter $Filter | Sort-Object LastWriteTime -Descending) }

# Images nommées par chaque BCD que WDS prépare : celui d'un poste BIOS, d'un poste x64 reconnu, d'un poste UEFI… Il les refait après un import.
function Show-BootStores {
    foreach ($attempt in 1..15) {
        $stores = @(foreach ($store in Get-BootStore '*.bcd') {
            $copy = Join-Path $WorkDirectory 'lecture.bcd'
            Copy-Item -LiteralPath $store.FullName -Destination $copy -Force
            $text = (& bcdedit.exe /store $copy /enum all 2>&1) -join "`n"
            [pscustomobject]@{ Name = $store.Name; Text = $text; Images = @([regex]::Matches($text, '(?i)\\[^\s,\]]+\.wim') | ForEach-Object Value | Sort-Object -Unique) }
        })
        if (@($stores | Where-Object { $_.Images.Count -gt 0 }).Count -gt 0) { break }
        Start-Sleep -Seconds 2
    }
    foreach ($store in $stores) {
        Write-Host ('  {0,-58} {1}' -f $store.Name, $(if ($store.Images.Count) { $store.Images -join ' ' } else { '(aucune image)' }))
        if ($store.Name -like 'x86x64*') { Write-Host $store.Text }
    }
}

# Image de démarrage à importer : le Windows RE de cet ordinateur, sinon le boot.wim de l'ISO donnée.
function Get-BootImage {
    $copy = Join-Path $WorkDirectory 'demarrage.wim'
    $state = (& reagentc.exe /info 2>&1) -join "`n"
    Write-Host $state
    $places = @(Join-Path $env:SystemRoot 'System32\Recovery\Winre.wim')
    if ($state -match '(?i)\\\\\?\\GLOBALROOT\\device\\harddisk\d+\\partition\d+\\Recovery\\WindowsRE') { $places = @($Matches[0] + '\winre.wim') + $places }
    foreach ($place in $places) {
        if (-not [IO.File]::Exists($place)) { Write-Host "  absent : $place"; continue }
        [IO.File]::Copy($place, $copy, $true)
        [IO.File]::SetAttributes($copy, 'Normal')
        return $copy
    }
    if (-not $Image) { return }
    $iso = $Image
    if ($Image -match '^https?://') { $iso = Join-Path $WorkDirectory 'windows.iso'; Save-Download $Image $iso }
    $media = Mount-Iso $iso
    try { [IO.File]::Copy("${media}sources\boot.wim", $copy, $true); [IO.File]::SetAttributes($copy, 'Normal') }
    finally { Dismount-DiskImage -ImagePath $iso | Out-Null }
    $copy
}

# --- Témoin web ---

# Répond à tout et garde qui a demandé quoi ; dans un fil, pour répondre pendant que l'essai attend.
function Start-Witness {
    $script:listener = New-Object System.Net.HttpListener
    $script:listener.Prefixes.Add("http://+:$WitnessPort/")
    $script:listener.Start()
    New-NetFirewallRule -Name 'essai-temoin' -DisplayName 'Essai : témoin' -Direction Inbound -Protocol TCP -LocalPort $WitnessPort -Action Allow | Out-Null
    $null = Start-ThreadJob -ArgumentList $script:listener, $script:seen -ScriptBlock {
        param($listener, $seen)
        while ($listener.IsListening) {
            try { $context = $listener.GetContext() } catch { break }
            $seen.Enqueue([Uri]::UnescapeDataString($context.Request.RawUrl))
            try { $context.Response.Close([Text.Encoding]::ASCII.GetBytes("vu`n"), $true) } catch { }
        }
    }
}

# --- Machines ---

function Remove-Machines {
    foreach ($machine in $both) {
        if (-not (Get-VM -Name $machine.Name -ErrorAction SilentlyContinue)) { continue }
        Stop-VM -Name $machine.Name -TurnOff -Force -ErrorAction SilentlyContinue
        Remove-VM -Name $machine.Name -Force
    }
}

# Machines sans disque, qui démarrent d'abord par le réseau. Aucun modèle Secure Boot d'Hyper-V n'accepte à la fois les programmes de Windows et le shim d'iPXE : il est coupé.
function New-Machines {
    Remove-Machines
    foreach ($machine in $both) {
        New-VM -Name $machine.Name -Generation $machine.Generation -MemoryStartupBytes 2GB -NoVHD -Path $WorkDirectory | Out-Null
        Set-VM -Name $machine.Name -ProcessorCount 2 -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
        Get-VMNetworkAdapter -VMName $machine.Name | Remove-VMNetworkAdapter
        Add-VMNetworkAdapter -VMName $machine.Name -Name 'Reseau' -SwitchName $script:NetworkName -StaticMacAddress $machine.Mac -IsLegacy ($machine.Generation -eq 1)
        if ($machine.Generation -eq 1) { Set-VMBios -VMName $machine.Name -StartupOrder @('LegacyNetworkAdapter', 'CD', 'IDE', 'Floppy') }
        else { Set-VMFirmware -VMName $machine.Name -FirstBootDevice (Get-VMNetworkAdapter -VMName $machine.Name) -EnableSecureBoot Off }
        $machine.Id = (Get-VM -Name $machine.Name).Id.ToString()
    }
}

# Presse la touche de chaque machine deux fois par seconde, dans un fil.
function Start-Keys([hashtable] $Keys) {
    Start-ThreadJob -ArgumentList $Keys -ScriptBlock {
        param($keys)
        while ($true) {
            foreach ($id in @($keys.Keys)) {
                try { Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_Keyboard -Filter "SystemName='$id'" | Invoke-CimMethod -MethodName TypeKey -Arguments @{ keyCode = [uint32]$keys[$id] } | Out-Null } catch { }
            }
            Start-Sleep -Milliseconds 500
        }
    }
}

# Photographie l'écran d'une machine, et l'affiche s'il a changé.
function Show-Screen($Machine, [string] $Label) {
    $file = Join-Path $ReportDirectory "$Label.jpg"
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { & $windowsShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $tests 'Get-VmScreen.ps1') -VMName $Machine.Name -Path $file 2>&1 | Out-Null }
    catch { Write-Host "Écran $Label : $($_.Exception.Message)" }
    finally { $env:PSModulePath = $modules }
    if (-not (Test-Path -LiteralPath $file)) { return }
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    if ($text -eq $script:screens[$Machine.Name]) { return }
    $script:screens[$Machine.Name] = $text
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

# Range dans « $Round » les nouvelles demandes de chaque machine : son adresse vient de la table ARP et du journal de WDS, qui donne aussi les fichiers.
function Read-Requests([hashtable] $Round, [datetime] $Started, [Diagnostics.Stopwatch] $Watch) {
    foreach ($neighbor in @(Get-NetNeighbor -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue)) {
        $machine = $both | Where-Object Mac -eq ("$($neighbor.LinkLayerAddress)" -replace '[-:]')
        if ($machine) { $script:addresses[$neighbor.IPAddress] = $machine.Name }
    }
    $entries = @(foreach ($journal in $script:journals) { Get-WinEvent -FilterHashtable @{ LogName = $journal; StartTime = $Started; Id = 4096..4105 } -ErrorAction SilentlyContinue })
    foreach ($entry in @($entries | Sort-Object TimeCreated, RecordId)) {
        if (-not $script:events.Add("$($entry.LogName) $($entry.RecordId)")) { continue }
        $text = "$($entry.Message)" -replace '\s+', ' '
        $time = '{0,4:N0} s' -f ($entry.TimeCreated - $Started).TotalSeconds
        if ($entry.Id -eq 4096) {
            $machine = $both | Where-Object { $text -replace '[-:]' -match $_.Mac }
            if ($machine -and $text -match 'IP: (\d+\.\d+\.\d+\.\d+)') { $script:addresses[$Matches[1]] = $machine.Name }
            $kind = [regex]::Match($text, 'ClientArchitecture: (.+?) Prestaged').Groups[1].Value
            if ($machine -and $Round.ContainsKey($machine.Name)) { $Round[$machine.Name].Lines.Add("$time annoncé à WDS : $kind") }
            continue
        }
        if ($text -notmatch 'Client IP: (\S+) Filename: (.+?) File Size: (\d+)') { Write-Host "  $time $text"; continue }
        $name = $script:addresses[$Matches[1]]
        $file = $Matches[2]
        if (-not $name -or -not $Round.ContainsKey($name)) { Write-Host "  $time $($Matches[1]) : $file"; continue }
        if ($entry.Id -eq 4099) { $Round[$name].Lines.Add("$time demande $file ($('{0:N0}' -f [long]$Matches[3]) octets)"); $Round[$name].Asked.Add($file) }
        elseif ($entry.Id -eq 4100) { $Round[$name].Lines.Add("$time reçu    $file"); $Round[$name].Received.Add($file) }
        else { $Round[$name].Lines.Add("$time $text") }
    }
    $url = ''
    while ($script:seen.TryDequeue([ref] $url)) {
        $machine = $both | Where-Object { $url -match "mac=$($_.Mac)" }
        if (-not $machine -or -not $Round.ContainsKey($machine.Name)) { Write-Host "  témoin : $url"; continue }
        $Round[$machine.Name].Lines.Add(('{0,4:N0} s témoin  {1}' -f $Watch.Elapsed.TotalSeconds, $url))
        $Round[$machine.Name].Web.Add($url)
    }
}

# Démarre des machines ensemble et suit leurs demandes jusqu'à ce que « $Until » soit vrai de chacune, ou que le temps soit écoulé.
# « -Press » presse la touche que WDS attend ; « -Then » est attendu ensuite, et l'écran de la fin vient après « -Settle » secondes.
function Start-Round([string] $Label, [object[]] $Machines, [int] $Seconds, [scriptblock] $Until, [scriptblock] $Then, [int] $After = 150, [int] $Settle = 2, [switch] $Press) {
    Write-Host "--- $Label"
    Get-DhcpServerv4Lease -ScopeId $scope -ErrorAction SilentlyContinue | Remove-DhcpServerv4Lease -ErrorAction SilentlyContinue
    Get-NetNeighbor -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object State -ne 'Permanent' | Remove-NetNeighbor -Confirm:$false -ErrorAction SilentlyContinue
    $script:addresses = @{}
    $round = @{}
    $keys = [hashtable]::Synchronized(@{})
    foreach ($machine in $Machines) {
        $round[$machine.Name] = [pscustomobject]@{
            Seconds = $null
            Lines = [Collections.Generic.List[string]]::new(); Asked = [Collections.Generic.List[string]]::new()
            Received = [Collections.Generic.List[string]]::new(); Web = [Collections.Generic.List[string]]::new()
        }
        if ($Press) { $keys[$machine.Id] = $machine.Key }
    }
    $started = Get-Date
    $watch = [Diagnostics.Stopwatch]::StartNew()
    foreach ($machine in $Machines) { Start-VM -Name $machine.Name }
    $finger = if ($Press) { Start-Keys $keys }
    $picture = 12
    while ($watch.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 800
        Read-Requests $round $started $watch
        foreach ($machine in $Machines) {
            $state = $round[$machine.Name]
            # iPXE arrête son compte à rebours à la première touche reçue : Entrée choisit alors l'entrée par défaut.
            if ($Press -and $keys.ContainsKey($machine.Id) -and @($state.Asked | Where-Object { $_ -like '*NTLike*' }).Count -gt 0) { $keys[$machine.Id] = 13 }
            if ($null -eq $state.Seconds -and (& $Until $state)) { $state.Seconds = [int]$watch.Elapsed.TotalSeconds; $keys.Remove($machine.Id) }
        }
        $waiting = @($Machines | Where-Object { $null -eq $round[$_.Name].Seconds })
        if ($waiting.Count -eq 0) { break }
        if ($watch.Elapsed.TotalSeconds -ge $picture) {
            foreach ($machine in $waiting) { Show-Screen $machine ('{0}-{1}-{2:000}' -f $Label, $machine.Title, $picture) }
            $picture += 20
        }
    }
    if ($finger) { Stop-Job $finger; Remove-Job $finger -Force }
    $limit = $watch.Elapsed.TotalSeconds + $After
    while ($Then -and $watch.Elapsed.TotalSeconds -lt $limit -and @($Machines | Where-Object { $null -ne $round[$_.Name].Seconds -and -not (& $Then $round[$_.Name]) }).Count -gt 0) {
        Start-Sleep -Seconds 2
        Read-Requests $round $started $watch
    }
    Start-Sleep -Seconds $Settle
    Read-Requests $round $started $watch
    foreach ($machine in $Machines) {
        Show-Screen $machine "$Label-$($machine.Title)-fin"
        Stop-VM -Name $machine.Name -TurnOff -Force
        Write-Host "  $($machine.Title), $Label :"
        foreach ($line in $round[$machine.Name].Lines) { Write-Host "    $line" }
    }
    $round
}

# Le script iPXE que le menu enchaîne a tourné sur la machine : il a appelé le témoin.
$script:onScript = { param($state) $state.Web.Count -gt 0 }
# Le chargeur de Windows a trouvé son BCD et demande l'image de démarrage ; elle est ensuite arrivée en entier.
$script:onWindows = { param($state) @($state.Asked | Where-Object { $_ -like '*.wim' }).Count -gt 0 }
$script:onImage = { param($state) @($state.Received | Where-Object { $_ -like '*.wim' }).Count -gt 0 }

# Une machine que WDS seul n'a pas su démarrer ne dit rien de NTLike.
function Confirm-Round([string] $Title, [hashtable] $Round, [string] $Otherwise = 'ECHEC', [switch] $Windows) {
    foreach ($machine in $both | Where-Object { $Round.ContainsKey($_.Name) }) {
        $state = $Round[$machine.Name]
        $last = 'dernier fichier demandé : {0}' -f $(if ($state.Asked.Count) { $state.Asked[$state.Asked.Count - 1] } else { 'aucun' })
        if ($null -ne $state.Seconds) { Add-Check "$Title, $($machine.Title)" 'OK' ("$($state.Seconds) s" + $(if ($Windows -and -not (& $script:onImage $state)) { ', image demandée mais pas encore reçue' })) }
        elseif ($Windows -and (-not $script:alone.ContainsKey($machine.Name) -or $null -eq $script:alone[$machine.Name].Seconds)) { Add-Check "$Title, $($machine.Title)" 'IGNORE' "WDS seul ne l'a pas démarrée non plus ; $last" }
        else { Add-Check "$Title, $($machine.Title)" $Otherwise $last }
    }
}

# --- Déroulement ---

try {
    New-Item -ItemType Directory -Force -Path $WorkDirectory, $pxe, $web, $ReportDirectory | Out-Null

    Invoke-Part 'Serveurs et machines' {
        if (-not (Get-WindowsFeature WDS).Installed) {
            if (-not (Install-WindowsFeature WDS -IncludeManagementTools).Success) { throw "le rôle WDS ne s'est pas installé" }
            $null = Invoke-Logged $wdsUtil @('/Initialize-Server', "/RemInst:$(Join-Path $WorkDirectory 'RemoteInstall')", '/Standalone')
        }
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:All')
        # Le DHCP est sur le même ordinateur : WDS lui laisse le port 67, et l'option 60 annonce WDS.
        Initialize-TestNetwork
        $script:remoteInstall = [string](Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP').RootFolder
        $script:journals = @(Get-WinEvent -ListLog 'Microsoft-Windows-Deployment-Services-Diagnostics/*' -ErrorAction SilentlyContinue | Where-Object { $_.IsEnabled -and "$($_.LogType)" -in 'Administrative', 'Operational' } | ForEach-Object LogName)
        Write-Host "  journaux : $($script:journals -join ', ')"
        Start-Witness
        New-Machines
        Confirm-Equal 'WDS prêt' 'Running' "$((Get-Service WDSServer).Status)"
        $script:ready = $true
        try {
            $null = Invoke-Logged 'pktmon.exe' @('filter', 'remove') -Quiet
            foreach ($number in 67, 4011) { $null = Invoke-Logged 'pktmon.exe' @('filter', 'add', "port$number", '-p', "$number") -Quiet }
            $null = Invoke-Logged 'pktmon.exe' @('start', '--capture', '--comp', 'nics', '--pkt-size', '0', '--file-name', $capture)
        }
        catch { Write-Host "Capture impossible : $($_.Exception.Message)" }
    }

    Invoke-Part 'WDS seul' {
        # Le premier programme d'un poste UEFI, wdsmgfw.efi : où Windows le garde, et s'il est dans WDS avant toute image de démarrage.
        foreach ($folder in "$env:SystemRoot\Boot\PXE", "$env:SystemRoot\Boot\PXE_EX", "$env:SystemRoot\System32\RemInst\boot\x64", (Join-Path $script:remoteInstall 'Boot\x64')) {
            Write-Host "  $folder : $(@(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', ')"
        }
        $file = Get-BootImage
        if (-not $file) { Add-Check 'Image de démarrage importée' 'IGNORE' 'aucun Windows RE, et aucune ISO donnée'; return }
        $script:bootImage = (Invoke-Logged $wdsUtil @('/Add-Image', "/ImageFile:$file", '/ImageType:Boot')) -eq 0
        Add-Check 'Image de démarrage importée' $(if ($script:bootImage) { 'OK' } else { 'ECHEC' }) ('{0:N0} Mo' -f ((Get-Item -LiteralPath $file).Length / 1MB))
        Show-BootStores
        Set-Wds @('/PxePromptPolicy', '/Known:NoPrompt', '/New:NoPrompt')
        $script:alone = Start-Round 'seul' $both 90 $script:onWindows -Then $script:onImage -Settle 20
        Confirm-Round 'Windows démarré par WDS seul' $script:alone 'IGNORE'
        Set-Wds @('/PxePromptPolicy', '/Known:OptIn', '/New:OptIn')
    } $script:ready

    Invoke-Part 'Fichiers de NTLike et réglage de WDS' {
        $script:ready = $false
        $lines = '#!ipxe', 'echo ESSAI NTLIKE ${platform} ${buildarch}', 'set vu platform=${platform}&arch=${buildarch}&version=${version:uristring}&serveur=${next-server}&proxy=${proxydhcp/next-server}&pxebs=${pxebs/next-server}',
            'set vu ${vu}&bcd=${proxydhcp/252:uristring}&programme=${filename:uristring}&mac=${netX/mac:hexraw}', "imgfetch --name temoin http://${address}:$WitnessPort/vu?`${vu} || echo temoin absent", 'prompt --timeout 600000 ||', ''
        [IO.File]::WriteAllText((Join-Path $web 'boot.ipxe'), ($lines -join "`n"), $script:Utf8)
        # Comme un serveur sans image de démarrage : le script de NTLike donne le premier programme des postes UEFI.
        $loader = Join-Path $script:remoteInstall 'Boot\x64\wdsmgfw.efi'
        $kept = Join-Path $WorkDirectory 'wdsmgfw.efi'
        if (Test-Path -LiteralPath $loader) { Move-Item -LiteralPath $loader -Destination $kept -Force }
        Publish-Menu 'script'
        if (Test-Path -LiteralPath $loader) { Add-Check 'wdsmgfw.efi donné à WDS' 'OK' ('{0:N0} octets' -f (Get-Item -LiteralPath $loader).Length) }
        else {
            Add-Check 'wdsmgfw.efi donné à WDS' 'IGNORE' "absent de $env:SystemRoot\Boot\PXE"
            if (Test-Path -LiteralPath $kept) { Copy-Item -LiteralPath $kept -Destination $loader }
        }
        foreach ($key in Get-ChildItem -LiteralPath $bootPrograms) { Write-Host ('  {0,-8} Default = {1}, N12 = {2}' -f $key.PSChildName, $key.GetValue('Default'), $key.GetValue('N12')) }
        $script:ready = $true
    } $script:ready

    Invoke-Part 'Menu de NTLike' {
        # Réglage d'origine : WDS demande une touche, avant ou après son premier programme.
        $first = Start-Round 'origine' $both 75 $script:onScript
        Confirm-Round 'Menu démarré sans rien presser, réglage d''origine' $first 'IGNORE'
        $late = @($both | Where-Object { $null -eq $first[$_.Name].Seconds })
        if ($late) { Confirm-Round 'Menu démarré en pressant la touche' (Start-Round 'touche' $late 90 $script:onScript -Press) }
        Set-Wds @('/PxePromptPolicy', '/Known:NoPrompt', '/New:NoPrompt')
        if ($late) { Confirm-Round 'Menu démarré sans touche, réglage « sans demander »' (Start-Round 'direct' $both 75 $script:onScript) }
    } $script:ready

    Invoke-Part 'Retour à Windows' {
        if (-not $script:bootImage) { Add-Check 'Windows démarré depuis le menu' 'IGNORE' 'aucune image de démarrage dans WDS'; return }
        Publish-Menu 'windows'
        $back = Start-Round 'windows' $both 120 $script:onWindows -Then $script:onImage -Settle 20
        Confirm-Round 'Windows démarré depuis le menu' $back -Windows
        if ($null -ne $back[$bios.Name].Seconds) { return }

        # WDS annonce à iPXE le BCD d'un poste x86. Essai avec celui du poste x64 reconnu, donné à iPXE par l'option 252 : copié sous un nom fixe, puis à sa place.
        $store = (Get-BootStore 'x86x64*.bcd')[0]
        Copy-Item -LiteralPath $store.FullName -Destination (Join-Path $script:remoteInstall 'Boot\NTLike\windows.bcd')
        $chain = 'chain tftp://${ntl-wds}/${ntl-program} || goto failed'
        $menu = [IO.File]::ReadAllText((Join-Path $script:remoteInstall 'default.ipxe'))
        if (-not $menu.Contains($chain)) { throw "le menu ne contient plus « $chain »" }
        foreach ($bcd in '\Boot\NTLike\windows.bcd', "\Tmp\$($store.Name)") {
            $options = foreach ($settings in 'proxydhcp', 'pxebs') { "isset `${$settings/next-server} && set $settings/252:string $bcd ||" }
            [IO.File]::WriteAllText((Join-Path $script:remoteInstall 'default.ipxe'), $menu.Replace($chain, (@($options) + $chain) -join "`n"), $script:Utf8)
            $try = Start-Round ('bcd-' + $bcd.Split('\')[1]) $bios 90 $script:onWindows -Then $script:onImage -Settle 20
            Confirm-Round "Windows démarré avec $bcd" $try 'IGNORE' -Windows
            if ($null -ne $try[$bios.Name].Seconds) { break }
        }
    } $script:ready

    Invoke-Part 'DHCP de Windows Server' {
        # WDS ne répond plus : il sert seulement les fichiers par TFTP, et le DHCP annonce le programme de chaque type de poste.
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:None', '/DhcpOption60:No')
        Publish-Menu 'script'
        Restart-Wds
        # L'iPXE de FOG a son script en BIOS. En UEFI, sans autoexec.ipxe, il suit le script que le DHCP annonce à iPXE.
        Get-ChildItem -LiteralPath $script:remoteInstall -Filter 'autoexec.ipxe' -Recurse | Remove-Item -Force
        $files = foreach ($kind in 'x64', 'x64uefi') { (Get-Item -LiteralPath (Join-Path $bootPrograms $kind)).GetValue('Default') }
        Write-Files @{ dhcpServers = 'windows'; subnet = $scope; biosBootFile = $files[0]; uefiX64BootFile = $files[1]; ipxeBootFile = "http://${address}:$Port/linux/essai/boot.ipxe" }
        $name = 'Set-NtlikePxeDhcp.ps1'
        Confirm-Equal "$name, premier passage" 0 (Invoke-ServerScript $name)
        $policies = @(Get-DhcpServerv4Policy -ScopeId $scope | Sort-Object Name | ForEach-Object Name) -join ', '
        Confirm-Equal "$name, second passage" 0 (Invoke-ServerScript $name)
        Confirm-Equal 'Stratégies du second passage' $policies (@(Get-DhcpServerv4Policy -ScopeId $scope | Sort-Object Name | ForEach-Object Name) -join ', ')
        Confirm-Round 'Script iPXE démarré par le DHCP de Windows Server' (Start-Round 'dhcp' $both 75 $script:onScript)
        Confirm-Equal "$name -Remove" 0 (Invoke-ServerScript $name @('-Remove'))
        Confirm-Equal 'Stratégies après le retrait' 0 @(Get-DhcpServerv4Policy -ScopeId $scope -ErrorAction SilentlyContinue).Count
    } $script:ready

    Invoke-Part 'Retrait' {
        Confirm-Equal 'Set-NtlikeWdsBoot.ps1 -Remove' 0 (Invoke-ServerScript 'Set-NtlikeWdsBoot.ps1' @('-Remove'))
        $values = @(foreach ($key in Get-ChildItem -LiteralPath $bootPrograms) { foreach ($value in 'Default', 'N12') { "$($key.PSChildName) $value = $($key.GetValue($value))" } })
        Confirm-None 'Programmes de Windows remis dans WDS' @($values | Where-Object { $_ -like '*NTLike*' }) $values.Count 'valeurs'
    } (Test-Path -LiteralPath (Join-Path $env:ProgramData 'NTLike\wds-boot.json'))
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Write-Section 'Remise en état'
    try {
        if (Test-Path -LiteralPath $capture) {
            $null = Invoke-Logged 'pktmon.exe' @('stop') -Quiet
            $null = Invoke-Logged 'pktmon.exe' @('etl2pcap', $capture, '--out', "$capture.pcapng") -Quiet
            if (Test-Path -LiteralPath "$capture.pcapng") {
                $memory = New-Object System.IO.MemoryStream
                $zip = New-Object System.IO.Compression.GZipStream $memory, ([IO.Compression.CompressionMode]::Compress), $true
                $bytes = [IO.File]::ReadAllBytes("$capture.pcapng")
                $zip.Write($bytes, 0, $bytes.Length)
                $zip.Dispose()
                $text = [Convert]::ToBase64String($memory.ToArray())
                Write-Host '##PAQUETS dhcp.pcapng.gz'
                for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
                Write-Host '##FIN'
            }
        }
    }
    catch { Write-Host "Capture non relue : $($_.Exception.Message)" }
    try {
        Remove-Machines
        if ($script:listener) { $script:listener.Stop() }
        Remove-NetFirewallRule -Name 'essai-temoin' -ErrorAction SilentlyContinue
        if (Test-Path -LiteralPath (Join-Path $env:ProgramData 'NTLike\wds-boot.json')) { $null = Invoke-ServerScript 'Set-NtlikeWdsBoot.ps1' @('-Remove') }
    }
    catch { Write-Host "Remise en état interrompue : $($_.Exception.Message)" }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds-postes'))
