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
if (@($NtlLetters | Where-Object { [System.IO.File]::Exists((Join-Path (Get-NtlikeUsbRoot $_) 'autounattend.xml')) }).Count -gt 0) {
    # L'installation de Windows ne cherche ce fichier que sur les supports amovibles. Un SSD USB n'en est pas un.
    $NtlVolume = $null
    try { $NtlVolume = Get-Volume -DriveLetter $NtlStateData.boot -ErrorAction Stop } catch { Write-Verbose $_.Exception.Message }
    if ($NtlVolume -and [string]$NtlVolume.DriveType -eq 'Fixed') { Write-NtlikeUsbWarning 'Windows voit ce disque comme fixe : son installation n''y lira peut-être pas autounattend.xml.' }
}
Close-NtlikeUsbSource
Write-Host ('Clé prête : {0}' -f (($NtlLetters | ForEach-Object { $_ + ':' }) -join ', '))
