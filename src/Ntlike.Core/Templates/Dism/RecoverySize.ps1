# Compare la partition de récupération demandée avec Winre.wim tel qu'il vient d'être remis dans l'image.
# Variables : $NtlWinRe, $NtlFreeMb (place libre que Microsoft demande pour ses mises à jour), $NtlPartitionMb (0 : aucune partition demandée),
# $NtlPlaces (où elle l'est), $NtlSizeFile (taille que les disques virtuels prennent, ou $null).
$size = [int][math]::Ceiling((Get-Item -LiteralPath $NtlWinRe -Force).Length / 1MB)
$need = $size + $NtlFreeMb
Write-Host ('Winre.wim : ' + $size + ' Mo ; partition de récupération nécessaire : ' + $need + ' Mo.')
if ($NtlSizeFile) {
    # Un disque virtuel peut recevoir n'importe quelle édition : la plus grande compte.
    $known = 0
    if (Test-Path -LiteralPath $NtlSizeFile -PathType Leaf) { $known = [int][System.IO.File]::ReadAllText($NtlSizeFile) }
    if ($need -gt $known) {
        New-NtlikeDirectory -Path ([System.IO.Path]::GetDirectoryName($NtlSizeFile))
        [System.IO.File]::WriteAllText($NtlSizeFile, [string]$need)
    }
}
if ($NtlPartitionMb -gt 0 -and $need -gt $NtlPartitionMb) {
    Write-Warning ('Partition de récupération de ' + $NtlPartitionMb + ' Mo (' + $NtlPlaces + ') : indiquez ' + $need + ' Mo, WinRE en fait ' + $size + '.')
    Write-Host ('##ntlike report {"section":"deployment","status":"info","name":"Partition de récupération trop petite : ' + $NtlPartitionMb + ' Mo","detail":"' +
        $need + ' Mo nécessaires : Winre.wim en fait ' + $size + ', et ses mises à jour demandent ' + $NtlFreeMb + ' Mo libres"}')
}
