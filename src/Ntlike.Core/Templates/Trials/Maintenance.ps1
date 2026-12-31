# --- Mise à jour et capacité ajoutées à un Windows installé (essai de NTLike, Windows PowerShell 4.0 et suivants) ---
param([string]$Update, [string]$Capability)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }

function Get-NtlVersion {
    $key = 'HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    return ([string][Microsoft.Win32.Registry]::GetValue($key, 'CurrentBuild', '') + '.' + [string][Microsoft.Win32.Registry]::GetValue($key, 'UBR', ''))
}

function Invoke-NtlPart {
    param([string]$Name, [scriptblock]$Block)
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $part = [ordered]@{ name = $Name; done = $true; restart = $false; message = '' ; seconds = 0 }
    try { $part.restart = [bool](& $Block) }
    catch { $part.done = $false; $part.message = ((([string]$_.Exception.Message) -replace '\s+', ' ').Trim()) }
    $part.seconds = [int]$clock.Elapsed.TotalSeconds
    return $part
}

$parts = @()
$before = Get-NtlVersion
if ($Update) {
    $parts += Invoke-NtlPart -Name $Update -Block {
        $file = Join-Path $PSScriptRoot $Update
        return (Add-WindowsPackage -Online -PackagePath $file -NoRestart -ErrorAction Stop -WarningAction SilentlyContinue).RestartNeeded
    }
}
if ($Capability) {
    $parts += Invoke-NtlPart -Name $Capability -Block {
        $source = @(foreach ($drive in [System.IO.DriveInfo]::GetDrives()) {
                if (([string]$drive.DriveType -ne 'CDRom') -or (-not $drive.IsReady)) { continue }
                foreach ($folder in @('LanguagesAndOptionalFeatures', '')) { $path = Join-Path $drive.Name $folder; if (@(Get-ChildItem -LiteralPath $path -Filter '*FoD*.cab' -File -ErrorAction SilentlyContinue | Select-Object -First 1).Count) { $path } }
            }) | Select-Object -First 1
        $options = @{}
        if ($source) { $options = @{ Source = $source; LimitAccess = $true } }
        $result = Add-WindowsCapability -Online -Name $Capability @options -ErrorAction Stop -WarningAction SilentlyContinue
        if ([string](Get-WindowsCapability -Online -Name $Capability).State -notlike 'Install*') { throw 'La capacité n''est pas installée.' }
        return $result.RestartNeeded
    }
}
$result = [ordered]@{ before = $before; after = (Get-NtlVersion); parts = @($parts) }
[Console]::Out.WriteLine('##ntlike result ' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $result -Depth 5 -Compress))))
