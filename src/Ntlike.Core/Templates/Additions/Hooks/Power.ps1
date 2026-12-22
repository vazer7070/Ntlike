$ntlTool = Join-Path $env:SystemRoot 'System32\powercfg.exe'
function Invoke-NtlikePower {
    param([string]$Arguments)
    $null = Invoke-NtlikeProcess -FilePath $ntlTool -ArgumentList $Arguments -SuccessExitCodes 0 -TimeoutMinutes 2
}
if ($ntlPower.File) {
    $ntlFile = Join-Path $NtlikeRoot ('Additions\' + $ntlPower.File)
    try { Invoke-NtlikePower -Arguments ('/import "' + $ntlFile + '" ' + $ntlPower.Scheme) }
    finally { Remove-Item -LiteralPath $ntlFile -Force -ErrorAction SilentlyContinue }
    Invoke-NtlikePower -Arguments ('/setactive ' + $ntlPower.Scheme)
}
elseif ($ntlPower.Scheme) {
    try { Invoke-NtlikePower -Arguments ('/setactive ' + $ntlPower.Scheme) }
    catch {
        # Mode absent (performances optimales, poste en veille moderne) : créé d'après le modèle de Windows.
        Invoke-NtlikePower -Arguments ('/duplicatescheme ' + $ntlPower.Scheme + ' ' + $ntlPower.Copy)
        Invoke-NtlikePower -Arguments ('/setactive ' + $ntlPower.Copy)
    }
}
foreach ($ntlChange in $ntlPower.Changes) { Invoke-NtlikePower -Arguments ('/change ' + $ntlChange) }
if ($ntlPower.Hibernate) {
    try { Invoke-NtlikePower -Arguments ('/hibernate ' + $ntlPower.Hibernate) }
    catch { Write-NtlikeLog -Message ('Veille prolongée inchangée (matériel ou machine virtuelle) : ' + $_.Exception.Message) -Level Warning }
}
