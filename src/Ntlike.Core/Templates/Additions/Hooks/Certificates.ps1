$ntlFolder = Join-Path $NtlikeRoot 'Additions\Certificates'
$ntlErrors = @()
try {
    foreach ($ntlItem in $ntlCertificates) {
        $ntlFile = Join-Path $ntlFolder $ntlItem.File
        try {
            if ($ntlItem.Pfx) {
                $ntlImport = @{ FilePath = $ntlFile; CertStoreLocation = 'Cert:\LocalMachine\' + $ntlItem.Store; ErrorAction = 'Stop' }
                if ($ntlItem.Password) { $ntlImport.Password = [System.Net.NetworkCredential]::new('', $ntlItem.Password).SecurePassword }
                $null = Import-PfxCertificate @ntlImport
            }
            else {
                $null = Import-Certificate -FilePath $ntlFile -CertStoreLocation ('Cert:\LocalMachine\' + $ntlItem.Store) -ErrorAction Stop
            }
            Write-NtlikeLog -Message ('Certificat importé : ' + $ntlItem.Label)
        }
        catch {
            $ntlErrors += $ntlItem.Label + ' : ' + $_.Exception.Message
        }
    }
}
finally {
    Remove-Item -LiteralPath $ntlFolder -Recurse -Force -ErrorAction SilentlyContinue
}
if ($ntlErrors.Count -gt 0) { throw ('Certificats non importés : ' + ($ntlErrors -join ' ; ')) }
