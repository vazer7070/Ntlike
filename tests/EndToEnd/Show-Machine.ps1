<#
.SYNOPSIS
  Décrit la machine d'essai : place disponible, virtualisation, image de récupération, pilotes et adresses des images d'évaluation.
.DESCRIPTION
  Lecture seule, à l'exception d'une machine virtuelle vide créée puis supprimée aussitôt (avec -TestVirtualMachine).
#>
[CmdletBinding()]
param(
    [string[]] $ImageUrl = @(),
    [switch] $TestVirtualMachine
)
$ErrorActionPreference = 'Continue'
function Write-Title([string] $Text) { "`n=== $Text ===" }

Write-Title 'Système'
$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
'{0} {1}, {2} processeurs logiques, {3:N1} Go de mémoire ({4:N1} Go libres), langue {5}' -f $os.Caption, $os.Version, $cs.NumberOfLogicalProcessors, ($cs.TotalPhysicalMemory / 1GB), ($os.FreePhysicalMemory / 1MB), $os.OSLanguage
'Administrateur : {0}' -f ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
Get-Volume | Where-Object DriveLetter | Sort-Object DriveLetter | ForEach-Object { '{0}: {1} {2:N0} Go libres sur {3:N0} Go' -f $_.DriveLetter, $_.FileSystem, ($_.SizeRemaining / 1GB), ($_.Size / 1GB) }

Write-Title 'Outils'
& "$env:SystemRoot\System32\dism.exe" /? | Select-String 'Version' | Select-Object -First 1
foreach ($root in ${env:ProgramFiles(x86)}, $env:ProgramFiles) {
    $kit = Join-Path $root 'Windows Kits\10\Assessment and Deployment Kit'
    '{0} : {1}' -f $kit, (Test-Path -LiteralPath $kit)
}

Write-Title 'Image de récupération'
& "$env:SystemRoot\System32\ReAgentc.exe" /info
Get-Item -LiteralPath "$env:SystemRoot\System32\Recovery\Winre.wim" -Force -ErrorAction SilentlyContinue | Select-Object FullName, Length

Write-Title 'Pilotes tiers installés'
Get-WindowsDriver -Online -ErrorAction SilentlyContinue | Select-Object -First 15 Driver, OriginalFileName, ClassName, ProviderName, Version | Format-Table -AutoSize | Out-String -Width 220

Write-Title 'Virtualisation'
'HypervisorPresent : {0}' -f $cs.HypervisorPresent
Get-CimInstance Win32_Processor | Select-Object -First 1 Name, VirtualizationFirmwareEnabled, SecondLevelAddressTranslationExtensions, VMMonitorModeExtensions | Format-List | Out-String
Get-WindowsOptionalFeature -Online | Where-Object FeatureName -like '*Hyper*' | Select-Object FeatureName, State | Format-Table -AutoSize | Out-String
Get-Service vmms, vmcompute, WDSServer -ErrorAction SilentlyContinue | Select-Object Name, Status, StartType | Format-Table -AutoSize | Out-String
Get-WindowsFeature WDS*, AD-Domain-Services -ErrorAction SilentlyContinue | Select-Object Name, InstallState | Format-Table -AutoSize | Out-String

if ($TestVirtualMachine) {
    Write-Title 'Démarrage d''une machine virtuelle vide'
    $name = 'ntlike-sonde'
    try {
        New-VM -Name $name -Generation 2 -MemoryStartupBytes 512MB -NoVHD -ErrorAction Stop | Out-Null
        Start-VM -Name $name -ErrorAction Stop
        Start-Sleep -Seconds 5
        Get-VM -Name $name | Select-Object Name, State, Status, Uptime | Format-List | Out-String
    }
    catch { "Échec : $($_.Exception.Message)" }
    finally {
        Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
        Remove-VM -Name $name -Force -ErrorAction SilentlyContinue
    }
}

if ($ImageUrl) {
    Write-Title 'Images d''évaluation'
    foreach ($url in $ImageUrl) {
        $lines = & curl.exe -sSIL --max-time 60 $url
        $status = @($lines | Select-String '^HTTP/').ForEach({ $_.Line.Trim() }) -join ' puis '
        $length = @($lines | Select-String '^Content-Length:\s*(\d+)').ForEach({ [long]$_.Matches[0].Groups[1].Value }) | Select-Object -Last 1
        '{0}{1}   {2}, {3:N2} Go' -f $url, [Environment]::NewLine, $status, ($length / 1GB)
    }
}
exit 0
