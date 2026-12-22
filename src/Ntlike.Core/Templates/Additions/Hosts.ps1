# Ajoute des noms au fichier hosts de l'image ; les lignes existantes sont conservées.
$path = [System.IO.Path]::Combine($NtlMount, 'Windows', 'System32', 'drivers', 'etc', 'hosts')
$text = ''
if ([System.IO.File]::Exists($path)) { $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::Default) }
$known = @{}
foreach ($line in ($text -split '\r?\n')) {
    $fields = @(($line -replace '#.*$', '').Trim() -split '\s+' | Where-Object { $_ })
    for ($i = 1; $i -lt $fields.Count; $i++) { $known[($fields[0] + ' ' + $fields[$i]).ToLowerInvariant()] = $true }
}
$added = New-Object System.Collections.Generic.List[string]
foreach ($entry in $NtlHosts) {
    if (-not $known.ContainsKey(($entry.Address + ' ' + $entry.Name).ToLowerInvariant())) {
        $added.Add($entry.Address + "`t" + $entry.Name)
    }
}
if ($added.Count -eq 0) {
    Write-Host 'Fichier hosts : noms déjà présents.'
    return
}
if ($text.Length -gt 0 -and -not $text.EndsWith("`n")) { $text += "`r`n" }
$text += ($added -join "`r`n") + "`r`n"
Write-NtlikeBytes -Path $path -Bytes ([System.Text.Encoding]::Default.GetBytes($text))
Write-Host ('Fichier hosts : ' + $added.Count + ' ligne(s) ajoutée(s).')
