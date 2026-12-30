# Découpe l'image en parties .swm.
# Variables : $NtlSource (ou -1), $NtlImage, $NtlTarget (première partie), $NtlPartMb, $NtlCheckIntegrity, $NtlDelete (image provisoire).
$NtlFrom = $NtlImage
if ($NtlSource -ge 0) { $NtlFrom = Resolve-NtlikeSource -Number $NtlSource -Path $NtlImage }
New-NtlikeDirectory -Path (Split-Path -Parent $NtlTarget)
$NtlArguments = '/Split-Image ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlFrom) + ' ' + (Format-NtlikeDismOption -Name 'SWMFile' -Value $NtlTarget) + ' /FileSize:' + $NtlPartMb
if ($NtlCheckIntegrity) { $NtlArguments += ' /CheckIntegrity' }
Invoke-NtlikeDism -Arguments $NtlArguments | Out-Null
if ($NtlDelete) { Remove-NtlikeFile -Path $NtlFrom }
