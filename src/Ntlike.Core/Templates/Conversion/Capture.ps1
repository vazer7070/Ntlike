# Capture le Windows d'un disque virtuel ouvert en lecture seule.
# Variables : $NtlSource, $NtlTarget, $NtlTemporaryName, $NtlCompression, $NtlCheckIntegrity.
Remove-NtlikeFile -Path $NtlTarget
New-NtlikeDirectory -Path (Split-Path -Parent $NtlTarget)
$NtlArguments = '/Capture-Image ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlTarget) + ' ' + (Format-NtlikeDismOption -Name 'CaptureDir' -Value (Resolve-NtlikeSource -Number $NtlSource -Path ''))
$NtlArguments += ' ' + (Format-NtlikeDismOption -Name 'Name' -Value $NtlTemporaryName) + ' /Compress:' + $NtlCompression
if ($NtlCheckIntegrity) { $NtlArguments += ' /CheckIntegrity' }
Invoke-NtlikeDism -Arguments $NtlArguments | Out-Null
