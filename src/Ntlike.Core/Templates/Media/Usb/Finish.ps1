# --- Clé USB : étiquette définitive, une fois tout écrit ---
# Variables : $NtlLabel, $NtlAsciiLabel (si FAT32 refuse les accents).

$NtlStateData = Read-NtlikeUsbState
Assert-NtlikeUsbLetters $NtlStateData
$NtlLetters = @(@($NtlStateData.data, $NtlStateData.boot) | Where-Object { $_ })
foreach ($NtlLetter in $NtlLetters) { Write-VolumeCache -DriveLetter $NtlLetter -ErrorAction SilentlyContinue | Out-Null }
foreach ($NtlLetter in $NtlLetters) {
    try { Set-Volume -DriveLetter $NtlLetter -NewFileSystemLabel $NtlLabel -ErrorAction Stop }
    catch {
        if ($NtlLabel -ceq $NtlAsciiLabel) { throw }
        Set-Volume -DriveLetter $NtlLetter -NewFileSystemLabel $NtlAsciiLabel -ErrorAction Stop
        Write-NtlikeUsbWarning "Étiquette adaptée : $NtlAsciiLabel"
    }
}
foreach ($NtlLetter in $NtlLetters) { Write-VolumeCache -DriveLetter $NtlLetter -ErrorAction SilentlyContinue | Out-Null }
Close-NtlikeUsbSource
Write-Host ('Clé prête : {0}' -f (($NtlLetters | ForEach-Object { $_ + ':' }) -join ', '))
