# Nettoyage définitif du magasin de composants, lancé par une tâche planifiée jusqu'à ce qu'il aboutisse.
$ErrorActionPreference = 'Stop'
$log = '@LOG@'
$key = 'HKLM:\SOFTWARE\NTLike\ResetBase'
function Write-Line([string]$Text) {
    Add-Content -LiteralPath $log -Value ('{0:yyyy-MM-dd HH:mm:ss} {1}' -f (Get-Date), $Text) -Encoding UTF8
}
function Remove-Task {
    Unregister-ScheduledTask -TaskPath '\NTLike\' -TaskName 'ResetBase' -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $key -Recurse -Force -ErrorAction SilentlyContinue
}
try {
    $setup = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup'
    if (($setup.SystemSetupInProgress -ne 0) -or ($setup.OOBEInProgress -eq 1)) { exit 0 }
    if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') {
        Write-Line 'Redémarrage en attente : nettoyage remis au prochain démarrage.'
        exit 0
    }
    if (-not (Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
    $tries = 1 + [int](Get-ItemProperty -LiteralPath $key -Name 'Tries' -ErrorAction SilentlyContinue).Tries
    $null = New-ItemProperty -LiteralPath $key -Name 'Tries' -Value $tries -PropertyType DWord -Force
    if ($tries -gt 5) {
        Write-Line 'Abandon après cinq essais.'
        Remove-Task
        exit 0
    }
    Write-Line ('dism.exe /Online /Cleanup-Image /StartComponentCleanup /ResetBase (essai {0})' -f $tries)
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:SystemRoot 'System32\dism.exe'
    $start.Arguments = '/Online /English /Quiet /NoRestart /Cleanup-Image /StartComponentCleanup /ResetBase'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $process = [System.Diagnostics.Process]::Start($start)
    try { $process.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
    $process.WaitForExit()
    $code = $process.ExitCode
    if (($code -eq 0) -or ($code -eq 3010)) {
        Write-Line 'Terminé.'
        Remove-Task
    }
    else {
        Write-Line ('Échec (0x{0:X8}) : nouvel essai au prochain démarrage.' -f $code)
    }
}
catch {
    Write-Line $_.Exception.Message
}
