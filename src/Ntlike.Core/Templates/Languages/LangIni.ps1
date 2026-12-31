# --- Langues du support : lang.ini, d'après l'édition, puis les langues des autres éditions ---
# $NtlMedia : support ; $NtlLanguages : langues de toutes les éditions.

$NtlCode = Invoke-NtlikeDism ('/Gen-LangINI /Distribution:{0}' -f (ConvertTo-NtlikeArgument $NtlMedia))
if (-not (Test-NtlikeDismSuccess $NtlCode)) { throw ('lang.ini : DISM, code {0}.' -f (Format-NtlikeCode $NtlCode)) }
$NtlIni = Join-Path (Join-Path $NtlMedia 'sources') 'lang.ini'
$NtlReader = New-Object System.IO.StreamReader($NtlIni, [System.Text.Encoding]::ASCII, $true)
try { $NtlText = $NtlReader.ReadToEnd(); $NtlEncoding = $NtlReader.CurrentEncoding }
finally { $NtlReader.Dispose() }
$NtlLines = New-Object System.Collections.ArrayList
$NtlLast = -1
$NtlKnown = @()
$NtlInside = $false
foreach ($NtlLine in ($NtlText.TrimEnd() -split '\r?\n')) {
    [void]$NtlLines.Add($NtlLine)
    if ($NtlLine -match '^\s*\[') { $NtlInside = $NtlLine -match '^\s*\[Available UI Languages\]'; if ($NtlInside) { $NtlLast = $NtlLines.Count - 1 } }
    elseif ($NtlInside -and $NtlLine -match '^\s*([A-Za-z0-9-]+)\s*=') { $NtlKnown += $Matches[1]; $NtlLast = $NtlLines.Count - 1 }
}
if ($NtlLast -lt 0) { throw 'lang.ini : section des langues absente.' }
foreach ($NtlLanguage in $NtlLanguages) {
    if ($NtlKnown -contains $NtlLanguage) { continue }
    # 3 : langue par défaut ; 0 : autre langue disponible.
    $NtlLast++
    $NtlLines.Insert($NtlLast, ('{0} = 0' -f $NtlLanguage))
}
[System.IO.File]::SetAttributes($NtlIni, [System.IO.FileAttributes]::Normal)
[System.IO.File]::WriteAllText($NtlIni, (($NtlLines -join "`r`n") + "`r`n"), $NtlEncoding)
Write-Host ($NtlLines -join "`n")
$NtlCode = Repair-NtlikeSetupLanguage -Media $NtlMedia
if (-not (Test-NtlikeDismSuccess $NtlCode)) { Write-Warning ('Langue au démarrage du programme d''installation refusée (DISM : {0})' -f (Format-NtlikeCode $NtlCode)) }
