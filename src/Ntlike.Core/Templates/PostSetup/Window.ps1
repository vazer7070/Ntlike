# =============================================================================
# Bibliothèque NTLike : exécution sans fenêtre dans la session d'un utilisateur (Windows PowerShell 4.0 et suivants).
#
# PowerShell applique lui-même -WindowStyle Hidden, une fois sa console créée. Quand Windows Terminal est le terminal par défaut
# (Windows 11), cette fenêtre n'est pas masquée mais réduite : elle reste dans la barre des tâches aussi longtemps que le script.
# Un script lancé par l'Explorateur ou par le planificateur de tâches dans une session se relance donc sans fenêtre et s'arrête.
# Ce fichier sert aussi au script des lecteurs réseau.
# =============================================================================

function Start-NtlikeWithoutWindow {
    # Relance un script avec ces paramètres et -NoWindow, qui dit au nouveau processus de faire le travail. Renvoie $false si Windows
    # le refuse : le travail se fait alors ici.
    param([Parameter(Mandatory = $true)][string]$Path, [string]$Arguments)

    try {
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = (Get-Process -Id $PID).Path
        $start.Arguments = ('-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}" {1} -NoWindow' -f $Path, $Arguments)
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $process = [System.Diagnostics.Process]::Start($start)
        $process.Dispose()
        return $true
    }
    catch {
        return $false
    }
}
