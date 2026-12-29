# Le résultat relu prend sa place ; ce qu'il remplace est mis de côté, puis remis si quelque chose échoue.
# Variables : $NtlWork (dossier du résultat), $NtlDestination (premier fichier), $NtlOverwrite, $NtlRemove (fichiers remplacés sous un autre nom).
Add-NtlikeWimType
$NtlFolder = Split-Path -Parent $NtlDestination
$NtlAside = Join-Path $NtlWork 'ancien'
$NtlNew = @(Get-ChildItem -LiteralPath $NtlWork -Force -File | Sort-Object Name)
if ($NtlNew.Count -eq 0) { throw "Aucun résultat dans $NtlWork" }
$NtlOld = @()
if (Test-Path -LiteralPath $NtlDestination -PathType Leaf) { $NtlOld += @(Get-NtlikeSplitParts -Path $NtlDestination) }
foreach ($NtlFile in @($NtlRemove) + @($NtlNew | ForEach-Object { Join-Path $NtlFolder $_.Name })) {
    if ($NtlFile -and (Test-Path -LiteralPath $NtlFile -PathType Leaf)) { $NtlOld += (Get-Item -LiteralPath $NtlFile -Force).FullName }
}
$NtlOld = @($NtlOld | Sort-Object -Unique)
if ($NtlOld.Count -gt 0 -and -not $NtlOverwrite) { throw ('Le fichier existe déjà : ' + $NtlOld[0]) }
$NtlMoved = @()
$NtlPlaced = @()
try {
    New-Item -ItemType Directory -Force -Path $NtlAside | Out-Null
    foreach ($NtlFile in $NtlOld) {
        $NtlKept = Join-Path $NtlAside (Split-Path -Leaf $NtlFile)
        (Get-Item -LiteralPath $NtlFile -Force).IsReadOnly = $false
        Move-Item -LiteralPath $NtlFile -Destination $NtlKept -ErrorAction Stop
        $NtlMoved += , @($NtlKept, $NtlFile)
    }
    foreach ($NtlFile in $NtlNew) {
        $NtlFinal = Join-Path $NtlFolder $NtlFile.Name
        Move-Item -LiteralPath $NtlFile.FullName -Destination $NtlFinal -ErrorAction Stop
        $NtlPlaced += $NtlFinal
    }
}
catch {
    $NtlReason = $_.Exception.Message
    foreach ($NtlFile in $NtlPlaced) { Remove-Item -LiteralPath $NtlFile -Force -ErrorAction SilentlyContinue }
    foreach ($NtlPair in $NtlMoved) { Move-Item -LiteralPath $NtlPair[0] -Destination $NtlPair[1] -Force }
    throw ('Le résultat n''a pas pris sa place, rien n''a changé : ' + $NtlReason)
}
Remove-Item -LiteralPath $NtlWork -Recurse -Force
foreach ($NtlFile in $NtlPlaced) { Write-Host ('{0} ({1:N2} Go)' -f $NtlFile, ((Get-Item -LiteralPath $NtlFile).Length / 1GB)) }
