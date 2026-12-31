$ntlErrors = @()
$ntlShared = $false
$ntlSystem = Join-Path $env:SystemRoot 'System32'
foreach ($ntlItem in $ntlPrinters) {
    try {
        if ($ntlItem.Shared) {
            # Connexion de l'ordinateur : présente pour chaque utilisateur à l'ouverture de session.
            $null = Invoke-NtlikeProcess -FilePath (Join-Path $ntlSystem 'rundll32.exe') -ArgumentList ('printui.dll,PrintUIEntry /q /ga /n"' + $ntlItem.Name + '"') -SuccessExitCodes 0 -TimeoutMinutes 5
            $ntlShared = $true
        }
        else {
            if ($ntlItem.Inf) {
                $ntlInf = Join-Path $NtlikeRoot ('Additions\Printers\' + $ntlItem.Inf)
                # Avant Windows 10 1607, pnputil n'a que ses anciennes options.
                $ntlOptions = '/add-driver "' + $ntlInf + '" /install'
                if ([Environment]::OSVersion.Version.Build -lt 14393) { $ntlOptions = '-i -a "' + $ntlInf + '"' }
                $null = Invoke-NtlikeProcess -FilePath (Join-Path $ntlSystem 'pnputil.exe') -ArgumentList $ntlOptions -SuccessExitCodes 0, 259, 3010 -TimeoutMinutes 10
            }
            if (-not (Get-PrinterDriver -Name $ntlItem.Driver -ErrorAction SilentlyContinue)) {
                Add-PrinterDriver -Name $ntlItem.Driver -ErrorAction Stop
            }
            $ntlPort = 'IP_' + $ntlItem.Address
            if (-not (Get-PrinterPort -Name $ntlPort -ErrorAction SilentlyContinue)) {
                Add-PrinterPort -Name $ntlPort -PrinterHostAddress $ntlItem.Address -ErrorAction Stop
            }
            if (-not (Get-Printer -Name $ntlItem.Name -ErrorAction SilentlyContinue)) {
                Add-Printer -Name $ntlItem.Name -DriverName $ntlItem.Driver -PortName $ntlPort -ErrorAction Stop
            }
        }
        Write-NtlikeLog -Message ('Imprimante ajoutée : ' + $ntlItem.Name)
    }
    catch {
        $ntlErrors += $ntlItem.Name + ' : ' + $_.Exception.Message
    }
}
if ($ntlShared) { Restart-Service -Name Spooler -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath (Join-Path $NtlikeRoot 'Additions\Printers') -Recurse -Force -ErrorAction SilentlyContinue
if ($ntlErrors.Count -gt 0) { throw ('Imprimantes non ajoutées : ' + ($ntlErrors -join ' ; ')) }
