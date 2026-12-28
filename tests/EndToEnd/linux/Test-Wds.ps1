<#
.SYNOPSIS
  Essaie sur un vrai serveur Windows le script de WDS écrit par NTLike (Set-NtlikeWdsBoot.ps1) : une ligne par contrôle.
.DESCRIPTION
  Installe le rôle WDS s'il manque, lance deux fois le script, relit la configuration, lit iPXE et son script par TFTP et les fichiers de
  l'image par IIS, puis retire tout et compare avec le départ. Moins de cinq minutes. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe à essayer.
.PARAMETER Address
  Adresse IPv4 de ce serveur ; sans elle, la première.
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
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }

$utf8 = New-Object System.Text.UTF8Encoding $false
$wdsUtil = Join-Path $env:SystemRoot 'System32\wdsutil.exe'
$providers = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers'
$bootPrograms = "$providers\WDSPXE\Providers\BINLSVC\BootPrograms"
$name = 'Essai-WDS'
$pxe = Join-Path $WorkDirectory 'PXE'
$web = Join-Path $pxe $name
$script:installed = $false

function Read-BootPrograms {
    $list = [ordered]@{}
    foreach ($key in @(Get-ChildItem -LiteralPath $bootPrograms | Sort-Object PSChildName)) {
        $values = Get-ItemProperty -LiteralPath "$bootPrograms\$($key.PSChildName)"
        $list[$key.PSChildName] = ('Default', '.n12' | ForEach-Object { if ($values.PSObject.Properties[$_]) { $values.$_ } else { '(absent)' } }) -join ' | '
    }
    $list
}

# État du serveur que le script doit rendre tel quel : une ligne par valeur, fichier, fonctionnalité et site.
function Get-ServerState {
    $programs = Read-BootPrograms
    foreach ($architecture in $programs.Keys) { "programme $architecture : $($programs[$architecture])" }
    "ReadFilter : $((Get-ItemProperty -LiteralPath "$providers\WDSTFTP").ReadFilter -join ' ')"
    $folder = (Get-ItemProperty -LiteralPath "$providers\WDSTFTP").RootFolder
    # WDS réécrit lui-même ses fichiers BCD, Mgmt et Tmp.
    foreach ($file in @(Get-ChildItem -LiteralPath $folder -Recurse -File -Force | Where-Object { $_.FullName -notmatch '\\(Mgmt|Tmp)\\|\.bcd' } | Sort-Object FullName)) {
        "fichier $($file.FullName.Substring($folder.Length)) : $((Get-FileHash -LiteralPath $file.FullName).Hash)"
    }
    "fonctionnalités : $((Get-WindowsFeature | Where-Object Installed | Sort-Object Name | ForEach-Object Name) -join ' ')"
    if ((Get-WindowsFeature Web-WebServer).Installed) {
        # Sans le rôle, Windows laisse des restes d'IIS jusqu'au redémarrage : ils ne comptent pas.
        foreach ($service in 'W3SVC', 'WAS') { "service $service : $((Get-Service -Name $service).Status)" }
        "IIS : $(([xml][IO.File]::ReadAllText((Join-Path $env:SystemRoot 'System32\inetsrv\config\applicationHost.config'))).configuration.OuterXml)"
    }
    "pare-feu : $(@(Get-NetFirewallRule -Name 'NTLike*' -ErrorAction SilentlyContinue).Count)"
    "inetpub : $(Test-Path -LiteralPath (Join-Path $env:SystemDrive 'inetpub'))"
    "ProgramData : $(Test-Path -LiteralPath (Join-Path $env:ProgramData 'NTLike\wds-boot.json'))"
}

function Compare-State([string[]] $Before, [string[]] $After) {
    $lines = @(Compare-Object $Before $After | ForEach-Object { '{0} {1}' -f $_.SideIndicator, $_.InputObject.Substring(0, [Math]::Min(300, $_.InputObject.Length)) })
    if ($lines.Count -eq 0) { return $true }
    $lines -join [Environment]::NewLine
}

# Lit un fichier entier par TFTP (RFC 1350), comme la carte réseau d'un poste.
function Read-Tftp([string] $Server, [string] $Path) {
    $client = New-Object System.Net.Sockets.UdpClient 0
    try {
        $client.Client.ReceiveTimeout = 5000
        $request = [byte[]](@(0, 1) + [Text.Encoding]::ASCII.GetBytes($Path) + 0 + [Text.Encoding]::ASCII.GetBytes('octet') + 0)
        $null = $client.Send($request, $request.Length, $Server, 69)
        $content = New-Object System.IO.MemoryStream
        $next = 1
        while ($true) {
            $peer = New-Object System.Net.IPEndPoint ([Net.IPAddress]::Any), 0
            $packet = $client.Receive([ref] $peer)
            if ($packet[1] -eq 5) { throw "TFTP $Path : $([Text.Encoding]::ASCII.GetString($packet, 4, $packet.Length - 4).Trim([char]0))" }
            if ($packet[1] -ne 3) { throw "TFTP $Path : réponse $($packet[1])" }
            $block = 256 * $packet[2] + $packet[3]
            $null = $client.Send([byte[]](0, 4, $packet[2], $packet[3]), 4, $peer)
            if ($block -ne ($next -band 0xFFFF)) { continue }
            $content.Write($packet, 4, $packet.Length - 4)
            $next++
            if ($packet.Length -lt 516) { return , $content.ToArray() }
        }
    }
    finally { $client.Close() }
}

# Demande à WDS son programme, comme un poste (RFC 4578, port 4011). Rend le fichier et le BCD annoncés, ou $null sans réponse.
function Get-BootAnswer([string] $Server, [int] $Architecture) {
    $packet = New-Object byte[] 240
    $packet[0] = 1; $packet[1] = 1; $packet[2] = 6
    ([byte[]](0x4E, 0x54, 0x4C, 0x4B)).CopyTo($packet, 4)
    [Net.IPAddress]::Parse($Server).GetAddressBytes().CopyTo($packet, 12)
    ([byte[]](0x02, 0x4E, 0x54, 0x4C, 0x4B, $Architecture)).CopyTo($packet, 28)
    ([byte[]](0x63, 0x82, 0x53, 0x63)).CopyTo($packet, 236)
    $class = [Text.Encoding]::ASCII.GetBytes(('PXEClient:Arch:{0:D5}:UNDI:003016' -f $Architecture))
    $request = [byte[]](@($packet) + 53, 1, 3 + 60, $class.Length + $class + 93, 2, 0, $Architecture + 94, 3, 1, 3, 16 + 97, 17, 0 + @([Guid]::NewGuid().ToByteArray()) + 55, 5, 43, 60, 66, 67, 252 + 255)
    foreach ($port in 0, 68) {
        $client = New-Object System.Net.Sockets.UdpClient ([Net.Sockets.AddressFamily]::InterNetwork)
        try {
            $client.Client.SetSocketOption('Socket', 'ReuseAddress', $true)
            $client.Client.Bind((New-Object System.Net.IPEndPoint ([Net.IPAddress]::Parse($Server)), $port))
            $client.Client.ReceiveTimeout = 4000
            $null = $client.Send($request, $request.Length, $Server, 4011)
            while ($true) {
                $peer = New-Object System.Net.IPEndPoint ([Net.IPAddress]::Any), 0
                $reply = $client.Receive([ref] $peer)
                if ($reply.Length -lt 241 -or $reply[0] -ne 2 -or $reply[4] -ne 0x4E) { continue }
                $answer = @{ File = [Text.Encoding]::ASCII.GetString($reply, 108, 128).Trim([char]0); Bcd = '' }
                for ($i = 240; $i -lt $reply.Length - 1 -and $reply[$i] -ne 255; $i += 2 + $reply[$i + 1]) {
                    if ($reply[$i] -eq 0) { $i--; continue }
                    $text = [Text.Encoding]::ASCII.GetString($reply, $i + 2, $reply[$i + 1]).Trim([char]0)
                    if ($reply[$i] -eq 67 -and $text) { $answer.File = $text }
                    if ($reply[$i] -eq 252) { $answer.Bcd = $text }
                }
                return $answer
            }
        }
        catch [System.Net.Sockets.SocketException] { }
        finally { $client.Close() }
    }
}

function Get-Sha256([byte[]] $Bytes) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    [BitConverter]::ToString($algorithm.ComputeHash($Bytes)).Replace('-', '')
}

# Lance le script comme un administrateur : Windows PowerShell 5.1, avec ses propres modules.
function Invoke-ServerScript([string[]] $Arguments) {
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { Invoke-Logged 'powershell.exe' (@('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $pxe 'Set-NtlikeWdsBoot.ps1')) + $Arguments) }
    finally { $env:PSModulePath = $modules }
}

try {
    Write-Section 'Serveur WDS'
    New-Item -ItemType Directory -Force -Path $WorkDirectory, $pxe, $ReportDirectory | Out-Null
    if (-not (Get-WindowsFeature WDS).Installed) {
        $result = Install-WindowsFeature WDS -IncludeManagementTools
        $script:installed = $true
        if (-not $result.Success) { throw 'le rôle WDS ne s''est pas installé' }
        $code = Invoke-Logged $wdsUtil @('/Initialize-Server', "/RemInst:$(Join-Path $WorkDirectory 'RemoteInstall')", '/Standalone')
        if ($code -ne 0) { throw "wdsutil /Initialize-Server : code $code" }
        $null = Invoke-Logged $wdsUtil @('/Set-Server', '/AnswerClients:All')
    }
    if ((Get-Service WDSServer).Status -ne 'Running') { Start-Service WDSServer }
    if (-not $Address) { $Address = @([Net.Dns]::GetHostAddresses([Net.Dns]::GetHostName()) | Where-Object AddressFamily -eq 'InterNetwork')[0].IPAddressToString }
    Write-Host "Serveur : $Address"
    $remoteInstall = (Get-ItemProperty -LiteralPath "$providers\WDSTFTP").RootFolder

    Write-Section 'Fichiers de NTLike'
    $preset = Join-Path $WorkDirectory 'essai.ntlike.json'
    $pxeOptions = @{
        enabled = $true; dhcpServers = 'wds'; serverAddress = $Address; uefiX86BootFile = 'i386-efi/snponly.efi'
        wds = @{ iis = $true }
        linux = @{ enabled = $true; url = "http://${Address}:$Port/linux/essai" }
    }
    [IO.File]::WriteAllText($preset, (ConvertTo-Json @{ schemaVersion = 1; name = $name; system = 'linux'; deployment = @{ pxe = $pxeOptions } } -Depth 6), $utf8)
    Confirm-Equal 'Script de WDS écrit' 0 (Invoke-Logged $Program @('pxe', 'config', $preset, '-o', $pxe))
    $programs = Join-Path $pxe 'ipxe'
    Confirm-Equal 'Programmes iPXE publiés par FOG' 0 (Invoke-Logged $Program @('pxe', 'files', $preset, '-o', $programs, '--yes'))
    if (-not (Test-Path -LiteralPath (Join-Path $programs 'undionly.kkpxe'))) {
        # Sans eux, le reste s'essaie avec des fichiers quelconques.
        foreach ($file in 'undionly.kkpxe', 'i386-efi/snponly.efi', 'secureboot/snponly-shimx64.efi', 'secureboot/snponly.efi', 'secureboot/arm64-efi/snponly-shimaa64.efi', 'secureboot/arm64-efi/snponly.efi') {
            $path = Join-Path $programs $file
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
            [IO.File]::WriteAllText($path, $file * 100)
        }
    }

    # Noms qu'IIS refuse sans réglage : aucune extension, extensions inconnues, « + ».
    $served = 'boot.ipxe', 'casper/vmlinuz', 'casper/filesystem.squashfs', 'casper/vmlinuz-6.8.0-31-generic', 'pool/g++_13.2.0-7_amd64.deb'
    foreach ($file in $served) {
        $path = Join-Path $web $file
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
        [IO.File]::WriteAllText($path, "contenu de $file", $utf8)
    }
    $before = @(Get-ServerState)
    [IO.File]::WriteAllLines((Join-Path $ReportDirectory 'wds-avant.txt'), [string[]] $before)

    Write-Section 'Configuration'
    Confirm-Equal 'Premier passage' 0 (Invoke-ServerScript @())
    $first = @(Get-ServerState)
    [IO.File]::WriteAllLines((Join-Path $ReportDirectory 'wds-apres.txt'), [string[]] $first)
    Confirm-Equal 'Second passage' 0 (Invoke-ServerScript @())
    Confirm-That 'Le second passage ne change rien' { Compare-State $first @(Get-ServerState) }
    $null = Invoke-Logged $wdsUtil @('/Get-Server', '/Show:Config') (Join-Path $ReportDirectory 'wdsutil.txt') -Quiet
    Confirm-Equal 'Service WDS en marche' 'Running' (Get-Service WDSServer).Status

    $programsNow = Read-BootPrograms
    $programsNow.GetEnumerator() | ForEach-Object { Write-Host ('  {0} : {1}' -f $_.Key, $_.Value) }
    foreach ($architecture in 'x86', 'x64', 'x86uefi', 'x64uefi', 'arm64') {
        $value = [string] $programsNow[$architecture]
        if ($value -match '^Boot[\\/]NTLike[\\/]') { Add-Check "Programme $architecture" 'OK' $value }
        # Une architecture que cette version de WDS ne connaît pas est laissée telle quelle, avec un avertissement.
        elseif ($architecture -in 'x86uefi', 'arm64') { Add-Check "Programme $architecture" 'IGNORE' $value }
        else { Add-Check "Programme $architecture" 'ECHEC' $value }
    }

    Write-Section 'Réponse aux postes'
    foreach ($client in @{ Name = 'x64uefi'; Number = 7 }, @{ Name = 'x86'; Number = 0 }) {
        $expected = ([string] $programsNow[$client.Name] -split ' \| ')[0]
        $answer = Get-BootAnswer $Address $client.Number
        if (-not $answer) { Add-Check "Programme donné à un poste $($client.Name)" 'IGNORE' 'WDS ne répond pas à une demande venue de son propre serveur' }
        else { Confirm-Equal "Programme donné à un poste $($client.Name)" $expected $answer.File; Write-Host "  BCD annoncé : $($answer.Bcd)" }
    }

    Write-Section 'TFTP'
    foreach ($architecture in 'x86', 'x64uefi') {
        Confirm-That "iPXE $architecture reçu entier" {
            $path = ([string] $programsNow[$architecture] -split ' \| ')[0]
            $received = Read-Tftp $Address $path
            $expected = [IO.File]::ReadAllBytes((Join-Path $remoteInstall $path.Replace('/', '\')))
            if ((Get-Sha256 $received) -eq (Get-Sha256 $expected)) { return $true }
            "$($received.Length) octets reçus sur $($expected.Length)"
        }
    }
    $folder = ([string] $programsNow['x64uefi'] -split ' \| ')[0].Replace('\', '/')
    foreach ($file in 'autoexec.ipxe', 'default.ipxe', "$($folder.Substring(0, $folder.LastIndexOf('/')))/autoexec.ipxe") {
        Confirm-That "$file lu par TFTP" {
            $text = $utf8.GetString((Read-Tftp $Address $file))
            if ($text.StartsWith('#!ipxe') -and $text.Contains("http://${Address}:$Port/linux/essai/boot.ipxe")) { return $true }
            $text
        }
    }
    Confirm-That 'Le reste de RemoteInstall reste fermé' { try { $null = Read-Tftp $Address 'Mgmt\BINLSVC.mdb'; 'fichier lu' } catch { $true } }

    Write-Section 'IIS'
    foreach ($file in $served) {
        Confirm-That "$file lu par IIS" {
            $client = New-Object System.Net.WebClient
            try { $text = $utf8.GetString($client.DownloadData("http://${Address}:$Port/linux/essai/$file")) } finally { $client.Dispose() }
            if ($text -eq "contenu de $file") { return $true }
            $text
        }
    }

    Write-Section 'Retrait'
    Confirm-Equal 'Retrait' 0 (Invoke-ServerScript @('-Remove'))
    $after = @(Get-ServerState)
    [IO.File]::WriteAllLines((Join-Path $ReportDirectory 'wds-retrait.txt'), [string[]] $after)
    Confirm-That 'Serveur rendu comme avant' { Compare-State $before $after }
    Confirm-Equal 'Second retrait' 0 (Invoke-ServerScript @('-Remove'))
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    $state = Join-Path $env:ProgramData 'NTLike\wds-boot.json'
    if (Test-Path -LiteralPath $state) { $null = Invoke-ServerScript @('-Remove') }
    if ($script:installed -and -not $Keep) {
        Write-Section 'Remise en état'
        $null = Invoke-Logged $wdsUtil @('/Uninitialize-Server')
        $null = Uninstall-WindowsFeature WDS -IncludeManagementTools
    }
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds-linux'))
