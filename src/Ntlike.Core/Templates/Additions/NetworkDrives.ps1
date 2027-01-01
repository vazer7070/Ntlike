
# Lecteurs réseau de la session ouverte. La tâche planifiée \NTLike\NetworkDrives lance ce script à chaque ouverture de session et à
# chaque connexion à un réseau, avec le compte de l'utilisateur : il attend le serveur sans retarder le bureau.
# Avec -Save, la post-installation y enregistre les mots de passe des comptes communs, chiffrés pour ce poste seulement.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$ntlSecretFile = Join-Path $PSScriptRoot 'Drives.secrets'

function Protect-NtlText([string]$Text) {
    Add-Type -AssemblyName System.Security
    $ntlBytes = [System.Security.Cryptography.ProtectedData]::Protect([System.Text.Encoding]::UTF8.GetBytes($Text), $null, 'LocalMachine')
    return [Convert]::ToBase64String($ntlBytes)
}

function Unprotect-NtlText([string]$Text) {
    Add-Type -AssemblyName System.Security
    return [System.Text.Encoding]::UTF8.GetString([System.Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($Text), $null, 'LocalMachine'))
}

if ($null -ne $Save) {
    Set-Content -LiteralPath $ntlSecretFile -Encoding UTF8 -Value @($Save | ForEach-Object { '{0}|{1}' -f $_.Index, (Protect-NtlText $_.Password) })
    return
}

if ((-not $NoWindow) -and (Start-NtlikeWithoutWindow -Path $PSCommandPath)) { return }

$ntlLogDirectory = Join-Path $env:LOCALAPPDATA 'NTLike'
function Write-NtlLog([string]$Message) {
    try {
        if (-not (Test-Path -LiteralPath $ntlLogDirectory)) { $null = New-Item -ItemType Directory -Path $ntlLogDirectory -Force }
        Add-Content -LiteralPath (Join-Path $ntlLogDirectory 'NetworkDrives.log') -Encoding UTF8 -Value ('{0} {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message)
    }
    catch { }
}

function Get-NtlPassword([int]$Index) {
    foreach ($ntlLine in @(Get-Content -LiteralPath $ntlSecretFile -Encoding UTF8 -ErrorAction SilentlyContinue)) {
        $ntlNumber, $ntlValue = $ntlLine.Split('|')
        if ($ntlNumber -eq [string]$Index) { return (Unprotect-NtlText $ntlValue) }
    }
    return ''
}

# Serveur WebDAV, ou proxy qui y mène.
function Get-NtlWebEndpoint([Uri]$Address) {
    $ntlProxy = $null
    try { $ntlProxy = [System.Net.WebRequest]::GetSystemWebProxy().GetProxy($Address) } catch { }
    if (-not $ntlProxy) { $ntlProxy = $Address }
    return @($ntlProxy.DnsSafeHost, $ntlProxy.Port)
}

function Get-NtlEndpoint([string]$Path) {
    if ($Path -match '^https?://') { return (Get-NtlWebEndpoint $Path) }
    $ntlServer, $ntlOptions = $Path.TrimStart('\').Split('\')[0].Split('@')
    $ntlOptions = @($ntlOptions | Where-Object { $_ })
    if ($ntlOptions.Count -eq 0) { return @($ntlServer, 445) }
    $ntlAddress = $(if ($ntlOptions -contains 'SSL') { 'https://' } else { 'http://' }) + $ntlServer
    foreach ($ntlPort in @($ntlOptions | Where-Object { $_ -match '^\d+$' } | Select-Object -First 1)) { $ntlAddress += ':' + $ntlPort }
    return (Get-NtlWebEndpoint $ntlAddress)
}

# Un serveur absent ferait attendre Windows près d'une minute par lecteur.
function Test-NtlServer([string]$Path) {
    $ntlServer, $ntlPort = Get-NtlEndpoint $Path
    try { $ntlAddresses = @([System.Net.Dns]::GetHostAddresses($ntlServer)) }
    catch { return $false }
    foreach ($ntlAddress in $ntlAddresses) {
        $ntlClient = $null
        try {
            $ntlClient = New-Object System.Net.Sockets.TcpClient($ntlAddress.AddressFamily)
            $ntlWait = $ntlClient.BeginConnect($ntlAddress, $ntlPort, $null, $null)
            if ($ntlWait.AsyncWaitHandle.WaitOne(3000)) {
                $ntlClient.EndConnect($ntlWait)
                return $true
            }
        }
        catch { }
        finally { if ($ntlClient) { $ntlClient.Close() } }
    }
    return $false
}

function Set-NtlDriveLabel([string]$Path, [string]$Label) {
    if (-not $Label -or $Path -notlike '\\*') { return }
    $ntlKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\' + $Path.TrimEnd('\').Replace('\', '#')
    if (-not (Test-Path -LiteralPath $ntlKey)) { $null = New-Item -Path $ntlKey -Force }
    $null = New-ItemProperty -LiteralPath $ntlKey -Name _LabelFromReg -Value $Label -PropertyType String -Force
}

# Vrai quand il n'y a plus rien à faire pour ce lecteur, connecté ou refusé ; faux s'il faut attendre le réseau.
function Connect-NtlDrive($Drive) {
    $ntlDevice = $Drive.Letter + ':'
    $ntlPath = [Environment]::ExpandEnvironmentVariables($Drive.Path)
    $ntlMarks = 'HKCU:\Software\NTLike\NetworkDrives'
    if ($Drive.Once -and (Get-ItemProperty -LiteralPath $ntlMarks -ErrorAction SilentlyContinue).($Drive.Letter) -eq $Drive.Path) { return $true }

    $ntlDisk = Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DeviceID='$ntlDevice'" -ErrorAction SilentlyContinue
    if ($ntlDisk -and $ntlDisk.DriveType -ne 4) {
        Write-NtlLog "$ntlDevice est un disque du poste : $ntlPath n'est pas connecté."
        return $true
    }
    $ntlConnected = $ntlDisk -and ([string]$ntlDisk.ProviderName).TrimEnd('\') -eq $ntlPath.TrimEnd('\')
    if (-not $ntlConnected) {
        if (-not (Test-NtlServer $ntlPath)) { return $false }
        $ntlNetwork = New-Object -ComObject WScript.Network
        # Un lecteur retenu par le profil occupe sa lettre même quand son serveur n'a pas répondu.
        $ntlRemembered = (Get-ItemProperty -LiteralPath ('HKCU:\Network\' + $Drive.Letter) -ErrorAction SilentlyContinue).RemotePath
        if ($ntlDisk -or $ntlRemembered) { try { $ntlNetwork.RemoveNetworkDrive($ntlDevice, $true, $true) } catch { } }
        if ($Drive.Account) { $ntlNetwork.MapNetworkDrive($ntlDevice, $ntlPath, [bool]$Drive.Once, $Drive.Account, (Get-NtlPassword $Drive.Index)) }
        else { $ntlNetwork.MapNetworkDrive($ntlDevice, $ntlPath, [bool]$Drive.Once) }
        Write-NtlLog "$ntlDevice connecté à $ntlPath."
    }

    Set-NtlDriveLabel $ntlPath $Drive.Label
    if ($Drive.Once) {
        if (-not (Test-Path -LiteralPath $ntlMarks)) { $null = New-Item -Path $ntlMarks -Force }
        $null = New-ItemProperty -LiteralPath $ntlMarks -Name $Drive.Letter -Value $Drive.Path -PropertyType String -Force
    }
    return $true
}

# Un seul passage à la fois par session.
$ntlMutex = New-Object System.Threading.Mutex($false, 'Local\NTLikeNetworkDrives')
try { if (-not $ntlMutex.WaitOne(0)) { return } } catch [System.Threading.AbandonedMutexException] { }
try {
    # Erreurs passagères du réseau. Les autres ne sont pas retentées : un mot de passe refusé finirait par verrouiller le compte.
    $ntlTransient = @(51, 53, 54, 55, 59, 64, 121, 1203, 1222, 1231, 1232, 1792)
    $ntlWaiting = @($NtlDrives)
    foreach ($ntlDelay in @(0, 5, 10, 15, 30, 60, 60, 60, 60)) {
        if ($ntlDelay -gt 0) { Start-Sleep -Seconds $ntlDelay }
        $ntlLeft = @()
        foreach ($ntlDrive in $ntlWaiting) {
            try { if (-not (Connect-NtlDrive $ntlDrive)) { $ntlLeft += $ntlDrive } }
            catch {
                $ntlCause = $_.Exception.GetBaseException()
                Write-NtlLog ($ntlDrive.Letter + ': non connecté : ' + $ntlCause.Message.Trim())
                if ($ntlTransient -contains ($ntlCause.HResult -band 0xFFFF)) { $ntlLeft += $ntlDrive }
            }
        }
        $ntlWaiting = $ntlLeft
        if ($ntlWaiting.Count -eq 0) { break }
    }
    foreach ($ntlDrive in $ntlWaiting) { Write-NtlLog ($ntlDrive.Letter + ': serveur injoignable.') }
}
finally {
    try { $ntlMutex.ReleaseMutex() } catch { }
    $ntlMutex.Dispose()
}
