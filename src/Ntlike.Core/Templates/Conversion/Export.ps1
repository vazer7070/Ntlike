# Ajoute une édition au fichier en cours ; DISM lui donne le numéro suivant.
# Variables : $NtlSource, $NtlImage, $NtlSwmPattern, $NtlIndex, $NtlTarget, $NtlTemporaryName, $NtlCompression, $NtlBootable (édition de démarrage
# de sa source), $NtlCheckIntegrity, $NtlFirst.
if ($NtlFirst) {
    Remove-NtlikeFile -Path $NtlTarget
    New-NtlikeDirectory -Path (Split-Path -Parent $NtlTarget)
}
$NtlArguments = '/Export-Image ' + (Format-NtlikeDismOption -Name 'SourceImageFile' -Value (Resolve-NtlikeSource -Number $NtlSource -Path $NtlImage))
if ($NtlSwmPattern) { $NtlArguments += ' ' + (Format-NtlikeDismOption -Name 'SWMFile' -Value (Resolve-NtlikeSource -Number $NtlSource -Path $NtlSwmPattern)) }
$NtlArguments += ' /SourceIndex:' + $NtlIndex + ' ' + (Format-NtlikeDismOption -Name 'DestinationImageFile' -Value $NtlTarget)
if ($NtlTemporaryName) { $NtlArguments += ' ' + (Format-NtlikeDismOption -Name 'DestinationName' -Value $NtlTemporaryName) }
$NtlArguments += ' /Compress:' + $NtlCompression
if ($NtlBootable) { $NtlArguments += ' /Bootable' }
if ($NtlCheckIntegrity) { $NtlArguments += ' /CheckIntegrity' }
Invoke-NtlikeDism -Arguments $NtlArguments | Out-Null
