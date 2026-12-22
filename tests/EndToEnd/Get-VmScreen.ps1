<#
.SYNOPSIS
  Enregistre l'écran d'une machine virtuelle Hyper-V en JPEG (Windows PowerShell 5.1 : utilise WMI).
#>
param([Parameter(Mandatory)] [string] $VMName, [Parameter(Mandatory)] [string] $Path, [int] $Width = 1024, [int] $Height = 768, [int] $Quality = 40)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$system = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_ComputerSystem -Filter "ElementName='$VMName'"
$service = Get-WmiObject -Namespace root\virtualization\v2 -Class Msvm_VirtualSystemManagementService
$data = $service.GetVirtualSystemThumbnailImage($system, $Width, $Height).ImageData
if (-not $data) { throw "Écran indisponible." }
$bitmap = New-Object System.Drawing.Bitmap $Width, $Height, ([System.Drawing.Imaging.PixelFormat]::Format16bppRgb565)
$area = New-Object System.Drawing.Rectangle 0, 0, $Width, $Height
$bits = $bitmap.LockBits($area, [System.Drawing.Imaging.ImageLockMode]::WriteOnly, $bitmap.PixelFormat)
[System.Runtime.InteropServices.Marshal]::Copy([byte[]]$data, 0, $bits.Scan0, [Math]::Min($data.Length, $bits.Stride * $bits.Height))
$bitmap.UnlockBits($bits)
$codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$parameters = New-Object System.Drawing.Imaging.EncoderParameters 1
$parameters.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]$Quality)
$bitmap.Save($Path, $codec, $parameters)
$bitmap.Dispose()
