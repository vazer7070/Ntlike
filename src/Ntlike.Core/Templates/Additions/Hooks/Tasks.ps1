$ntlFolder = Join-Path $NtlikeRoot 'Additions\Tasks'
$ntlErrors = @()
foreach ($ntlItem in $ntlTasks) {
    try {
        # La déclaration XML est retirée : elle annonce un codage qui n'est plus celui de la chaîne.
        $ntlXml = [System.IO.File]::ReadAllText((Join-Path $ntlFolder $ntlItem.File)) -replace '^\s*<\?xml[^>]*\?>\s*', ''
        $null = Register-ScheduledTask -TaskPath $ntlItem.Folder -TaskName $ntlItem.Name -Xml $ntlXml -Force -ErrorAction Stop
        Write-NtlikeLog -Message ('Tâche créée : ' + $ntlItem.Folder + $ntlItem.Name)
    }
    catch {
        $ntlErrors += $ntlItem.Folder + $ntlItem.Name + ' : ' + $_.Exception.Message
    }
}
Remove-Item -LiteralPath $ntlFolder -Recurse -Force -ErrorAction SilentlyContinue
if ($ntlErrors.Count -gt 0) { throw ('Tâches non créées : ' + ($ntlErrors -join ' ; ')) }
