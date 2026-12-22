$ntlFolder = Join-Path $NtlikeRoot 'Additions\Policies'
$ntlSystem = Join-Path $env:SystemRoot 'System32'
$ntlErrors = @()
foreach ($ntlItem in $ntlFiles) {
    $ntlFile = Join-Path $ntlFolder $ntlItem.File
    try {
        if ($ntlItem.Kind -eq 'Audit') {
            $null = Invoke-NtlikeProcess -FilePath (Join-Path $ntlSystem 'auditpol.exe') -ArgumentList ('/restore /file:"' + $ntlFile + '"') -SuccessExitCodes 0 -TimeoutMinutes 5
        }
        else {
            # Code 3 : appliqué avec des avertissements (compte ou service absent).
            $null = Invoke-NtlikeProcess -FilePath (Join-Path $ntlSystem 'secedit.exe') -ArgumentList ('/configure /db "' + $ntlFile + '.sdb" /cfg "' + $ntlFile + '" /overwrite /quiet') -SuccessExitCodes 0, 3 -TimeoutMinutes 10
        }
        Write-NtlikeLog -Message ('Stratégie appliquée : ' + $ntlItem.Label)
    }
    catch {
        $ntlErrors += $ntlItem.Label + ' : ' + $_.Exception.Message
    }
}
Remove-Item -LiteralPath $ntlFolder -Recurse -Force -ErrorAction SilentlyContinue
if ($ntlErrors.Count -gt 0) { throw ('Stratégies non appliquées : ' + ($ntlErrors -join ' ; ')) }
