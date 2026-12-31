# =============================================================================
# Bibliothèque NTLike de post-installation : lancement du rapport de l'ordinateur (Windows PowerShell 4.0 et suivants).
# =============================================================================

function Invoke-NtlikeReport {
    # Report.ps1 dans son propre processus, cinq minutes au plus : un rapport en échec n'arrête pas la post-installation.
    param([Parameter(Mandatory = $true)][string]$Trigger)
    $path = Join-Path (Join-Path $NtlikeRoot 'Report') 'Report.ps1'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { return }
    try {
        $arguments = '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" -Trigger {1}' -f $path, $Trigger
        $code = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList $arguments -SuccessExitCodes @(0) -RetryExitCodes @() -TimeoutMinutes 5 -NoThrow
        if ($code -ne 0) { Write-NtlikeLog -Message 'Rapport de l''ordinateur non écrit : voir Report.log.' -Level Warning }
    }
    catch { Write-NtlikeLog -Message ('Rapport de l''ordinateur : {0}' -f $_.Exception.Message) -Level Warning }
}

function Start-NtlikeReportTask {
    # Une phase vient de finir : le rapport est refait sans attendre la prochaine répétition de sa tâche.
    try { if (Get-ScheduledTask -TaskName 'Report' -TaskPath '\NTLike\' -ErrorAction SilentlyContinue) { Start-ScheduledTask -TaskName 'Report' -TaskPath '\NTLike\' -ErrorAction Stop } }
    catch { }
}
