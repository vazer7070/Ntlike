$ntlFolder = Join-Path $NtlikeRoot 'Additions\Wifi'
try {
    if (-not (Get-Service -Name WlanSvc -ErrorAction SilentlyContinue)) {
        Write-NtlikeLog -Message 'Profils Wi-Fi ignorés : service WLAN absent.' -Level Warning
    }
    else {
        Start-Service -Name WlanSvc -ErrorAction SilentlyContinue
        foreach ($ntlItem in $ntlProfiles) {
            $ntlFile = Join-Path $ntlFolder $ntlItem.File
            try {
                $null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\netsh.exe') -ArgumentList ('wlan add profile filename="' + $ntlFile + '" user=all') -SuccessExitCodes 0 -TimeoutMinutes 2
                Write-NtlikeLog -Message ('Profil Wi-Fi ajouté : ' + $ntlItem.Label)
            }
            catch {
                Write-NtlikeLog -Message ('Profil Wi-Fi non ajouté (carte absente ou profil refusé) : ' + $ntlItem.Label + '. ' + $_.Exception.Message) -Level Warning
            }
        }
    }
}
finally {
    Remove-Item -LiteralPath $ntlFolder -Recurse -Force -ErrorAction SilentlyContinue
}
