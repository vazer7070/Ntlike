# WinSxS réduit à ce que Windows charge en fonctionnement : manifestes, catalogues, pile de maintenance, démarrage et
# assemblys partagés (contrôles communs, GDI+, bibliothèques Visual C++). Les autres fichiers de Windows sont des liens
# physiques, qui restent en place dans System32 et ailleurs.
$store = Join-Path (Join-Path $mount 'Windows') 'WinSxS'
if (-not (Test-Path -LiteralPath $store -PathType Container)) {
    throw 'Dossier WinSxS introuvable dans l''image.'
}
$items = @(Get-ChildItem -LiteralPath $store -Force)
$wanted = @($items | Where-Object {
        $name = $_.Name
        @($keep | Where-Object { $name -like $_ }).Count -gt 0
    } | ForEach-Object { $_.Name })
foreach ($pattern in $required) {
    if (@($wanted | Where-Object { $_ -like $pattern }).Count -eq 0) {
        throw ('Magasin de composants non reconnu (' + $pattern + ' absent) : rien n''est supprimé.')
    }
}
$removed = 0
$failed = 0
foreach ($item in $items) {
    if ($wanted -contains $item.Name) {
        continue
    }
    try {
        [void](Remove-NtlItem -Path $item.FullName)
        $removed++
    }
    catch {
        $failed++
        if ($failed -le 5) {
            Write-NtlWarning ($item.Name + ' : ' + $_.Exception.GetBaseException().Message)
        }
    }
}
if ($failed -gt 5) {
    Write-NtlWarning ([string]$failed + ' éléments de WinSxS n''ont pas pu être supprimés.')
}
Write-NtlLine ([string]$removed + ' éléments retirés, ' + $wanted.Count + ' conservés.')
