<#
.SYNOPSIS
  Démarre par le réseau de vraies machines Hyper-V, une BIOS et une UEFI, sur un vrai serveur WDS réglé par NTLike : une ligne par contrôle.
.DESCRIPTION
  DHCP et WDS sont sur cet ordinateur, et les machines sur un commutateur interne. Set-NtlikeWdsBoot.ps1 met iPXE en place avant qu'une image ne
  soit ajoutée à WDS ; sa tâche planifiée suit ensuite les images. Les machines démarrent sans touche le script de l'image Linux, puis Windows PE
  par le menu, avec et sans installation de Windows, puis ce même script annoncé par le DHCP, que Set-NtlikePxeDhcp.ps1 règle. Tout est ensuite
  retiré, et elles reviennent à WDS. Ce que chacune demande vient du journal de WDS et d'un témoin web, que Windows PE appelle aussi. Vingt minutes.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe à essayer.
.PARAMETER Image
  ISO de Windows, chemin ou adresse : son boot.wim sert d'image de démarrage si cet ordinateur n'a pas de Windows RE.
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

$system32 = Join-Path $env:SystemRoot 'System32'
$wdsUtil = Join-Path $system32 'wdsutil.exe'
$dism = Join-Path $system32 'dism.exe'
$windowsShell = Join-Path $system32 'WindowsPowerShell\v1.0\powershell.exe'
$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$address = $script:NetworkGateway
$scope = '192.168.77.0'
$alias = "vEthernet ($script:NetworkName)"
$name = 'Essai-Postes'
$pxe = Join-Path $WorkDirectory 'PXE'
$own = Join-Path $env:ProgramFiles 'NTLike\WDS'
$capture = Join-Path $WorkDirectory 'dhcp.etl'
$bios = [pscustomobject]@{ Name = 'ntlike-bios'; Title = 'BIOS'; Generation = 1; Mac = '024E544C1001' }
$uefi = [pscustomobject]@{ Name = 'ntlike-uefi'; Title = 'UEFI'; Generation = 2; Mac = '024E544C1002' }
$both = $bios, $uefi
# Programmes que WDS annonce d'abord, et ce que NTLike met à leur place. Le chargeur signé d'iPXE lit ipxe.efi à côté de lui.
$places = @(
    @{ Path = 'Boot\x86\wdsnbp.com'; File = 'undionly.kkpxe' }
    @{ Path = 'Boot\x64\wdsmgfw.efi'; File = 'secureboot\snponly-shimx64.efi' }
    @{ Path = 'Boot\x64\ipxe.efi'; File = 'secureboot\snponly.efi' }
)
$script:remoteInstall = ''
$script:addresses = @{}
$script:events = New-Object 'System.Collections.Generic.HashSet[string]'
$script:journals = @()
$script:screens = @{}
$script:seen = New-Object 'System.Collections.Concurrent.ConcurrentQueue[string]'
$script:listener = $null
$script:ready = $false

# --- Serveur ---

function Restart-Wds {
    foreach ($attempt in 1..24) { if ("$((Get-Service -Name WDSServer).Status)" -notlike '*Pending') { break }; Start-Sleep -Seconds 5 }
    Restart-Service -Name WDSServer -Force
}

# Écrit le preset, avec l'entrée du menu démarrée sans choix et d'autres options de PXE, et les fichiers que NTLike en tire.
function Write-Files([string] $Entry, [hashtable] $Other = @{}) {
    $preset = Join-Path $WorkDirectory 'essai.ntlike.json'
    $options = @{
        enabled = $true; serverAddress = $address; dhcpServers = 'wds'
        wds = @{ iis = $true; menuSeconds = 3; defaultEntry = $Entry }
        linux = @{ enabled = $true; url = "http://${address}:$Port/linux/essai" }
    }
    foreach ($option in $Other.Keys) { $options[$option] = $Other[$option] }
    [IO.File]::WriteAllText($preset, (ConvertTo-Json @{ schemaVersion = 1; name = $name; system = 'linux'; deployment = @{ pxe = $options } } -Depth 6), $script:Utf8)
    $code = Invoke-Logged $Program @('pxe', 'config', $preset, '-o', $pxe)
    if ($code -eq 0 -and -not (Test-Path -LiteralPath (Join-Path $pxe 'ipxe'))) { $code = Invoke-Logged $Program @('pxe', 'files', $preset, '-o', (Join-Path $pxe 'ipxe'), '--yes') }
    if ($code -ne 0) { throw "fichiers de NTLike : code $code" }
}

# Lance un script comme un administrateur : Windows PowerShell 5.1, avec ses propres modules ; par « -File », ou -Typed : tapé dans une console.
function Invoke-ServerScript([string[]] $Arguments = @(), [switch] $Typed, [string] $File = 'Set-NtlikeWdsBoot.ps1') {
    $how = if ($Typed) { @('-Command', "Set-Location -LiteralPath '$pxe'; .\$File $($Arguments -join ' '); exit `$LASTEXITCODE") } else { @('-File', (Join-Path $pxe $File)) + $Arguments }
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { Invoke-Logged $windowsShell (@('-NoProfile', '-ExecutionPolicy', 'Bypass') + $how) }
    finally { $env:PSModulePath = $modules }
}

function Get-Hash([string] $Path) { if (Test-Path -LiteralPath $Path) { (Get-FileHash -LiteralPath $Path).Hash } }

# Places qui n'ont pas le fichier de NTLike, ou avec -Windows celui que Windows garde pour WDS.
function Get-WrongPlace([switch] $Windows) {
    foreach ($place in $places) {
        $expected = if ($Windows) { Join-Path $system32 "RemInst\$($place.Path)" } else { Join-Path $pxe "ipxe\$($place.File)" }
        if ((Get-Hash (Join-Path $script:remoteInstall $place.Path)) -ne (Get-Hash $expected)) { $place.Path }
    }
}

# Menu des images de WDS qu'un poste UEFI lit.
function Get-Menu {
    $file = Join-Path $script:remoteInstall 'Boot\NTLike\windows.ipxe'
    if (Test-Path -LiteralPath $file) { [IO.File]::ReadAllText($file) } else { '' }
}

# Ce que le script et sa tâche ont laissé.
function Show-Product {
    foreach ($place in $places) {
        $file = Get-Item -LiteralPath (Join-Path $script:remoteInstall $place.Path) -ErrorAction SilentlyContinue
        Write-Host ('  {0,-24} {1}' -f $place.Path, $(if ($file) { '{0:N0} octets' -f $file.Length } else { 'absent' }))
    }
    foreach ($file in (Join-Path $script:remoteInstall 'Boot\NTLike\windows.ipxe'), (Join-Path $own 'journal.txt'), (Join-Path $own 'state.json')) {
        if (-not (Test-Path -LiteralPath $file)) { Write-Host "  $file : absent"; continue }
        Write-Host "  $file :"
        foreach ($line in [IO.File]::ReadAllLines($file)) { Write-Host "    $line" }
    }
    $task = Get-ScheduledTaskInfo -TaskName 'NTLike-WDS' -ErrorAction SilentlyContinue
    Write-Host $(if ($task) { "  tâche : dernier passage $($task.LastRunTime), code $($task.LastTaskResult), suivant $($task.NextRunTime)" } else { '  tâche : absente' })
}

# Événements écrits par WDS depuis un instant : lequel peut lancer la tâche.
function Show-WdsEvents([datetime] $Since) {
    foreach ($entry in @(Get-WinEvent -FilterHashtable @{ LogName = 'Application', 'System'; StartTime = $Since } -ErrorAction SilentlyContinue | Where-Object { $_.ProviderName -match 'WDS|BINL|Deployment' } | Sort-Object TimeCreated, RecordId)) {
        Write-Host ('  {0:HH:mm:ss} {1} {2} {3} : {4}' -f $entry.TimeCreated, $entry.LogName, $entry.ProviderName, $entry.Id, (("$($entry.Message)" -replace '\s+', ' ')))
    }
}

# Secondes écoulées jusqu'à ce que « $Until » soit vrai ; rien s'il ne l'est jamais, ou dès que « $While » ne l'est plus.
function Wait-Until([scriptblock] $Until, [int] $Seconds, [scriptblock] $While = { $true }) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.Elapsed.TotalSeconds -lt $Seconds) {
        # Un fichier peut être en train de changer.
        try { if (& $Until) { return [int] $watch.Elapsed.TotalSeconds } } catch { Write-Host "  $($_.Exception.Message)" }
        if (-not (& $While $watch.Elapsed.TotalSeconds)) { return }
        Start-Sleep -Seconds 2
    }
}

# Change les images de WDS, et attend que NTLike ait suivi : par l'événement de WDS, sinon par le passage que sa tâche fait chaque heure.
function Confirm-Followed([string] $Title, [scriptblock] $Change, [scriptblock] $Until) {
    $since = Get-Date
    & $Change
    $how = 'aussitôt'
    $seconds = Wait-Until $Until 120 {
        param($elapsed)
        $elapsed -lt 30 -or (Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'BINLSVC'; Id = 1305; StartTime = $since } -MaxEvents 1 -ErrorAction SilentlyContinue)
    }
    Show-WdsEvents $since
    if ($null -eq $seconds) {
        $how = 'au passage de chaque heure'
        Start-ScheduledTask -TaskName 'NTLike-WDS'
        $seconds = Wait-Until $Until 120
    }
    Add-Check $Title $(if ($null -ne $seconds) { 'OK' } else { 'ECHEC' }) $(if ($null -ne $seconds) { "$how, en $seconds s" } else { 'NTLike n''a pas suivi' })
    Show-Product
}

# --- Images de démarrage ---

# Le Windows RE de cet ordinateur, sinon le boot.wim de l'ISO donnée.
function Get-BootImage {
    $copy = Join-Path $WorkDirectory 'demarrage.wim'
    $state = (& reagentc.exe /info 2>&1) -join "`n"
    $files = @(Join-Path $system32 'Recovery\Winre.wim')
    if ($state -match '(?i)\\\\\?\\GLOBALROOT\\device\\harddisk\d+\\partition\d+\\Recovery\\WindowsRE') { $files = @($Matches[0] + '\winre.wim') + $files }
    foreach ($file in $files) {
        if (-not [IO.File]::Exists($file)) { Write-Host "  absent : $file"; continue }
        [IO.File]::Copy($file, $copy, $true)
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

# Ce que Windows PE fait une fois démarré : il dit au témoin par quelle commande et comment il l'a été.
$script:batch = @(
    '@echo off'
    'if defined ESSAI exit /b'
    'set ESSAI=1'
    'echo ESSAI NTLIKE'
    'wpeinit'
    'wpeutil InitializeNetwork'
    'set mac='
    'for /f "tokens=2 delims=:" %%m in (''ipconfig /all ^| find "Physical Address"'') do set mac=%%m'
    'set mac=%mac:-=%'
    'set mac=%mac: =%'
    'echo COMMANDE %CMDCMDLINE% > X:\essai.txt'
    'reg query HKLM\SYSTEM\CurrentControlSet\Control /v PEFirmwareType >> X:\essai.txt 2>&1'
    'reg query HKLM\SYSTEM\CurrentControlSet\Control /v SystemStartOptions >> X:\essai.txt 2>&1'
    'reg query HKLM\SYSTEM\CurrentControlSet\Control\PXE >> X:\essai.txt 2>&1'
    'type X:\Windows\System32\winpeshl.ini >> X:\essai.txt 2>&1'
    'type X:\essai.txt'
    "curl.exe --silent --show-error --retry 8 --retry-connrefused --retry-delay 3 --max-time 60 --data-binary @X:\essai.txt http://${address}:$WitnessPort/pe?mac=%mac%"
    'echo FIN'
    ''
) -join "`r`n"

# Bibliothèques qu'un programme demande à son départ.
function Get-Import([string] $File) {
    $reader = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($File))
    try {
        $read = { param([int] $Address, [int] $Count) $block = $reader.GetSectionData($Address); , [byte[]] @($block.GetContent(0, [Math]::Min($Count, $block.Length))) }
        for ($entry = $reader.PEHeaders.PEHeader.ImportTableDirectory.RelativeVirtualAddress; $entry; $entry += 20) {
            $name = [BitConverter]::ToInt32((& $read $entry 20), 12)
            if ($name -eq 0) { return }
            ([Text.Encoding]::ASCII.GetString((& $read $name 64)) -split "`0")[0]
        }
    }
    finally { $reader.Dispose() }
}

# Copie un programme de cet ordinateur dans une image, avec les bibliothèques qu'elle n'a pas.
function Copy-Program([string] $Name, [string] $Folder) {
    Copy-Item -LiteralPath (Join-Path $system32 $Name) -Destination $Folder -Force
    foreach ($library in @(Get-Import (Join-Path $system32 $Name))) {
        if ((Test-Path -LiteralPath (Join-Path $Folder $library)) -or -not (Test-Path -LiteralPath (Join-Path $system32 $library))) { continue }
        Write-Host "  $Name demande $library, absente de l'image"
        Copy-Program $library $Folder
    }
}

# Copie l'image de départ et y met ce témoin. « -Setup » : comme un support d'installation, elle ouvre sources\setup.exe, ici l'invite de commandes.
function New-BootImage([string] $Source, [string] $Target, [switch] $Setup) {
    $mount = Join-Path $WorkDirectory 'montage'
    $hive = 'HKLM\ESSAI-PE'
    New-Item -ItemType Directory -Force -Path $mount | Out-Null
    [IO.File]::Copy($Source, $Target, $true)
    $code = Invoke-Logged $dism @('/English', '/Mount-Image', "/ImageFile:$Target", '/Index:1', "/MountDir:$mount") -Quiet
    if ($code -ne 0) { throw "$Target non montée : code $code" }
    try {
        $inside = Join-Path $mount 'Windows\System32'
        Copy-Program 'curl.exe' $inside
        [IO.File]::WriteAllText((Join-Path $inside 'essai.cmd'), $script:batch, [Text.Encoding]::ASCII)
        $start = Join-Path $inside 'winpeshl.ini'
        if (Test-Path -LiteralPath $start) {
            $null = Invoke-Logged 'takeown.exe' @('/F', $start, '/A') -Quiet
            $null = Invoke-Logged 'icacls.exe' @($start, '/grant', '*S-1-5-32-544:F') -Quiet
            Remove-Item -LiteralPath $start -Force
        }
        if ($Setup) {
            $sources = Join-Path $mount 'sources'
            New-Item -ItemType Directory -Force -Path (Join-Path $sources 'en-US') | Out-Null
            Copy-Item -LiteralPath (Join-Path $inside 'cmd.exe') -Destination (Join-Path $sources 'setup.exe') -Force
            $texts = Join-Path $inside 'en-US\cmd.exe.mui'
            if (Test-Path -LiteralPath $texts) { Copy-Item -LiteralPath $texts -Destination (Join-Path $sources 'en-US\setup.exe.mui') -Force }
            $code = Invoke-Logged 'reg.exe' @('load', $hive, (Join-Path $inside 'config\SOFTWARE'))
            if ($code -eq 0) {
                $code = Invoke-Logged 'reg.exe' @('add', "$hive\Microsoft\Command Processor", '/v', 'AutoRun', '/t', 'REG_SZ', '/d', 'X:\Windows\System32\essai.cmd', '/f')
                $code += Invoke-Logged 'reg.exe' @('unload', $hive)
            }
        }
        else { [IO.File]::WriteAllText($start, "[LaunchApps]`r`n%SYSTEMROOT%\System32\cmd.exe, `"/k %SYSTEMROOT%\System32\essai.cmd`"`r`n", [Text.Encoding]::ASCII) }
        if ($code -eq 0) { $code = Invoke-Logged $dism @('/English', '/Commit-Image', "/MountDir:$mount") -Quiet }
    }
    finally { $null = Invoke-Logged $dism @('/English', '/Unmount-Image', "/MountDir:$mount", '/Discard') -Quiet }
    if ($code -ne 0) { throw "$Target non préparée : code $code" }
}

function Add-BootImage([string] $Title, [string] $File) {
    $code = Invoke-Logged $wdsUtil @('/Add-Image', "/ImageFile:$(Join-Path $WorkDirectory $File)", '/ImageType:Boot', "/Name:$Title", "/Filename:$File")
    if ($code -ne 0) { throw "image non ajoutée à WDS : code $code" }
}

# --- Témoin web ---

# Répond à tout et garde qui a demandé quoi ; dans des fils, pour répondre pendant que l'essai attend et aux deux machines à la fois.
function Start-Witness {
    $script:listener = New-Object System.Net.HttpListener
    $script:listener.Prefixes.Add("http://+:$WitnessPort/")
    $script:listener.Start()
    New-NetFirewallRule -Name 'essai-temoin' -DisplayName 'Essai : témoin' -Direction Inbound -Protocol TCP -LocalPort $WitnessPort -Action Allow | Out-Null
    $answer = {
        param($listener, $seen)
        while ($listener.IsListening) {
            try { $context = $listener.GetContext() } catch { break }
            try {
                $text = "$($context.Request.RemoteEndPoint.Address) $([Uri]::UnescapeDataString($context.Request.RawUrl))"
                if ($context.Request.HasEntityBody) { $text += "`n" + (New-Object IO.StreamReader ($context.Request.InputStream, [Text.Encoding]::ASCII)).ReadToEnd() }
                $seen.Enqueue($text)
                $context.Response.Close([Text.Encoding]::ASCII.GetBytes("vu`n"), $true)
            }
            catch { $seen.Enqueue("- coupé : $($_.Exception.Message)") }
        }
    }
    foreach ($thread in 1..4) { $null = Start-ThreadJob -ThrottleLimit 8 -ArgumentList $script:listener, $script:seen -ScriptBlock $answer }
}

# Le script de l'image Linux, que le menu enchaîne par défaut : il appelle le témoin.
function Write-Witness {
    $folder = Join-Path $pxe $name
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $lines = @(
        '#!ipxe'
        'set vu platform=${platform}&arch=${buildarch}&version=${version:uristring}&ici=${cwduri:uristring}'
        "imgfetch --name temoin http://${address}:$WitnessPort/vu?mac=`${netX/mac:hexraw}&`${vu} || echo temoin absent"
        'prompt --timeout 600000 ||'
        ''
    )
    [IO.File]::WriteAllText((Join-Path $folder 'boot.ipxe'), ($lines -join "`n"), $script:Utf8)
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
        $owner = $script:addresses[$Matches[1]]
        $file = $Matches[2]
        if (-not $owner -or -not $Round.ContainsKey($owner)) { Write-Host "  $time $($Matches[1]) : $file"; continue }
        if ($entry.Id -eq 4099) { $Round[$owner].Lines.Add("$time demande $file ($('{0:N0}' -f [long]$Matches[3]) octets)"); $Round[$owner].Asked.Add($file) }
        elseif ($entry.Id -eq 4100) { $Round[$owner].Lines.Add("$time reçu    $file") }
        else { $Round[$owner].Lines.Add("$time $text") }
    }
    $url = ''
    while ($script:seen.TryDequeue([ref] $url)) {
        $from, $url = $url -split ' ', 2
        $machine = $both | Where-Object { $url -match "mac=$($_.Mac)" }
        if (-not $machine) { $machine = $both | Where-Object Name -eq $script:addresses[$from] }
        if (-not $machine -or -not $Round.ContainsKey($machine.Name)) { Write-Host "  témoin : $url"; continue }
        foreach ($line in @($url -split '\r?\n' | Where-Object { $_.Trim() })) { $Round[$machine.Name].Lines.Add(('{0,4:N0} s témoin  {1}' -f $Watch.Elapsed.TotalSeconds, $line)) }
        $Round[$machine.Name].Web.Add($url)
    }
}

# Démarre des machines ensemble et suit leurs demandes jusqu'à ce que « $Until » soit vrai de chacune, ou que le temps soit écoulé.
function Start-Round([string] $Label, [object[]] $Machines, [int] $Seconds, [scriptblock] $Until) {
    Write-Host "--- $Label"
    Get-DhcpServerv4Lease -ScopeId $scope -ErrorAction SilentlyContinue | Remove-DhcpServerv4Lease -ErrorAction SilentlyContinue
    Get-NetNeighbor -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object State -ne 'Permanent' | Remove-NetNeighbor -Confirm:$false -ErrorAction SilentlyContinue
    $script:addresses = @{}
    $round = @{}
    foreach ($machine in $Machines) {
        $round[$machine.Name] = [pscustomobject]@{
            Seconds = $null; Machine = $machine
            Lines = [Collections.Generic.List[string]]::new(); Asked = [Collections.Generic.List[string]]::new(); Web = [Collections.Generic.List[string]]::new()
        }
    }
    $started = Get-Date
    $watch = [Diagnostics.Stopwatch]::StartNew()
    foreach ($machine in $Machines) { Start-VM -Name $machine.Name }
    $picture = 12
    while ($watch.Elapsed.TotalSeconds -lt $Seconds) {
        Start-Sleep -Milliseconds 800
        Read-Requests $round $started $watch
        foreach ($machine in $Machines) {
            $state = $round[$machine.Name]
            if ($null -eq $state.Seconds -and (& $Until $state)) { $state.Seconds = [int]$watch.Elapsed.TotalSeconds }
        }
        $waiting = @($Machines | Where-Object { $null -eq $round[$_.Name].Seconds })
        if ($waiting.Count -eq 0) { break }
        if ($watch.Elapsed.TotalSeconds -ge $picture) {
            foreach ($machine in $waiting) { Show-Screen $machine ('{0}-{1}-{2:000}' -f $Label, $machine.Title, $picture) }
            $picture += 20
        }
    }
    Start-Sleep -Seconds 2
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

# Le script que le menu enchaîne a tourné sur la machine : il a appelé le témoin.
$script:onScript = { param($state) @($state.Web | Where-Object { $_ -like '/vu*' }).Count -gt 0 }
# Le chargeur de Windows a trouvé son BCD et demande l'image de démarrage.
$script:onWindows = { param($state) @($state.Asked | Where-Object { $_ -like '*.wim' }).Count -gt 0 }
# Windows PE a démarré, et a appelé le témoin par le réseau.
$script:onWinPe = { param($state) @($state.Web | Where-Object { $_ -like '/pe*' }).Count -gt 0 }

function Confirm-Round([string] $Title, [hashtable] $Round) {
    foreach ($machine in $both | Where-Object { $Round.ContainsKey($_.Name) }) {
        $state = $Round[$machine.Name]
        if ($null -ne $state.Seconds) { Add-Check "$Title, $($machine.Title)" 'OK' "$($state.Seconds) s" }
        else { Add-Check "$Title, $($machine.Title)" 'ECHEC' ('dernier fichier demandé : {0}' -f $(if ($state.Asked.Count) { $state.Asked[$state.Asked.Count - 1] } else { 'aucun' })) }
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
        $script:remoteInstall = [string](Get-ItemProperty -LiteralPath "$providers\WDSTFTP").RootFolder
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

    Invoke-Part 'Images de démarrage' {
        $script:ready = $false
        $file = Get-BootImage
        if (-not $file) { throw 'aucun Windows RE, et aucune ISO donnée' }
        New-BootImage $file (Join-Path $WorkDirectory 'essai.wim')
        New-BootImage $file (Join-Path $WorkDirectory 'installation.wim') -Setup
        $script:ready = $true
    } $script:ready

    Invoke-Part 'Script de NTLike, avant toute image' {
        $script:ready = $false
        Write-Files 'script'
        Write-Witness
        Write-Host ([IO.File]::ReadAllText((Join-Path $pxe 'autoexec.ipxe')))
        $script:filter = @((Get-ItemProperty -LiteralPath "$providers\WDSTFTP").ReadFilter)
        Confirm-Equal 'Simulation (-WhatIf)' 0 (Invoke-ServerScript '-WhatIf')
        Confirm-Equal 'La simulation ne laisse rien' $false ((Test-Path -LiteralPath $own) -or (Get-Menu))
        Confirm-Equal 'Premier passage' 0 (Invoke-ServerScript)
        Confirm-None 'iPXE à la place des programmes de WDS' @(Get-WrongPlace) $places.Count 'places'
        Confirm-Equal 'Service WDS en marche' 'Running' "$((Get-Service WDSServer).Status)"
        Show-Product
        $script:ready = $true
    } $script:ready

    Invoke-Part 'Première image, ajoutée ensuite' {
        # WDS apporte alors le premier programme des postes UEFI, à la place d'iPXE.
        Confirm-Followed 'iPXE remis et image suivie' { Add-BootImage 'Essai' 'essai.wim' } { -not (Get-WrongPlace) -and (Get-Menu).Contains('/Images/essai.wim') }
    } $script:ready

    Invoke-Part 'Menu sans touche' {
        # WDS demande une touche, comme à l'origine : son premier programme le fait, et iPXE a pris sa place.
        Confirm-Round 'Script de l''image Linux' (Start-Round 'script' $both 75 $script:onScript)
        Set-VMFirmware -VMName $uefi.Name -EnableSecureBoot On -SecureBootTemplate 'MicrosoftUEFICertificateAuthority'
        try { Confirm-Round 'Script de l''image Linux, avec Secure Boot' (Start-Round 'secureboot' @($uefi) 60 $script:onScript) }
        finally { Set-VMFirmware -VMName $uefi.Name -EnableSecureBoot Off }
    } $script:ready

    Invoke-Part 'Windows par le menu' {
        Write-Files 'windows'
        Confirm-Equal 'Second passage, tapé dans une console' 0 (Invoke-ServerScript -Typed)
        # Ce que docs/wds.md conseille pour les postes BIOS.
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/PxePromptPolicy', '/Known:NoPrompt', '/New:NoPrompt')
        Restart-Wds
        $round = Start-Round 'windows' $both 300 $script:onWinPe
        Confirm-Round 'Windows PE démarré' $round
        Confirm-That 'Image lue par IIS, en UEFI' { -not (& $script:onWindows $round[$uefi.Name]) } 'aucune image demandée par TFTP'
    } $script:ready

    Invoke-Part 'Image d''installation' {
        Confirm-Followed 'Seconde image suivie' { Add-BootImage 'Installation' 'installation.wim' } { -not (Get-WrongPlace) -and (Get-Menu).Contains('/Images/installation.wim') }
        Confirm-Followed 'Image désactivée' { Disable-WdsBootImage -Architecture X64 -ImageName 'Essai' | Out-Null } { -not (Get-Menu).Contains('/Images/essai.wim') }
        # Seule image activée, elle démarre sans menu. NTLike donne à setup.exe les options que WDS donne lui-même en BIOS.
        $round = Start-Round 'installation' @($uefi) 300 $script:onWinPe
        Confirm-Round 'Image d''installation démarrée' $round
        $expected = "/wds /wdsdiscover /wdsserver:$address"
        Confirm-That 'Installation lancée avec l''adresse de WDS' { @($round[$uefi.Name].Web | Where-Object { $_ -match "COMMANDE .*setup\.exe`"? +`"?$([regex]::Escape($expected))" }).Count -gt 0 } $expected
    } $script:ready

    Invoke-Part 'Ce que WDS change ensuite' {
        $since = Get-Date
        $null = Invoke-Logged $wdsUtil @('/Update-ServerFiles')
        Start-Sleep -Seconds 20
        Show-WdsEvents $since
        Confirm-None 'iPXE en place après /Update-ServerFiles' @(Get-WrongPlace) $places.Count 'places'
        Confirm-Followed 'Image renommée' { Set-WdsBootImage -Architecture X64 -ImageName 'Installation' -NewImageName 'Installation de Windows' | Out-Null; Enable-WdsBootImage -Architecture X64 -ImageName 'Essai' | Out-Null } `
            { (Get-Menu).Contains(' Installation de Windows') }
        # Où WDS garde son image par défaut : aucune page de Microsoft ne le dit.
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/BootImage:Boot\x64\Images\installation.wim', '/Architecture:x64')
        $null = Invoke-Logged 'reg.exe' @('query', "$providers\WDSPXE\Providers\BINLSVC".Replace('HKLM:', 'HKLM'), '/s')
        Confirm-Followed 'Image retirée' { Remove-WdsBootImage -Architecture X64 -ImageName 'Essai' | Out-Null } { -not (Get-Menu).Contains('/Images/essai.wim') }
        Write-Host ((@(Get-WdsBootImage) | Format-List * | Out-String -Width 220).Trim())
    } $script:ready

    Invoke-Part 'DHCP de Windows Server' {
        $file = 'Set-NtlikePxeDhcp.ps1'
        Write-Files 'script'
        $null = Invoke-ServerScript
        # WDS ne répond plus : il sert seulement les fichiers par TFTP, et le DHCP annonce le programme de chaque type de poste.
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:None', '/DhcpOption60:No')
        Restart-Wds
        # L'iPXE de FOG a son script en BIOS. En UEFI, sans autoexec.ipxe, il suit le script que le DHCP annonce à iPXE.
        Remove-Item -LiteralPath (Join-Path $script:remoteInstall 'autoexec.ipxe') -Force
        Write-Files 'script' @{ dhcpServers = 'windows'; subnet = $scope; biosBootFile = $places[0].Path; uefiX64BootFile = $places[1].Path; ipxeBootFile = "http://${address}:$Port/linux/essai/boot.ipxe" }
        Confirm-Equal "$file, premier passage" 0 (Invoke-ServerScript -File $file)
        $policies = @(Get-DhcpServerv4Policy -ScopeId $scope | Sort-Object Name | ForEach-Object Name) -join ', '
        Confirm-Equal "$file, second passage" 0 (Invoke-ServerScript -File $file)
        Confirm-Equal 'Stratégies du second passage' $policies (@(Get-DhcpServerv4Policy -ScopeId $scope | Sort-Object Name | ForEach-Object Name) -join ', ')
        Confirm-Round 'Script de l''image Linux, par le DHCP de Windows Server' (Start-Round 'dhcp' $both 75 $script:onScript)
        Confirm-Equal "$file -Remove" 0 (Invoke-ServerScript '-Remove' -File $file)
        Confirm-Equal 'Stratégies après le retrait' 0 @(Get-DhcpServerv4Policy -ScopeId $scope -ErrorAction SilentlyContinue).Count
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:All', '/DhcpOption60:Yes')
    } $script:ready

    Invoke-Part 'Retrait' {
        Confirm-Equal 'Retrait' 0 (Invoke-ServerScript '-Remove')
        Confirm-None 'Programmes de WDS remis' @(Get-WrongPlace -Windows) $places.Count 'places'
        $left = @(foreach ($path in 'Boot\NTLike', 'autoexec.ipxe', 'default.ipxe') { Join-Path $script:remoteInstall $path }) + $own
        Confirm-None 'Rien ne reste de NTLike' (@($left | Where-Object { Test-Path -LiteralPath $_ }) + @(Get-ScheduledTask -TaskName 'NTLike-WDS' -ErrorAction SilentlyContinue | ForEach-Object TaskName)) ($left.Count + 1) 'éléments'
        Confirm-Equal 'Fichiers lisibles par TFTP remis' ($script:filter -join ' ') (@((Get-ItemProperty -LiteralPath "$providers\WDSTFTP").ReadFilter) -join ' ')
        Confirm-Round 'WDS seul démarre Windows' (Start-Round 'retrait' $both 75 $script:onWindows)
    } $script:ready
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Write-Section 'Remise en état'
    try {
        if (Test-Path -LiteralPath $capture) {
            $null = Invoke-Logged 'pktmon.exe' @('stop') -Quiet
            # Les échanges DHCP n'aident qu'à comprendre un échec.
            if (@($script:Checks | Where-Object Etat -eq 'ECHEC').Count -gt 0) { $null = Invoke-Logged 'pktmon.exe' @('etl2pcap', $capture, '--out', "$capture.pcapng") -Quiet }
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
        if (Test-Path -LiteralPath $own) { $null = Invoke-ServerScript '-Remove' }
        Remove-Machines
        if ($script:listener) { $script:listener.Stop() }
        Remove-NetFirewallRule -Name 'essai-temoin' -ErrorAction SilentlyContinue
    }
    catch { Write-Host "Remise en état interrompue : $($_.Exception.Message)" }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds-postes'))
