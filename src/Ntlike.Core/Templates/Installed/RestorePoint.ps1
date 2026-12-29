# Point de restauration. Windows en accepte un par jour : la limite est levée le temps de celui-ci.
$ErrorActionPreference = 'Stop'
$key = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
$name = 'SystemRestorePointCreationFrequency'
$before = (Get-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue).$name
$last = [long](Get-ComputerRestorePoint | Measure-Object -Property SequenceNumber -Maximum).Maximum
Set-ItemProperty -LiteralPath $key -Name $name -Value 0 -Type DWord
try {
    Enable-ComputerRestore -Drive ($env:SystemDrive + '\')
    Checkpoint-Computer -Description 'NTLike' -RestorePointType 'MODIFY_SETTINGS'
}
finally {
    if ($null -eq $before) { Remove-ItemProperty -LiteralPath $key -Name $name -ErrorAction SilentlyContinue }
    else { Set-ItemProperty -LiteralPath $key -Name $name -Value $before -Type DWord }
}
# Un point d'une fois précédente ne compte pas.
if (@(Get-ComputerRestorePoint | Where-Object { $_.Description -eq 'NTLike' -and $_.SequenceNumber -gt $last }).Count -eq 0) { throw 'Windows n''a pas créé le point de restauration.' }
Write-Host 'Point de restauration créé.'
