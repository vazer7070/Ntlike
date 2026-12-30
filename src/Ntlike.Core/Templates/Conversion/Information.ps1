# Écrit le nom, la description, ce que montre le programme d'installation et l'identifiant d'édition, sur le fichier en cours.
# Variables : $NtlTarget, $NtlEditions (Index, Values) ; une valeur $null garde l'ancienne, une valeur vide la retire.
Add-NtlikeWimType
$NtlIndexes = New-Object 'int[]' $NtlEditions.Count
$NtlValues = New-Object 'string[][]' $NtlEditions.Count
for ($NtlI = 0; $NtlI -lt $NtlEditions.Count; $NtlI++) {
    $NtlIndexes[$NtlI] = [int]$NtlEditions[$NtlI].Index
    $NtlRow = New-Object 'string[]' 5
    for ($NtlJ = 0; $NtlJ -lt 5; $NtlJ++) {
        # Un tableau de chaînes changerait $null en texte vide.
        if ($null -ne $NtlEditions[$NtlI].Values[$NtlJ]) { $NtlRow.SetValue([string]$NtlEditions[$NtlI].Values[$NtlJ], $NtlJ) }
    }
    $NtlValues.SetValue($NtlRow, $NtlI)
}
(Get-Item -LiteralPath $NtlTarget -Force).IsReadOnly = $false
[Ntlike.WimFormat.WimContainer]::SetInformation($NtlTarget, $NtlIndexes, $NtlValues)
Write-Host ('{0} édition(s) décrite(s).' -f $NtlEditions.Count)
