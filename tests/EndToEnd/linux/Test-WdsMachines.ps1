<#
.SYNOPSIS
  Démarre par le réseau de vraies machines Hyper-V, une BIOS et une UEFI, sur un vrai serveur Windows : une ligne par contrôle.
.DESCRIPTION
  DHCP et WDS sont sur cet ordinateur, et les machines sur un commutateur interne. iPXE prend la place des deux premiers programmes que
  WDS annonce, sans toucher à son registre ; puis il rend la machine à Windows, par ces programmes et par wimboot. Ce que chaque machine
  demande vient du journal de WDS et d'un témoin web, qui sert aussi des fichiers. Quinze minutes.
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
    [int] $WitnessPort = 8098
)
$tests = Split-Path -Parent $PSScriptRoot
. (Join-Path $tests 'Common.ps1')
. (Join-Path $tests 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath

$wdsUtil = Join-Path $env:SystemRoot 'System32\wdsutil.exe'
$windowsShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$bootPrograms = $providers + '\WDSPXE\Providers\BINLSVC\BootPrograms'
$address = $script:NetworkGateway
$scope = '192.168.77.0'
$alias = "vEthernet ($script:NetworkName)"
$pxe = Join-Path $WorkDirectory 'PXE'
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
$script:served = [hashtable]::Synchronized(@{})
$script:missing = @()
$script:ready = $false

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

# Programmes iPXE que NTLike réunit pour WDS.
function Get-IpxePrograms {
    $preset = Join-Path $WorkDirectory 'essai.ntlike.json'
    $options = @{ enabled = $true; serverAddress = $address; dhcpServers = 'wds'; wds = @{ menuSeconds = 3 }; linux = @{ enabled = $true; url = "http://${address}/essai" } }
    [IO.File]::WriteAllText($preset, (ConvertTo-Json @{ schemaVersion = 1; name = 'Essai-Postes'; system = 'linux'; deployment = @{ pxe = $options } } -Depth 6), $script:Utf8)
    $code = Invoke-Logged $Program @('pxe', 'files', $preset, '-o', (Join-Path $pxe 'ipxe'), '--yes')
    if ($code -ne 0) { throw "ntlike pxe files : code $code" }
}

# iPXE prend le nom des deux programmes que WDS annonce d'abord ; les originaux restent lisibles à côté. Le shim d'iPXE, sous un autre nom
# que le sien, cherche ipxe.efi dans son dossier.
$script:places = @(
    @{ Name = 'x86\wdsnbp.com'; File = 'undionly.kkpxe' }
    @{ Name = 'x64\wdsmgfw.efi'; File = 'secureboot\snponly-shimx64.efi' }
    @{ Name = 'x64\ipxe.efi'; File = 'secureboot\snponly.efi' }
)
function Set-FirstPrograms {
    foreach ($place in $script:places) {
        $target = Join-Path $script:remoteInstall "Boot\$($place.Name)"
        $kept = Join-Path $script:remoteInstall "Boot\NTLike\wds\$($place.Name)"
        $own = Join-Path $pxe "ipxe\$($place.File)"
        if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $own).Hash) {
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $kept) | Out-Null
            Copy-Item -LiteralPath $target -Destination $kept -Force
        }
        try { Copy-Item -LiteralPath $own -Destination $target -Force }
        catch {
            Write-Host "  $target n'est remplacé qu'après l'arrêt de WDS : $($_.Exception.Message)"
            Stop-Service -Name WDSServer -Force
            Copy-Item -LiteralPath $own -Destination $target -Force
            Start-Service -Name WDSServer
        }
    }
}

# Dit, pour chaque place, si iPXE y est encore.
function Show-FirstPrograms([string] $When) {
    foreach ($place in $script:places) {
        $target = Join-Path $script:remoteInstall "Boot\$($place.Name)"
        $own = Join-Path $pxe "ipxe\$($place.File)"
        $there = (Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -eq (Get-FileHash -LiteralPath $own).Hash
        Add-Check "$When, $($place.Name)" $(if ($there) { 'OK' } else { 'IGNORE' }) $(if ($there) { 'iPXE y est encore' } elseif (Test-Path -LiteralPath $target) { 'remplacé : {0:N0} octets' -f (Get-Item -LiteralPath $target).Length } else { 'disparu' })
    }
}

# Événements écrits par WDS depuis un instant : lequel peut lancer une tâche planifiée.
function Show-WdsEvents([datetime] $Since) {
    foreach ($entry in @(Get-WinEvent -FilterHashtable @{ LogName = 'Application', 'System'; StartTime = $Since } -ErrorAction SilentlyContinue | Where-Object { $_.ProviderName -match 'WDS|BINL|Deployment' } | Sort-Object TimeCreated, RecordId)) {
        Write-Host ('  {0:HH:mm:ss} {1} {2} {3} : {4}' -f $entry.TimeCreated, $entry.LogName, $entry.ProviderName, $entry.Id, (("$($entry.Message)" -replace '\s+', ' ')))
    }
}

# Script qu'iPXE lit à la racine : il appelle le témoin, puis fait ce que l'essai demande.
function Publish-Script([string] $Task) {
    $lines = @(
        '#!ipxe'
        'ifconf -c dhcp netX || ifconf -c dhcp || goto perdu'
        'set wds ${next-server}'
        'isset ${proxydhcp/next-server} && set wds ${proxydhcp/next-server} ||'
        'isset ${pxebs/next-server} && set wds ${pxebs/next-server} ||'
        "set web http://${address}:$WitnessPort"
        'set qui mac=${netX/mac:hexraw}'
        'set vu platform=${platform}&arch=${buildarch}&version=${version:uristring}&serveur=${next-server}&proxy=${proxydhcp/next-server}&pxebs=${pxebs/next-server}'
        'set vu ${vu}&bcd=${proxydhcp/252:uristring}&programme=${filename:uristring}&ici=${cwduri:uristring}'
        'imgfetch --name temoin ${web}/vu?${vu}&${qui} || echo temoin absent'
        'imgfree temoin ||'
        "goto $Task"
        ':mesure'
        'imgfetch --name petit tftp://${wds}/Boot/NTLike/petit.txt && imgfetch --name temoin ${web}/barre?lu=oui&${qui} || imgfetch --name temoin ${web}/barre?lu=non&erreur=${errno}&${qui} ||'
        'imgfetch --name mesure tftp://${wds}/Boot\NTLike\mesure.bin && imgfetch --name temoin ${web}/mesure?par=tftp&${qui} || imgfetch --name temoin ${web}/mesure?par=tftp&erreur=${errno}&${qui} ||'
        'imgfree mesure ||'
        'imgfetch --name mesure ${web}/fichiers/mesure.bin?${qui} && imgfetch --name temoin ${web}/mesure?par=http&${qui} || imgfetch --name temoin ${web}/mesure?par=http&erreur=${errno}&${qui} ||'
        'goto attente'
        ':originaux'
        'iseq ${platform} pcbios && set nom x86\wdsnbp.com || set nom x64\wdsmgfw.efi'
        'set netX/next-server ${wds}'
        'set netX/filename boot\${nom}'
        'isset ${proxydhcp/next-server} && set proxydhcp/filename boot\${nom} ||'
        'isset ${pxebs/next-server} && set pxebs/filename boot\${nom} ||'
        'chain tftp://${wds}/Boot\NTLike\wds\${nom} || imgfetch --name temoin ${web}/retour?erreur=${errno}&${qui} ||'
        'goto attente'
        ':wimboot'
        'kernel ${web}/fichiers/wimboot?${qui} || goto rate'
        'initrd --name winpeshl.ini ${web}/fichiers/winpeshl.ini?${qui} winpeshl.ini || goto rate'
        'initrd --name essai.cmd ${web}/fichiers/essai.cmd?${qui} essai.cmd || goto rate'
        'initrd --name boot.wim ${web}/fichiers/boot.wim?${qui} boot.wim || goto rate'
        $(foreach ($name in $script:missing) { "initrd --name $name `${web}/fichiers/${name}?`${qui} $name || goto rate" })
        'boot || goto rate'
        ':rate'
        'imgfetch --name temoin ${web}/retour?erreur=${errno}&${qui} ||'
        ':attente'
        'prompt --timeout 600000 ||'
        ':perdu'
        'prompt --timeout 600000 ||'
        ''
    )
    foreach ($name in 'autoexec.ipxe', 'default.ipxe') { [IO.File]::WriteAllText((Join-Path $script:remoteInstall $name), ($lines -join "`n"), $script:Utf8) }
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

# Répond à tout, sert les fichiers de « $served » et garde qui a demandé quoi ; dans des fils, pour répondre pendant que l'essai attend et aux deux machines à la fois.
function Start-Witness {
    $script:listener = New-Object System.Net.HttpListener
    $script:listener.Prefixes.Add("http://+:$WitnessPort/")
    $script:listener.Start()
    New-NetFirewallRule -Name 'essai-temoin' -DisplayName 'Essai : témoin' -Direction Inbound -Protocol TCP -LocalPort $WitnessPort -Action Allow | Out-Null
    $answer = {
        param($listener, $seen, $served)
        while ($listener.IsListening) {
            try { $context = $listener.GetContext() } catch { break }
            $url = [Uri]::UnescapeDataString($context.Request.RawUrl)
            $seen.Enqueue($url)
            try {
                $file = $served[$context.Request.Url.AbsolutePath -replace '^/fichiers/']
                if (-not $file) { $context.Response.Close([Text.Encoding]::ASCII.GetBytes("vu`n"), $true); continue }
                $stream = [IO.File]::Open($file, 'Open', 'Read', 'ReadWrite, Delete')
                try { $context.Response.ContentLength64 = $stream.Length; $stream.CopyTo($context.Response.OutputStream, 1MB) }
                finally { $stream.Dispose() }
                $context.Response.Close()
                $seen.Enqueue("$url&fini=oui")
            }
            catch { $seen.Enqueue("$url&coupe=$($_.Exception.Message)") }
        }
    }
    foreach ($thread in 1..4) { $null = Start-ThreadJob -ThrottleLimit 8 -ArgumentList $script:listener, $script:seen, $script:served -ScriptBlock $answer }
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
        New-VM -Name $machine.Name -Generation $machine.Generation -MemoryStartupBytes 4GB -NoVHD -Path $WorkDirectory | Out-Null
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
            Seconds = $null; Machine = $machine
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
    foreach ($lease in @(Get-DhcpServerv4Lease -ScopeId $scope -ErrorAction SilentlyContinue)) { Write-Host "  bail $($lease.IPAddress) $($lease.ClientId) $($lease.HostName)" }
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
# Le chargeur de Windows a trouvé son BCD et demande l'image de démarrage.
$script:onWindows = { param($state) @($state.Asked | Where-Object { $_ -like '*.wim' }).Count -gt 0 }
# L'image est arrivée en entier par le web ; Windows PE a ensuite demandé une adresse sous son propre nom.
$script:onSent = { param($state) @($state.Web | Where-Object { $_ -like '*boot.wim*fini=oui' }).Count -gt 0 }
$script:onWinPe = { param($state) @(Get-DhcpServerv4Lease -ScopeId $scope -ErrorAction SilentlyContinue | Where-Object { ("$($_.ClientId)" -replace '-') -eq $state.Machine.Mac -and $_.HostName }).Count -gt 0 }
$script:onMeasure = { param($state) @($state.Web | Where-Object { $_ -like '/mesure*' }).Count -ge 2 }

function Confirm-Round([string] $Title, [hashtable] $Round, [string] $Otherwise = 'ECHEC') {
    foreach ($machine in $both | Where-Object { $Round.ContainsKey($_.Name) }) {
        $state = $Round[$machine.Name]
        if ($null -ne $state.Seconds) { Add-Check "$Title, $($machine.Title)" 'OK' "$($state.Seconds) s" }
        else { Add-Check "$Title, $($machine.Title)" $Otherwise ('dernier fichier demandé : {0}' -f $(if ($state.Asked.Count) { $state.Asked[$state.Asked.Count - 1] } else { 'aucun' })) }
    }
}

# --- Déroulement ---

try {
    New-Item -ItemType Directory -Force -Path $WorkDirectory, $pxe, $ReportDirectory | Out-Null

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

    Invoke-Part 'Image de démarrage' {
        foreach ($name in 'x86', 'x64', 'arm64') {
            foreach ($folder in "$env:SystemRoot\System32\RemInst\boot\$name", (Join-Path $script:remoteInstall "Boot\$name")) {
                Write-Host "  $folder : $(@(Get-ChildItem -LiteralPath $folder -File -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', ')"
            }
        }
        $script:ready = $false
        $file = Get-BootImage
        if (-not $file) { throw 'aucun Windows RE, et aucune ISO donnée' }
        $code = Invoke-Logged $wdsUtil @('/Add-Image', "/ImageFile:$file", '/ImageType:Boot')
        Confirm-Equal 'Image de démarrage importée' 0 $code
        $images = @(Get-WdsBootImage)
        Write-Host (($images | Format-List * | Out-String -Width 220).Trim())
        $stored = (Get-ChildItem -LiteralPath (Join-Path $script:remoteInstall 'Boot\x64\Images') -Filter '*.wim')[0].FullName
        $inside = @(Get-WindowsImageContent -ImagePath $stored -Index 1 | Where-Object { $_ -match '(?i)^\\Windows\\Boot\\(DVD|PXE|EFI|EFI_EX)\\|\\System32\\(wpe[a-z]+|winpeshl|curl|startnet)\.|^\\sources\\' } | Where-Object { $_ -notmatch '\.mui$|\\$' })
        Write-Host "  $stored contient :"
        foreach ($name in $inside) { Write-Host "    $name" }
        $script:served['boot.wim'] = $stored
        # wimboot prend ces fichiers dans l'image ; ceux qui y manquent viennent du serveur.
        $own = @{ 'BCD' = "$env:SystemRoot\Boot\DVD\PCAT\BCD"; 'boot.sdi' = "$env:SystemRoot\Boot\DVD\PCAT\boot.sdi"; 'bootmgr.exe' = (Join-Path $script:remoteInstall 'Boot\x64\bootmgr.exe'); 'bootmgfw.efi' = (Join-Path $script:remoteInstall 'Boot\x64\bootmgfw.efi') }
        $wanted = @{ 'BCD' = '\Windows\Boot\DVD\EFI\BCD', '\Windows\Boot\DVD\PCAT\BCD'; 'boot.sdi' = '\Windows\Boot\DVD\EFI\boot.sdi', '\Windows\Boot\DVD\PCAT\boot.sdi'; 'bootmgr.exe' = '\Windows\Boot\PXE\bootmgr.exe'; 'bootmgfw.efi' = '\Windows\Boot\EFI\bootmgfw.efi' }
        foreach ($name in $wanted.Keys) {
            Write-Host "  ${name} : $($own[$name]) $(if (Test-Path -LiteralPath $own[$name]) { 'présent sur le serveur' } else { 'absent du serveur' })"
            if (@($wanted[$name] | Where-Object { $inside -notcontains $_ }).Count -eq 0) { continue }
            if (Test-Path -LiteralPath $own[$name]) { $script:missing += $name; $script:served[$name] = $own[$name] }
        }
        Write-Host "  donnés à wimboot par le serveur : $($script:missing -join ', ')"
        $script:ready = $true
    } $script:ready

    Invoke-Part 'iPXE à la place des programmes de WDS' {
        $script:ready = $false
        Get-IpxePrograms
        $wimboot = Join-Path $WorkDirectory 'wimboot'
        Save-Download 'https://github.com/ipxe/wimboot/releases/latest/download/wimboot' $wimboot
        Write-Host ('  wimboot : {0:N0} octets, {1}' -f (Get-Item -LiteralPath $wimboot).Length, (Get-FileHash -LiteralPath $wimboot).Hash)
        $script:served['wimboot'] = $wimboot
        # Windows PE prend une adresse et montre ce qu'il sait de son démarrage.
        $start = Join-Path $WorkDirectory 'winpeshl.ini'
        [IO.File]::WriteAllText($start, "[LaunchApps]`r`n%SYSTEMROOT%\System32\cmd.exe, `"/k %SYSTEMROOT%\System32\essai.cmd`"`r`n", [Text.Encoding]::ASCII)
        $batch = Join-Path $WorkDirectory 'essai.cmd'
        [IO.File]::WriteAllText($batch, (@('@echo off', 'echo ESSAI NTLIKE', 'wpeinit', 'wpeutil InitializeNetwork', 'ipconfig | find "IPv4"', 'reg query HKLM\SYSTEM\CurrentControlSet\Control /v PEFirmwareType', 'reg query HKLM\SYSTEM\CurrentControlSet\Control /v SystemStartOptions', 'reg query HKLM\SYSTEM\CurrentControlSet\Control\PXE', 'echo FIN', '') -join "`r`n"), [Text.Encoding]::ASCII)
        $script:served['winpeshl.ini'] = $start
        $script:served['essai.cmd'] = $batch
        Set-FirstPrograms
        # Plus de 65 535 blocs d'iPXE : le compteur de TFTP repasse par zéro.
        $measure = Join-Path $script:remoteInstall 'Boot\NTLike\mesure.bin'
        $bytes = [byte[]]::new(100MB)
        [Random]::new(1).NextBytes($bytes)
        [IO.File]::WriteAllBytes($measure, $bytes)
        $script:served['mesure.bin'] = $measure
        [IO.File]::WriteAllText((Join-Path $script:remoteInstall 'Boot\NTLike\petit.txt'), 'petit')
        $key = $providers + '\WDSTFTP'
        $filter = @((Get-ItemProperty -LiteralPath $key).ReadFilter) + @('boot/*', '/boot/*') + @(foreach ($name in 'autoexec.ipxe', 'default.ipxe') { $name; "\$name"; "/$name" })
        Set-ItemProperty -LiteralPath $key -Name ReadFilter -Value ([string[]]$filter)
        Publish-Script 'mesure'
        Restart-Wds
        foreach ($name in Get-ChildItem -LiteralPath $bootPrograms) { Write-Host ('  {0,-8} Default = {1}, N12 = {2}' -f $name.PSChildName, $name.GetValue('Default'), $name.GetValue('N12')) }
        Show-FirstPrograms 'Après un redémarrage de WDS'
        $script:ready = $true
    } $script:ready

    Invoke-Part 'Menu sans touche' {
        # WDS demande une touche, comme à l'origine : son premier programme le fait, et iPXE a pris sa place.
        Confirm-Round 'iPXE démarré sans rien presser' (Start-Round 'places' $both 75 $script:onScript -Then $script:onMeasure -After 120)
    } $script:ready

    Invoke-Part 'Retour par les programmes de WDS' {
        Publish-Script 'originaux'
        Confirm-Round 'Image de Windows demandée' (Start-Round 'originaux' $both 100 $script:onWindows -Settle 12 -Press) 'IGNORE'
    } $script:ready

    Invoke-Part 'Retour par wimboot' {
        Publish-Script 'wimboot'
        $round = Start-Round 'wimboot' $both 240 $script:onSent -Then $script:onWinPe -After 150 -Settle 15
        Confirm-Round 'Image de Windows reçue' $round 'IGNORE'
        foreach ($machine in $both) { Add-Check "Windows PE démarré, $($machine.Title)" $(if (& $script:onWinPe $round[$machine.Name]) { 'OK' } else { 'IGNORE' }) }
    } $script:ready

    Invoke-Part 'Ce que WDS refait' {
        $since = Get-Date
        $null = Invoke-Logged $wdsUtil @('/Add-Image', "/ImageFile:$(Join-Path $WorkDirectory 'demarrage.wim')", '/ImageType:Boot', '/Name:Seconde', '/Filename:seconde.wim')
        Show-FirstPrograms 'Après une seconde image'
        Show-WdsEvents $since
        Set-FirstPrograms
        $since = Get-Date
        $null = Invoke-Logged $wdsUtil @('/Update-ServerFiles')
        Show-FirstPrograms 'Après /Update-ServerFiles'
        Show-WdsEvents $since
        Set-FirstPrograms
        $since = Get-Date
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/PxePromptPolicy', '/Known:NoPrompt', '/New:NoPrompt')
        Restart-Wds
        Start-Sleep -Seconds 10
        Show-FirstPrograms 'Après un réglage et un redémarrage'
        Show-WdsEvents $since
        Write-Host ((@(Get-WdsBootImage) | Format-List * | Out-String -Width 220).Trim())
    } $script:ready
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
    }
    catch { Write-Host "Remise en état interrompue : $($_.Exception.Message)" }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds-postes'))
