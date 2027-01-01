#requires -Version 4.0
<#
@@HEADER@@
#>
[CmdletBinding()]
param([string]$Path)

$ErrorActionPreference = 'Stop'

@@DEVICES@@

$system = @(Get-NtlikeCim -Class 'Win32_ComputerSystem')[0]
$product = @(Get-NtlikeCim -Class 'Win32_ComputerSystemProduct')[0]
$bios = @(Get-NtlikeCim -Class 'Win32_BIOS')[0]
$windows = @(Get-NtlikeCim -Class 'Win32_OperatingSystem')[0]
$firmware = Get-NtlikeKey -Path 'HARDWARE\DESCRIPTION\System\BIOS'
$session = Get-NtlikeKey -Path 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment'

function Select-Text {
    foreach ($value in $args) { if (([string]$value).Trim()) { return ([string]$value).Trim() } }
    # Sans valeur de retour, Windows PowerShell 5.1 écrirait « {} » dans le fichier au lieu de « null ».
    $null
}

$computer = [ordered]@{
    name         = [Environment]::MachineName
    manufacturer = Select-Text $firmware.SystemManufacturer $system.Manufacturer
    model        = Select-Text $firmware.SystemProductName $system.Model
    version      = Select-Text $firmware.SystemVersion $product.Version
    sku          = Select-Text $firmware.SystemSKU $system.SystemSKUNumber
    board        = Select-Text $firmware.BaseBoardProduct
    serialNumber = Select-Text $bios.SerialNumber $product.IdentifyingNumber
    architecture = $(switch ([string]$session.PROCESSOR_ARCHITECTURE) { 'AMD64' { 'amd64' } 'ARM64' { 'arm64' } 'x86' { 'x86' } default { 'unknown' } })
    build        = $(if ($windows.BuildNumber) { [int]$windows.BuildNumber } else { $null })
    origin       = 'windows'
    collectedAt  = [DateTimeOffset]::Now.ToString('yyyy-MM-ddTHH:mm:sszzz', [Globalization.CultureInfo]::InvariantCulture)
    devices      = @(Get-NtlikeDevice)
    disks        = @(Get-NtlikeDisk)
}
if ($computer.devices.Count -eq 0) { throw 'Aucun périphérique lu.' }

if (-not $Path) { $Path = Join-Path $(if ($PSScriptRoot) { $PSScriptRoot } else { (Get-Location).ProviderPath }) ($computer.name + '@@EXTENSION@@') }
$Path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
$json = [ordered]@{ format = '@@FORMAT@@'; version = @@VERSION@@; computers = @([pscustomobject]$computer) } | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText($Path, $json, (New-Object Text.UTF8Encoding($false)))
$Path
