# --- Clé USB : démarrage BIOS (code d'amorçage Windows) et contrôle des fichiers de démarrage ---
# Variables : $NtlBios, $NtlLinux, $NtlBootsect (emplacements possibles de bootsect.exe, hors du support).

$NtlStateData = Read-NtlikeUsbState
Assert-NtlikeUsbLetters $NtlStateData
$NtlRoot = Get-NtlikeUsbRoot $NtlStateData.boot
$NtlEfi = Join-Path (Join-Path $NtlRoot 'efi') 'boot'
if (@(Get-ChildItem -LiteralPath $NtlEfi -Filter 'boot*.efi' -ErrorAction SilentlyContinue).Count -eq 0) {
    Write-NtlikeUsbWarning 'Pas de démarrage UEFI : efi\boot\boot*.efi est absent de l''image.'
}
if ($NtlBios -and $NtlLinux) { Write-NtlikeUsbWarning 'Pas de démarrage BIOS : seule la copie brute l''a.' }
elseif ($NtlBios) {
    if (-not [System.IO.File]::Exists((Join-Path $NtlRoot 'bootmgr'))) { Write-NtlikeUsbWarning 'Pas de démarrage BIOS : bootmgr est absent de l''image.' }
    else {
        $NtlTools = @((Join-Path (Join-Path $NtlStateData.source 'boot') 'bootsect.exe')) + @($NtlBootsect) + (Join-Path $env:SystemRoot 'System32\bootsect.exe')
        $NtlTools = @($NtlTools | Where-Object { $_ -and [System.IO.File]::Exists($_) })
        $NtlWritten = $false
        $NtlReason = 'bootsect.exe est introuvable.'
        foreach ($NtlTool in $NtlTools) {
            try { $NtlCode = Invoke-NtlikeProcess -FilePath $NtlTool -Arguments ('/nt60 {0}: /force /mbr' -f $NtlStateData.boot) }
            catch { $NtlReason = $_.Exception.Message; continue }
            if ($NtlCode -eq 0) { $NtlWritten = $true; break }
            $NtlReason = "bootsect, code $NtlCode."
        }
        if (-not $NtlWritten) { Write-NtlikeUsbWarning "Pas de démarrage BIOS : $NtlReason" }
    }
}
