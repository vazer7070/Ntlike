# Relit le résultat avant qu'il prenne sa place.
# Variables : $NtlTarget, $NtlEditions (Name, DisplayName, Flags, Architecture, Build, Bytes ; $null = non vérifié), $NtlParts (jeu découpé),
# $NtlCheckIntegrity.
Add-NtlikeWimType
if (-not (Test-Path -LiteralPath $NtlTarget -PathType Leaf)) { throw "Le résultat n'a pas été écrit : $NtlTarget" }
$NtlWim = [Ntlike.WimFormat.WimContainer]::Read($NtlTarget)
$NtlFiles = @(Get-NtlikeSplitParts -Path $NtlTarget)
if ($NtlWim.IsSplit -and $NtlFiles.Count -ne $NtlWim.Parts) { throw ('Il manque des parties : {0} sur {1}.' -f $NtlFiles.Count, $NtlWim.Parts) }
$NtlImages = @([Ntlike.WimFormat.WimContainer]::Images($NtlWim.Xml))
if ($NtlImages.Count -ne $NtlEditions.Count -or $NtlWim.ImageCount -ne $NtlEditions.Count) { throw ('{0} édition(s) relue(s) au lieu de {1}.' -f $NtlImages.Count, $NtlEditions.Count) }
for ($NtlI = 0; $NtlI -lt $NtlEditions.Count; $NtlI++) {
    $NtlImage = $NtlImages[$NtlI]
    $NtlExpected = $NtlEditions[$NtlI]
    $NtlNumber = $NtlI + 1
    if ([Ntlike.WimFormat.WimContainer]::Index($NtlImage) -ne $NtlNumber) { throw "Numéro d'édition inattendu : $NtlNumber attendu." }
    foreach ($NtlField in @(@('Name', 'NAME'), @('DisplayName', 'DISPLAYNAME'), @('Flags', 'FLAGS'), @('Architecture', 'WINDOWS/ARCH'), @('Build', 'WINDOWS/VERSION/BUILD'))) {
        $NtlWanted = $NtlExpected.($NtlField[0])
        if ($null -eq $NtlWanted) { continue }
        $NtlFound = [string][Ntlike.WimFormat.WimContainer]::Value($NtlImage, $NtlField[1])
        if ($NtlFound.Trim() -cne ([string]$NtlWanted).Trim()) { throw ('Édition {0} : {1} vaut « {2} » au lieu de « {3} ».' -f $NtlNumber, $NtlField[1], $NtlFound, $NtlWanted) }
    }
    $NtlBytes = [string][Ntlike.WimFormat.WimContainer]::Value($NtlImage, 'TOTALBYTES')
    if ($null -ne $NtlExpected.Bytes -and $NtlBytes -ne [string]$NtlExpected.Bytes) {
        Write-NtlikeNotice ('Édition {0} : {1} octets au lieu de {2}.' -f $NtlNumber, $NtlBytes, $NtlExpected.Bytes)
    }
    Write-Host ('{0} : {1}' -f $NtlNumber, [Ntlike.WimFormat.WimContainer]::Value($NtlImage, 'NAME'))
}
if ($NtlCheckIntegrity) {
    $NtlProgress = [System.Action[double]] { param($percent) Write-Host ([string]::Format([cultureinfo]::InvariantCulture, '[ {0:F1}% ]', $percent)) }
    foreach ($NtlFile in $NtlFiles) {
        # Une image copiée n'a que la table de sa source, souvent aucune.
        if ([Ntlike.WimFormat.WimContainer]::AddIntegrity($NtlFile, $NtlProgress)) { Write-Host ('Table d''intégrité écrite : ' + (Split-Path -Leaf $NtlFile)) }
        $NtlStream = [System.IO.File]::Open($NtlFile, 'Open', 'Read', 'Read')
        try { $NtlIntact = [Ntlike.WimFormat.WimContainer]::CheckIntegrity($NtlStream, $NtlProgress) }
        finally { $NtlStream.Dispose() }
        if (-not $NtlIntact) { throw "Données abîmées : $NtlFile" }
    }
}
$NtlSize = [long](@($NtlFiles | ForEach-Object { (Get-Item -LiteralPath $_ -Force).Length }) | Measure-Object -Sum).Sum
Write-Host ('Résultat relu : {0} fichier(s), {1:N2} Go.' -f $NtlFiles.Count, ($NtlSize / 1GB))
