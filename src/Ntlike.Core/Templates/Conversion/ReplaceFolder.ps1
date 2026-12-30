# Le support complet prend sa place ; le dossier remplacé est mis de côté, puis remis si quelque chose échoue.
# Variables : $NtlWork, $NtlDestination.
$NtlOld = @()
if (Test-Path -LiteralPath $NtlDestination -PathType Container) { $NtlOld = @($NtlDestination) }
Set-NtlikeResult -Place $NtlDestination -Old $NtlOld -New @(, @($NtlWork, $NtlDestination))
Write-Host ('Support : ' + $NtlDestination)
