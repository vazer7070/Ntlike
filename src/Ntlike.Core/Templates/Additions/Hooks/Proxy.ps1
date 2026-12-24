$ntlTool = Join-Path $env:SystemRoot 'System32\netsh.exe'
if ($ntlProxy.Server) {
    $ntlArguments = 'winhttp set proxy proxy-server="' + $ntlProxy.Server + '"'
    if ($ntlProxy.Exceptions) { $ntlArguments += ' bypass-list="' + $ntlProxy.Exceptions + '"' }
    $null = Invoke-NtlikeProcess -FilePath $ntlTool -ArgumentList $ntlArguments -SuccessExitCodes 0 -TimeoutMinutes 2
}
if ($ntlProxy.AutoConfigUrl) {
    # Windows 11 et Windows Server 2022 seulement ; avant, les services n'utilisent que le serveur.
    $ntlFile = Join-Path $NtlikeRoot 'proxy.json'
    try {
        [System.IO.File]::WriteAllText($ntlFile, $ntlProxy.Settings, (New-Object System.Text.UTF8Encoding($false)))
        $null = Invoke-NtlikeProcess -FilePath $ntlTool -ArgumentList ('winhttp set advproxy setting-scope=machine settings-file="' + $ntlFile + '"') -SuccessExitCodes 0 -TimeoutMinutes 2
    }
    catch { Write-NtlikeLog -Message ('Script de configuration ignoré par les services de Windows : ' + $_.Exception.Message) -Level Warning }
    finally { Remove-Item -LiteralPath $ntlFile -Force -ErrorAction SilentlyContinue }
}
