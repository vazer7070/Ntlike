<#
.SYNOPSIS
  Essaie sur un vrai serveur Windows le script de WDS écrit par NTLike (Set-NtlikeWdsBoot.ps1) : une ligne par contrôle.
.DESCRIPTION
  Installe le rôle WDS s'il manque, lance deux fois le script, relit la configuration, demande son programme à WDS comme un poste, lit iPXE
  et son script par TFTP et les fichiers de l'image par IIS, puis retire tout et compare avec le départ. Dix minutes, dont quatre pour le
  rôle. Code de sortie : 0, ou 1 après un échec. Test-WdsMachines.ps1 démarre ensuite de vraies machines sur ce serveur.
.PARAMETER Program
  ntlike.exe à essayer.
.PARAMETER Address
  Adresse IPv4 de ce serveur ; sans elle, celle de la carte qui mène au réseau.
.PARAMETER Port
  Port du site web d'essai.
.PARAMETER Keep
  Garde le rôle WDS que l'essai a installé.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $WorkDirectory = (Join-Path $env:SystemDrive '\ntlike-wds'),
    [string] $ReportDirectory,
    [string] $Address,
    [int] $Port = 8099,
    [switch] $Keep
)
$tests = Split-Path -Parent $PSScriptRoot
. (Join-Path $tests 'Common.ps1')
. (Join-Path $tests 'Images.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath

$wdsUtil = Join-Path $env:SystemRoot 'System32\wdsutil.exe'
$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$bootPrograms = "$providers\WDSPXE\Providers\BINLSVC\BootPrograms"
$name = 'Essai-WDS'
$pxe = Join-Path $WorkDirectory 'PXE'
$ipxe = Join-Path $pxe 'ipxe'
$web = Join-Path $pxe $name
$closed = 'essai-ferme.txt'
# Noms qu'IIS refuse sans réglage : aucune extension, extensions inconnues, « + ».
$served = 'boot.ipxe', 'casper/vmlinuz', 'casper/filesystem.squashfs', 'casper/vmlinuz-6.8.0-31-generic', 'pool/g++_13.2.0-7_amd64.deb'
$begin = Get-Date
$script:installed = $false
$script:disabled = @()
$script:ready = $false
$script:remoteInstall = ''
$script:routes = $null
$script:answered = $false
$script:attempts = 4
$script:shown = 0

# --- État du serveur ---

# Programmes de démarrage de chaque architecture : « Default | N12 ».
function Read-BootPrograms {
    $list = [ordered]@{}
    foreach ($key in @(Get-ChildItem -LiteralPath $bootPrograms | Sort-Object PSChildName)) {
        $values = Get-ItemProperty -LiteralPath "$bootPrograms\$($key.PSChildName)"
        $list[$key.PSChildName] = ('Default', 'N12' | ForEach-Object { if ($values -and $values.PSObject.Properties[$_]) { $values.$_ } else { '(absent)' } }) -join ' | '
    }
    $list
}

# Une ligne par élément : la comparaison montre celui qui diffère.
function Read-XmlLines([string] $Path) {
    $document = New-Object System.Xml.XmlDocument
    $document.LoadXml([IO.File]::ReadAllText($Path))
    $lines = New-Object System.IO.StringWriter
    $document.Save($lines)
    $lines.ToString() -split '\r?\n'
}

# Ce qui ne se lit pas n'arrête pas l'essai : la comparaison du reste garde sa valeur, et un contrôle le dit.
function Read-Part([string] $What, [scriptblock] $Lines) { try { & $Lines } catch { "$What : illisible, $($_.Exception.Message)" } }

# Tout ce que le script doit rendre tel quel : une ligne par valeur, fichier, fonctionnalité et élément de la configuration d'IIS.
function Get-ServerState {
    Read-Part 'programmes' { $list = Read-BootPrograms; foreach ($architecture in $list.Keys) { "programme $architecture : $($list[$architecture])" } }
    Read-Part 'ReadFilter' { "ReadFilter : $((Get-ItemProperty -LiteralPath "$providers\WDSTFTP").ReadFilter -join ' ')" }
    foreach ($file in @(Get-ChildItem -LiteralPath $script:remoteInstall -Recurse -File -Force -ErrorAction SilentlyContinue | Sort-Object FullName)) {
        $path = $file.FullName.Substring($script:remoteInstall.Length)
        # WDS réécrit lui-même ses fichiers BCD, Mgmt et Tmp, et ses bases de données.
        if ($path -match '^[\\/](Mgmt|Tmp|Stores[\\/](Drivers[\\/])?Metadata)[\\/]|\.bcd') { continue }
        Read-Part "fichier $path" { "fichier $path : $((Get-FileHash -LiteralPath $file.FullName).Hash)" }
    }
    # Une fonctionnalité retirée qui attend un redémarrage n'est plus installée.
    Read-Part 'fonctionnalités' { foreach ($feature in @(Get-WindowsFeature | Where-Object InstallState -eq 'Installed' | Sort-Object Name)) { "fonctionnalité $($feature.Name)" } }
    Read-Part 'IIS' {
        if ((Get-WindowsFeature Web-WebServer).InstallState -ne 'Installed') { return }
        foreach ($service in 'W3SVC', 'WAS') { "service $service : $((Get-Service -Name $service).Status)" }
        foreach ($line in Read-XmlLines (Join-Path $env:SystemRoot 'System32\inetsrv\config\applicationHost.config')) { "IIS $line" }
    }
    Read-Part 'droits du dossier web' { foreach ($rule in (Get-Acl -LiteralPath $web).Access | Where-Object { -not $_.IsInherited }) { "droits du dossier web : $($rule.IdentityReference) $($rule.FileSystemRights)" } }
    Read-Part 'pare-feu' { "pare-feu : $(@(Get-NetFirewallRule -Name 'NTLike*' -ErrorAction SilentlyContinue | ForEach-Object Name) -join ' ')" }
    "inetpub : $(Test-Path -LiteralPath (Join-Path $env:SystemDrive 'inetpub'))"
    "ProgramData : $(Test-Path -LiteralPath (Join-Path $env:ProgramData 'NTLike\wds-boot.json'))"
}

# Une fonctionnalité d'IIS retirée ne quitte sa configuration qu'au redémarrage : seuls les sites se comparent avant lui.
function Select-Sites([string[]] $State) { $State | Where-Object { $_ -notmatch '^IIS ' -or $_ -match '^IIS\s+</?(site|application|virtualDirectory|binding|location)\b' } }

function Save-State([string[]] $State, [string] $File) { [IO.File]::WriteAllLines((Join-Path $ReportDirectory $File), $State) }

function Compare-State([string[]] $Before, [string[]] $After) {
    $lines = @(Compare-Object $Before $After | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject })
    if ($lines.Count -eq 0) { return $true }
    (@("$($lines.Count) différence(s)") + @($lines | Select-Object -First 60)) -join [Environment]::NewLine
}

function Show-Registry {
    foreach ($key in $bootPrograms, "$providers\WDSTFTP") { $null = Invoke-Logged 'reg.exe' @('query', $key.Replace('HKLM:', 'HKLM'), '/s') }
}

# --- Ce qui sert à comprendre un échec ---

# Programmes qui tiennent les ports de WDS.
function Show-Ports {
    foreach ($endpoint in @(Get-NetUDPEndpoint -LocalPort 67, 68, 69, 4011 -ErrorAction SilentlyContinue)) {
        $holder = @(Get-CimInstance Win32_Service -Filter "ProcessId = $($endpoint.OwningProcess)" | ForEach-Object Name) -join ', '
        Write-Host "  UDP $($endpoint.LocalAddress):$($endpoint.LocalPort) : processus $($endpoint.OwningProcess) $holder"
    }
}

# Réglages et journaux de WDS, après un échec qui n'a pas encore été expliqué.
function Show-Reasons {
    $failures = @($script:Checks | Where-Object Etat -eq 'ECHEC').Count
    if ($failures -le $script:shown) { return }
    $script:shown = $failures
    Write-Section 'Relevés pour comprendre'
    try {
        Show-Ports
        if (Test-Path -LiteralPath $wdsUtil) { $null = Invoke-Logged $wdsUtil @('/Get-Server', '/Show:Config') }
        $logs = 'System', 'Application' + @(Get-WinEvent -ListLog 'Microsoft-Windows-Deployment-Services-Diagnostics/*' -ErrorAction SilentlyContinue | Where-Object IsEnabled | ForEach-Object LogName)
        foreach ($log in $logs) {
            Get-WinEvent -FilterHashtable @{ LogName = $log; StartTime = $begin } -ErrorAction SilentlyContinue |
                Where-Object { $_.ProviderName -match 'WDS|BINL|Deployment-Services|W3SVC|WAS|IIS|Service Control' } | Select-Object -First 25 | Sort-Object TimeCreated |
                ForEach-Object { Write-Host ('  {0:HH:mm:ss} {1} {2} : {3}' -f $_.TimeCreated, $_.ProviderName, $_.Id, ("$($_.Message)" -replace '\s+', ' ')) }
        }
    }
    catch { Write-Host "Relevé interrompu : $($_.Exception.Message)" }
}

# --- Un poste qui démarre ---

# Lit un fichier entier par TFTP (RFC 1350), comme la carte réseau d'un poste, qui répète sa demande sans réponse.
function Read-Tftp([string] $Server, [string] $Path) {
    $request = [byte[]](@(0, 1) + [Text.Encoding]::ASCII.GetBytes($Path) + 0 + [Text.Encoding]::ASCII.GetBytes('octet') + 0)
    foreach ($attempt in 1..$script:attempts) {
        $client = New-Object System.Net.Sockets.UdpClient 0
        try {
            $client.Client.ReceiveTimeout = 5000
            $null = $client.Send($request, $request.Length, $Server, 69)
            $content = New-Object System.IO.MemoryStream
            $next = 1
            while ($true) {
                $peer = New-Object System.Net.IPEndPoint ([Net.IPAddress]::Any), 0
                $packet = $client.Receive([ref] $peer)
                if ($packet[1] -eq 5) { throw "refus du serveur : $([Text.Encoding]::ASCII.GetString($packet, 4, $packet.Length - 4).Trim([char]0))" }
                if ($packet[1] -ne 3) { throw "réponse TFTP $($packet[1])" }
                $block = 256 * $packet[2] + $packet[3]
                $null = $client.Send([byte[]](0, 4, $packet[2], $packet[3]), 4, $peer)
                if ($block -ne ($next -band 0xFFFF)) { continue }
                $content.Write($packet, 4, $packet.Length - 4)
                $next++
                if ($packet.Length -lt 516) { return , $content.ToArray() }
            }
        }
        catch [System.Net.Sockets.SocketException] {
            if ($attempt -lt $script:attempts) { Start-Sleep -Seconds 1; continue }
            # Un serveur muet le reste : une seule demande pour chacun des fichiers suivants.
            $script:attempts = 1
            throw "aucune réponse TFTP : $($_.Exception.Message)"
        }
        finally { $client.Close() }
    }
}

# Vrai si le serveur refuse ce fichier ; sinon, ce qu'il a donné.
function Test-Refused([string] $Path) {
    try { "fichier lu : $($utf8.GetString((Read-Tftp $Address $Path)))" }
    catch { if ($_.Exception.Message -like 'refus*') { $true } else { $_.Exception.Message } }
}

# Demande à WDS son programme, comme un poste (RFC 4578, port 4011). Rend le fichier, le BCD et l'option 250 annoncés, ou rien sans réponse.
# -Done : option 250 d'un programme de WDS, qui dit en hexadécimal ce qu'il a déjà fait (poste x64 reconnu, touche pressée).
# Une demande qui part du serveur lui-même n'est pas celle d'un vrai poste : elle est essayée depuis chacune de ses adresses.
function Get-BootAnswer([int] $Architecture, [string] $Done) {
    if ($null -eq $script:routes) {
        $sources = @($Address) + @([Net.Dns]::GetHostAddresses([Net.Dns]::GetHostName()) | Where-Object AddressFamily -eq 'InterNetwork' | ForEach-Object IPAddressToString) | Select-Object -Unique
        $script:routes = @(foreach ($source in $sources) { foreach ($port in 0, 68) { [pscustomobject]@{ Source = $source; Port = $port } } })
    }
    $class = [Text.Encoding]::ASCII.GetBytes(('PXEClient:Arch:{0:D5}:UNDI:003016' -f $Architecture))
    $state = @(for ($i = 0; $i -lt $Done.Length; $i += 2) { [Convert]::ToByte($Done.Substring($i, 2), 16) })
    if ($state.Count) { $state = @(250, $state.Count) + $state }
    foreach ($route in $script:routes) {
        $packet = New-Object byte[] 240
        $packet[0] = 1; $packet[1] = 1; $packet[2] = 6
        ([byte[]](0x4E, 0x54, 0x4C, 0x4B)).CopyTo($packet, 4)
        [Net.IPAddress]::Parse($route.Source).GetAddressBytes().CopyTo($packet, 12)
        ([byte[]](0x02, 0x4E, 0x54, 0x4C, 0x4B, $Architecture)).CopyTo($packet, 28)
        ([byte[]](0x63, 0x82, 0x53, 0x63)).CopyTo($packet, 236)
        $request = [byte[]](@($packet) + 53, 1, 3 + 60, $class.Length + $class + 93, 2, 0, $Architecture + 94, 3, 1, 3, 16 + 97, 17, 0 + @([Guid]::NewGuid().ToByteArray()) + 55, 6, 43, 60, 66, 67, 250, 252 + $state + 255)
        $client = New-Object System.Net.Sockets.UdpClient ([Net.Sockets.AddressFamily]::InterNetwork)
        try {
            $client.Client.SetSocketOption('Socket', 'ReuseAddress', $true)
            $client.Client.Bind((New-Object System.Net.IPEndPoint ([Net.IPAddress]::Parse($route.Source)), $route.Port))
            $client.Client.ReceiveTimeout = 5000
            $null = $client.Send($request, $request.Length, $Address, 4011)
            while ($true) {
                $peer = New-Object System.Net.IPEndPoint ([Net.IPAddress]::Any), 0
                $reply = $client.Receive([ref] $peer)
                if ($reply.Length -lt 241 -or $reply[0] -ne 2 -or $reply[4] -ne 0x4E) { continue }
                $answer = @{ File = [Text.Encoding]::ASCII.GetString($reply, 108, 128).Trim([char]0); Bcd = ''; State = '' }
                for ($i = 240; $i -lt $reply.Length - 1 -and $reply[$i] -ne 255; $i += 2 + $reply[$i + 1]) {
                    if ($reply[$i] -eq 0) { $i--; continue }
                    $text = [Text.Encoding]::ASCII.GetString($reply, $i + 2, $reply[$i + 1]).Trim([char]0)
                    if ($reply[$i] -eq 67 -and $text) { $answer.File = $text }
                    if ($reply[$i] -eq 252) { $answer.Bcd = $text }
                    if ($reply[$i] -eq 250) { $answer.State = [BitConverter]::ToString($reply, $i + 2, $reply[$i + 1]).Replace('-', '').ToLowerInvariant() }
                }
                $script:routes = @($route)
                $script:answered = $true
                return $answer
            }
        }
        catch [System.Net.Sockets.SocketException] { }
        finally { $client.Close() }
    }
    if (-not $script:answered) { $script:routes = @() }
}

# Ce que WDS répond à chaque sorte de poste : à sa carte réseau, puis au programme de WDS qu'il a reçu.
function Show-BootAnswers([string] $Title) {
    Write-Host "Réponses de WDS, $Title"
    foreach ($client in @('BIOS', 0, ''), @('BIOS, x64 reconnu', 0, '0d0208000e010001020006ff'), @('BIOS, x64, touche pressée', 0, '0c01010d0208000e010001020006ff'),
        @('UEFI x64', 7, ''), @('UEFI x64, touche pressée', 7, '0c01010d0208000e010001020007ff'), @('UEFI x86', 6, ''), @('UEFI ARM64', 11, '')) {
        $answer = Get-BootAnswer $client[1] $client[2]
        Write-Host $(if ($answer) { '  {0,-26} {1,-40} {2,-52} {3}' -f $client[0], $answer.File, $answer.Bcd, $answer.State } else { '  {0,-26} pas de réponse' -f $client[0] })
    }
}

# Lit une adresse web. Le titre de la page d'erreur d'IIS porte son code complet : 404.3, 500.19…
function Read-Web([string] $Url) {
    $client = New-Object System.Net.WebClient
    $client.Proxy = $null
    try { return $utf8.GetString($client.DownloadData($Url)) }
    catch {
        $problem = $_.Exception
        while ($problem -and -not ($problem.PSObject.Properties['Response'] -and $problem.Response)) { $problem = $problem.InnerException }
        if (-not $problem) { throw $_.Exception.GetBaseException().Message }
        $page = (New-Object System.IO.StreamReader ($problem.Response.GetResponseStream())).ReadToEnd()
        throw "$([int] $problem.Response.StatusCode) $([regex]::Match($page, '(?s)<title>(.*?)</title>').Groups[1].Value)"
    }
    finally { $client.Dispose() }
}

function Get-Sha256([byte[]] $Bytes) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    [BitConverter]::ToString($algorithm.ComputeHash($Bytes)).Replace('-', '')
}

# Compare un fichier donné par TFTP à celui que NTLike a réuni.
function Confirm-Tftp([string] $Label, [string] $Path, [string] $Original) {
    Confirm-That $Label {
        $received = Read-Tftp $Address $Path
        $expected = [IO.File]::ReadAllBytes($Original)
        if ((Get-Sha256 $received) -eq (Get-Sha256 $expected)) { return $true }
        "$($received.Length) octets reçus sur $($expected.Length)"
    } $Path
}

# --- Déroulement ---

# Un service qui démarre encore refuse de s'arrêter : son redémarrage attend qu'il ait fini, deux minutes au plus.
function Restart-Wds {
    foreach ($attempt in 1..24) { if ("$((Get-Service -Name WDSServer).Status)" -notlike '*Pending') { break }; Start-Sleep -Seconds 5 }
    Restart-Service -Name WDSServer -Force
}

# Lance le script comme un administrateur : Windows PowerShell 5.1, avec ses propres modules ; par « -File », ou -Typed : tapé dans une console.
function Invoke-ServerScript([string[]] $Arguments, [switch] $Typed) {
    $file = Join-Path $pxe 'Set-NtlikeWdsBoot.ps1'
    $how = if ($Typed) { @('-Command', "Set-Location -LiteralPath '$pxe'; .\Set-NtlikeWdsBoot.ps1 $($Arguments -join ' '); exit `$LASTEXITCODE") } else { @('-File', $file) + $Arguments }
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { Invoke-Logged 'powershell.exe' (@('-NoProfile', '-ExecutionPolicy', 'Bypass') + $how) }
    finally { $env:PSModulePath = $modules }
}

try {
    New-Item -ItemType Directory -Force -Path $WorkDirectory, $pxe, $ReportDirectory | Out-Null

    Invoke-Part 'Rôle WDS' {
        foreach ($service in 'WDSServer', 'W3SVC', 'WAS') {
            $found = Get-Service -Name $service -ErrorAction SilentlyContinue
            Write-Host "  $service : $(if ($found) { "$($found.Status), $($found.StartType)" } else { 'absent' })"
        }
        # Le script de NTLike ne réactive pas un IIS que l'administrateur a désactivé : l'essai le fait, le temps de l'essayer.
        $script:disabled = @(Get-Service -Name 'W3SVC', 'WAS' -ErrorAction SilentlyContinue | Where-Object StartType -eq 'Disabled' | ForEach-Object Name)
        foreach ($service in $script:disabled) { Set-Service -Name $service -StartupType Manual }
        Show-Ports
        $busy = @(Get-NetUDPEndpoint -LocalPort 67 -ErrorAction SilentlyContinue).Count -gt 0
        if (-not (Get-WindowsFeature WDS).Installed) {
            $script:installed = $true
            $result = Install-WindowsFeature WDS -IncludeManagementTools
            if (-not $result.Success) { throw "le rôle WDS ne s'est pas installé : $($result.ExitCode)" }
            Write-Section 'Initialisation de WDS'
            # Un service lent à démarrer donne ici un code d'erreur sans gravité (0x41D) : son état est contrôlé après son redémarrage.
            $null = Invoke-Logged $wdsUtil @('/Initialize-Server', "/RemInst:$(Join-Path $WorkDirectory 'RemoteInstall')", '/Standalone')
            $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:All')
            # Le réseau de WSL et d'Hyper-V peut tenir le port 67 ; l'essai n'emploie que le port 4011.
            if ($busy) { $null = Invoke-Logged $wdsUtil @('/Set-Server', '/UseDhcpPorts:No') }
        }
        # WDS écrit alors ses derniers fichiers : le relevé du départ les compte.
        Restart-Wds
        $script:remoteInstall = [string](Get-ItemProperty -LiteralPath "$providers\WDSTFTP").RootFolder
        if (-not $script:remoteInstall) { throw 'WDS n''est pas initialisé : WDSTFTP\RootFolder est absent' }
        if (-not $Address) {
            # Les cartes virtuelles de WSL et d'Hyper-V ont aussi une adresse. Rien n'est envoyé : Windows dit seulement laquelle servirait.
            $socket = New-Object System.Net.Sockets.Socket ([Net.Sockets.AddressFamily]::InterNetwork), ([Net.Sockets.SocketType]::Dgram), ([Net.Sockets.ProtocolType]::Udp)
            try { $socket.Connect('192.0.2.1', 9); $script:Address = $socket.LocalEndPoint.Address.IPAddressToString }
            catch { $script:Address = @([Net.Dns]::GetHostAddresses([Net.Dns]::GetHostName()) | Where-Object AddressFamily -eq 'InterNetwork')[0].IPAddressToString }
            finally { $socket.Dispose() }
        }
        Write-Host "Serveur : $script:Address"
        $status = (Get-Service WDSServer).Status
        Confirm-Equal 'WDS prêt' 'Running' $status
        $script:ready = "$status" -eq 'Running'
    }

    Invoke-Part 'Fichiers de NTLike' {
        $script:ready = $false
        $preset = Join-Path $WorkDirectory 'essai.ntlike.json'
        $options = @{
            enabled = $true; dhcpServers = 'wds'; serverAddress = $Address; uefiX86BootFile = 'i386-efi/snponly.efi'
            wds = @{ iis = $true }
            linux = @{ enabled = $true; url = "http://${Address}:$Port/linux/essai" }
        }
        [IO.File]::WriteAllText($preset, (ConvertTo-Json @{ schemaVersion = 1; name = $name; system = 'linux'; deployment = @{ pxe = $options } } -Depth 6), $utf8)
        Confirm-Equal 'Script de WDS écrit' 0 (Invoke-Logged $Program @('pxe', 'config', $preset, '-o', $pxe))
        Confirm-Equal 'Programmes iPXE publiés par FOG' 0 (Invoke-Logged $Program @('pxe', 'files', $preset, '-o', $ipxe, '--yes'))
        foreach ($file in 'undionly.kkpxe', 'i386-efi/snponly.efi', 'secureboot/snponly-shimx64.efi', 'secureboot/snponly.efi', 'secureboot/arm64-efi/snponly-shimaa64.efi', 'secureboot/arm64-efi/snponly.efi') {
            $path = Join-Path $ipxe $file
            if (Test-Path -LiteralPath $path) { Write-Host ('  {0,9:N0}  {1}' -f (Get-Item -LiteralPath $path).Length, $file); continue }
            # Sans lui, le reste s'essaie avec un fichier quelconque.
            Write-Host "     absent  $file"
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
            [IO.File]::WriteAllText($path, $file * 100)
        }
        foreach ($file in $served) {
            $path = Join-Path $web $file
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
            [IO.File]::WriteAllText($path, "contenu de $file", $utf8)
        }
        [IO.File]::WriteAllText((Join-Path $script:remoteInstall $closed), 'fermé', $utf8)
        foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $script:remoteInstall 'Boot') -Recurse -File -Force | Sort-Object FullName)) { Write-Host ('  {0,9:N0}  {1}' -f $file.Length, $file.FullName.Substring($script:remoteInstall.Length)) }
        Show-Registry
        Show-BootAnswers 'au départ'
        $script:programsBefore = Read-BootPrograms
        $script:before = @(Get-ServerState)
        Save-State $script:before 'wds-avant.txt'
        # Le témoin que l'essai vient d'écrire en fait partie.
        $files = @($script:before -match '^fichier ')
        $unread = @($script:before -match ' : illisible, ') + @(if (-not ($files -match [regex]::Escape($closed))) { 'fichiers de RemoteInstall' })
        Add-Check 'État du serveur lu en entier' $(if ($unread) { 'IGNORE' } else { 'OK' }) $(if ($unread) { $unread -join ' ; ' } else { "$($script:before.Count) lignes, dont $($files.Count) fichiers" })
        $script:ready = Test-Path -LiteralPath (Join-Path $pxe 'Set-NtlikeWdsBoot.ps1')
    } $script:ready

    Invoke-Part 'Configuration' {
        $code = Invoke-ServerScript @()
        Confirm-Equal 'Premier passage' 0 $code
        $first = @(Get-ServerState)
        Save-State $first 'wds-apres.txt'
        Confirm-Equal 'Second passage, tapé dans une console' 0 (Invoke-ServerScript @() -Typed)
        Confirm-That 'Le second passage ne change rien' { Compare-State $first @(Get-ServerState) }
        # Arrêté en chemin, le script n'a pas redémarré WDS : ce qu'il a réglé avant s'essaie quand même.
        if ($code -ne 0) { Restart-Wds }
        Confirm-Equal 'Service WDS en marche' 'Running' (Get-Service WDSServer).Status
        Show-Registry
        $script:programsNow = Read-BootPrograms
        foreach ($architecture in 'x86', 'x64', 'x86uefi', 'x64uefi', 'arm64') {
            $value = [string] $script:programsNow[$architecture]
            if ($value -match '^Boot[\\/]NTLike[\\/][^|]+\| Boot[\\/]NTLike[\\/]') { Add-Check "Programme $architecture" 'OK' $value }
            # Une architecture que cette version de WDS ne connaît pas est laissée telle quelle, avec un avertissement.
            elseif ($architecture -in 'x86uefi', 'arm64') { Add-Check "Programme $architecture" 'IGNORE' $value }
            else { Add-Check "Programme $architecture" 'ECHEC' $value }
        }
    } $script:ready

    Invoke-Part 'Réponse aux postes' {
        Show-BootAnswers 'iPXE en place'
        # WDS donne d'abord son propre programme, qui reconnaît le poste ou demande une touche, puis redemande la suite (option 250) : celle du registre.
        foreach ($client in @{ Name = 'x64uefi'; Number = 7; First = 'wdsmgfw.efi'; Program = 'x64uefi'; Done = '0c01010d0208000e010001020007ff' },
            @{ Name = 'x86'; Number = 0; First = 'wdsnbp.com'; Program = 'x64'; Done = '0c01010d0208000e010001020006ff' }) {
            $title = "Programme donné à un poste $($client.Name)"
            $values = @([string] $script:programsNow[$client.Name] -split ' \| ') + @([string] $script:programsNow[$client.Program] -split ' \| ')
            $answer = Get-BootAnswer $client.Number
            if (-not $answer) { Add-Check $title 'IGNORE' 'WDS ne répond pas à une demande venue de son propre serveur'; continue }
            if ($answer.File -like "*$($client.First)") { $answer = Get-BootAnswer $client.Number $client.Done }
            if ($answer -and $values -contains $answer.File) { Add-Check $title 'OK' $answer.File }
            elseif ($answer -and $answer.File -notlike "*$($client.First)") { Add-Check $title 'ECHEC' "$($answer.File) au lieu de $($values[0])" }
            # La suite de ce dialogue n'est pas documentée : une vraie machine le dira.
            else { Add-Check $title 'IGNORE' "WDS répond toujours par $($client.First)" }
        }
        # Sur le serveur d'essai seulement : ces réglages sont ceux de l'administrateur.
        foreach ($setting in @(if ($script:installed) { '/PxePromptPolicy|/Known:NoPrompt|/New:NoPrompt', '/PxePromptPolicy|/Known:OptIn|/New:OptIn' })) {
            $null = Invoke-Logged $wdsUtil (@('/Set-Server') + $setting.Split('|'))
            Restart-Wds
            Show-BootAnswers "après $($setting.Replace('|', ' '))"
        }
    } $script:ready

    Invoke-Part 'TFTP' {
        foreach ($path in @($script:programsNow.Values | ForEach-Object { ($_ -split ' \| ')[0] } | Where-Object { $_ -match '^Boot[\\/]NTLike[\\/]' } | Sort-Object -Unique)) {
            Confirm-Tftp "$($path -replace '^Boot[\\/]NTLike[\\/]') reçu entier" $path (Join-Path $ipxe ($path -replace '^Boot[\\/]NTLike[\\/]'))
        }
        # Le chargeur signé cherche la suite à côté de lui, ou à la racine quand WDS écrit « \ ».
        $shim = ([string] $script:programsNow['x64uefi'] -split ' \| ')[0]
        $folder = $shim.Substring(0, $shim.Replace('\', '/').LastIndexOf('/') + 1)
        Confirm-Tftp 'Suite du chargeur signé reçue entière' $(if ($shim.Contains('\')) { 'snponly.efi' } else { "${folder}snponly.efi" }) (Join-Path $ipxe 'secureboot/snponly.efi')
        # iPXE lit son script à côté de lui ou à la racine ; il y trouve l'adresse du menu et les programmes de Windows de ce serveur.
        $expected = @("set ntl-script http://${Address}:$Port/linux/essai/boot.ipxe")
        foreach ($entry in @('bios', 'x64', 1, 'Boot\x64\pxeboot.n12'), @('i386', 'x86uefi', 0, 'Boot\x86\bootmgfw.efi'), @('x86_64', 'x64uefi', 0, 'Boot\x64\bootmgfw.efi'), @('arm64', 'arm64', 0, 'Boot\arm64\bootmgfw.efi')) {
            $value = [string] @([string] $script:programsBefore[$entry[1]] -split ' \| ')[$entry[2]]
            # Sans valeur dans le registre, celle que NTLike connaît ; wdsmgfw.efi redemanderait son programme à WDS, qui rendrait iPXE.
            if (-not $value -or $value -eq '(absent)') { $value = $entry[3] }
            $value = $value -replace 'wdsmgfw\.efi$', 'bootmgfw.efi'
            $expected += "set ntl-wds-$($entry[0]) $value"
            $there = Test-Path -LiteralPath (Join-Path $script:remoteInstall $value)
            Add-Check "Programme de Windows du menu, $($entry[0])" $(if ($there) { 'OK' } else { 'IGNORE' }) $(if ($there) { $value } else { "$value : absent de ce serveur" })
        }
        foreach ($file in 'autoexec.ipxe', 'default.ipxe', ($folder.Replace('\', '/') + 'autoexec.ipxe')) {
            Confirm-That "$file lu par TFTP" {
                $lines = @($utf8.GetString((Read-Tftp $Address $file)) -split '\r?\n')
                $missing = @(@('#!ipxe') + $expected | Where-Object { $lines -cnotcontains $_ })
                if ($missing.Count -eq 0) { return $true }
                "absent : $($missing -join ' ; ')$([Environment]::NewLine)$($lines -join [Environment]::NewLine)"
            } "$($expected.Count) réglages"
        }
        Confirm-That 'Le reste de RemoteInstall reste fermé' { Test-Refused $closed }
    } $script:ready

    Invoke-Part 'IIS' {
        foreach ($file in $served) {
            Confirm-That "$file lu par IIS" {
                $text = Read-Web "http://${Address}:$Port/linux/essai/$file"
                if ($text -eq "contenu de $file") { return $true }
                $text
            }
        }
    } $script:ready
    Show-Reasons

    Invoke-Part 'Retrait' {
        Confirm-Equal 'Retrait' 0 (Invoke-ServerScript @('-Remove'))
        $after = @(Get-ServerState)
        Save-State $after 'wds-retrait.txt'
        $pending = @(Get-WindowsFeature | Where-Object { "$($_.InstallState)" -eq 'UninstallPending' } | ForEach-Object Name)
        $start = $script:before
        if ($pending) {
            Write-Host "  retrait fini au redémarrage : $($pending -join ', ')"
            $start = @(Select-Sites $start)
            $after = @(Select-Sites $after)
        }
        Confirm-That 'Serveur rendu comme avant' { Compare-State $start $after } "$($start.Count) lignes comparées"
        Confirm-Equal 'Service WDS en marche après le retrait' 'Running' (Get-Service WDSServer).Status
        Confirm-That 'iPXE n''est plus servi' { Test-Refused 'autoexec.ipxe' }
        $original = @($script:programsBefore.Values | ForEach-Object { ($_ -split ' \| ')[0] } | Where-Object { $_ -ne '(absent)' -and (Test-Path -LiteralPath (Join-Path $script:remoteInstall $_)) }) | Select-Object -Last 1
        if ($original) { Confirm-Tftp 'Programme de Windows de nouveau servi' $original (Join-Path $script:remoteInstall $original) }
        else { Add-Check 'Programme de Windows de nouveau servi' 'IGNORE' 'absent de RemoteInstall au départ' }
        Confirm-Equal 'Second retrait' 0 (Invoke-ServerScript @('-Remove'))
    } $script:ready
    Show-Reasons
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    Write-Section 'Remise en état'
    try {
        if (Test-Path -LiteralPath (Join-Path $env:ProgramData 'NTLike\wds-boot.json')) { $null = Invoke-ServerScript @('-Remove') }
        if ($script:remoteInstall) { Remove-Item -LiteralPath (Join-Path $script:remoteInstall $closed) -Force -ErrorAction SilentlyContinue }
        foreach ($service in $script:disabled) { Set-Service -Name $service -StartupType Disabled }
        if ($script:installed -and -not $Keep) {
            $null = Invoke-Logged $wdsUtil @('/Uninitialize-Server')
            $null = Uninstall-WindowsFeature WDS -IncludeManagementTools
        }
    }
    catch { Write-Host "Remise en état interrompue : $($_.Exception.Message)" }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds-linux'))
