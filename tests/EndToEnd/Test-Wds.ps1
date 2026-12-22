<#
.SYNOPSIS
  Prépare un serveur WDS autonome (-Install), puis contrôle que NTLike y a bien importé ses images (-Check).
#>
[CmdletBinding()]
param(
    [switch] $Install,
    [switch] $Check,
    [string] $RemoteInstall = 'D:\RemoteInstall',
    [string] $Preset,
    [string] $ReportDirectory
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if ($Install) {
    Write-Section 'Installation de WDS'
    $result = Install-WindowsFeature WDS -IncludeManagementTools
    Write-Host ('Rôle installé : {0}, redémarrage nécessaire : {1}' -f $result.Success, $result.RestartNeeded)
    $code = Invoke-Logged "$env:SystemRoot\System32\wdsutil.exe" @('/Verbose', '/Initialize-Server', "/RemInst:$RemoteInstall", '/Standalone')
    Write-Host "wdsutil : code $code"
    & "$env:SystemRoot\System32\wdsutil.exe" /Start-Server | Write-Host
    Get-Service WDSServer | Format-Table Name, Status, StartType -AutoSize | Out-String | Write-Host
}
if ($Check) {
    Write-Section 'Images présentes dans WDS'
    $options = ([IO.File]::ReadAllText($Preset, (New-Object System.Text.UTF8Encoding $false)) | ConvertFrom-Json).deployment.wds
    $installImages = @(Get-WdsInstallImage -ErrorAction SilentlyContinue)
    $bootImages = @(Get-WdsBootImage -ErrorAction SilentlyContinue)
    $installImages | Format-List ImageName, Name, ImageGroup, FileName, Version, Architecture, Enabled | Out-String | Write-Host
    $bootImages | Format-List ImageName, Name, FileName, Version, Architecture, Enabled | Out-String | Write-Host
    Confirm-That "Image d'installation importée dans le groupe $($options.imageGroup)" { @($installImages | Where-Object { $_.ImageGroup -eq $options.imageGroup -and ($_.Name -eq $options.installImageName -or $_.ImageName -eq $options.installImageName) }).Count -eq 1 }
    Confirm-That "Image de démarrage importée" { @($bootImages | Where-Object { $_.Name -eq $options.bootImageName -or $_.ImageName -eq $options.bootImageName }).Count -eq 1 }
    exit [Math]::Min(1, (Save-Checks $ReportDirectory 'wds'))
}
