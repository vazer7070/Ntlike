$ntlTool = Join-Path $env:SystemRoot 'System32\powercfg.exe'
function Invoke-NtlikePower {
    param([string]$Arguments)
    $null = Invoke-NtlikeProcess -FilePath $ntlTool -ArgumentList $Arguments -SuccessExitCodes 0 -TimeoutMinutes 2
}
function Get-NtlikePowerPolicy {
    # Valeur imposée par une stratégie, que powercfg refuse de changer ; $null si le réglage est libre.
    param([string]$Name, [string]$Setting)
    $key = 'HKLM:\SOFTWARE\Policies\Microsoft\Power\PowerSettings'
    if ($Setting) { $key = $key + '\' + $Setting }
    $values = Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue
    if ($values -and $values.PSObject.Properties[$Name]) { return [string]$values.$Name }
    return $null
}
$ntlImposed = Get-NtlikePowerPolicy -Name 'ActivePowerScheme'
if ($ntlPower.File) {
    $ntlFile = Join-Path $NtlikeRoot ('Additions\' + $ntlPower.File)
    try { Invoke-NtlikePower -Arguments ('/import "' + $ntlFile + '" ' + $ntlPower.Scheme) }
    finally { Remove-Item -LiteralPath $ntlFile -Force -ErrorAction SilentlyContinue }
}
if ($ntlPower.Scheme -and $ntlImposed -and ($ntlImposed -ne $ntlPower.Scheme)) {
    Write-NtlikeLog -Message ('Mode d''alimentation imposé par une stratégie : ' + $ntlImposed) -Level Warning
}
elseif ($ntlPower.File) {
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
$ntlFailures = @()
foreach ($ntlChange in $ntlPower.Changes) {
    try { Invoke-NtlikePower -Arguments ('/change ' + $ntlChange) }
    catch {
        $ntlFailure = $_.Exception.Message
        $ntlSetting = $(if ($ntlChange -like 'monitor-*') { '3C0BC021-C8A8-4E07-A973-6B14CBCB2B7E' } else { '29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA' })
        $ntlValue = $(if ($ntlChange -like '*-ac *') { 'ACSettingIndex' } else { 'DCSettingIndex' })
        $ntlSeconds = Get-NtlikePowerPolicy -Name $ntlValue -Setting $ntlSetting
        if ($null -ne $ntlSeconds) {
            Write-NtlikeLog -Message ('Délai imposé par une stratégie : {0} s ({1}).' -f $ntlSeconds, $ntlChange) -Level Warning
        }
        elseif ($ntlImposed) { Write-NtlikeLog -Message ('Délai inchangé, le mode est imposé par une stratégie : ' + $ntlChange) -Level Warning }
        else { $ntlFailures += $ntlFailure }
    }
}
if ($ntlPower.Hibernate) {
    try { Invoke-NtlikePower -Arguments ('/hibernate ' + $ntlPower.Hibernate) }
    catch { Write-NtlikeLog -Message ('Veille prolongée inchangée (matériel ou machine virtuelle) : ' + $_.Exception.Message) -Level Warning }
}
if ($ntlFailures.Count -gt 0) { throw ($ntlFailures -join ' ; ') }
