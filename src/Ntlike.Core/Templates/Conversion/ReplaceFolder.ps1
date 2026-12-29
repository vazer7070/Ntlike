# Le support complet prend sa place ; le dossier remplacé est mis de côté, puis remis si quelque chose échoue.
# Variables : $NtlWork, $NtlDestination.
$NtlAside = $NtlDestination + '.ntlike-ancien'
if (Test-Path -LiteralPath $NtlAside) { throw "Un dossier mis de côté est resté : $NtlAside" }
$NtlHad = Test-Path -LiteralPath $NtlDestination -PathType Container
if ($NtlHad) { Move-Item -LiteralPath $NtlDestination -Destination $NtlAside -ErrorAction Stop }
try { Move-Item -LiteralPath $NtlWork -Destination $NtlDestination -ErrorAction Stop }
catch {
    if ($NtlHad) { Move-Item -LiteralPath $NtlAside -Destination $NtlDestination }
    throw ('Le support n''a pas pris sa place, rien n''a changé : ' + $_.Exception.Message)
}
if ($NtlHad) { Remove-Item -LiteralPath $NtlAside -Recurse -Force }
Write-Host ('Support : ' + $NtlDestination)
