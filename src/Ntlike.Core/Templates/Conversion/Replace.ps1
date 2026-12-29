# Le résultat relu prend sa place ; ce qu'il remplace est mis de côté, puis remis si quelque chose échoue.
# Variables : $NtlPlace (résultat : fichier ou support), $NtlWork (dossier du résultat), $NtlDestination (premier fichier), $NtlOverwrite, $NtlRemove
# (fichiers remplacés sous un autre nom).
Add-NtlikeWimType
$NtlFolder = Split-Path -Parent $NtlDestination
$NtlNew = @(Get-ChildItem -LiteralPath $NtlWork -Force -File | Sort-Object Name | ForEach-Object { , @($_.FullName, (Join-Path $NtlFolder $_.Name)) })
if ($NtlNew.Count -eq 0) { throw "Aucun résultat dans $NtlWork" }
$NtlOld = @()
if (Test-Path -LiteralPath $NtlDestination -PathType Leaf) { $NtlOld += @(Get-NtlikeSplitParts -Path $NtlDestination -SameName) }
foreach ($NtlFile in @($NtlRemove) + @($NtlNew | ForEach-Object { $_[1] })) {
    if ($NtlFile -and (Test-Path -LiteralPath $NtlFile -PathType Leaf)) { $NtlOld += $NtlFile }
}
$NtlOld = @($NtlOld | ForEach-Object { Split-Path -Leaf $_ } | Sort-Object -Unique | ForEach-Object { Join-Path $NtlFolder $_ })
if ($NtlOld.Count -gt 0 -and -not $NtlOverwrite) { throw ('Le fichier existe déjà : ' + $NtlOld[0]) }
Set-NtlikeResult -Place $NtlPlace -Old $NtlOld -New $NtlNew
Remove-Item -LiteralPath $NtlWork -Recurse -Force -ErrorAction SilentlyContinue
foreach ($NtlPair in $NtlNew) { Write-Host ('{0} ({1:N2} Go)' -f $NtlPair[1], ((Get-Item -LiteralPath $NtlPair[1] -Force).Length / 1GB)) }
