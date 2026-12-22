# --- Détache et supprime un disque virtuel provisoire resté après un échec ou une annulation ---
if (Test-Path -LiteralPath $NtlWorkPath) {
    try { Dismount-DiskImage -ImagePath $NtlWorkPath -ErrorAction Stop | Out-Null } catch { Write-Host $_.Exception.Message }
    Remove-Item -LiteralPath $NtlWorkPath -Force
}
