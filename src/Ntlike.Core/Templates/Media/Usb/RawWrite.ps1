# --- Clé USB : copie de l'image telle quelle ---
# Variables : $NtlSource, $NtlProtected (chemins à ne pas effacer).
# Le premier Mo, qui porte la table des partitions, reste à zéro et va dans un fichier : il est écrit après la relecture. Une copie interrompue
# ne laisse pas une clé qui semble bonne, et Windows ne répare pas la table d'une image plus petite que la clé avant la comparaison.

$NtlInput = $null
$NtlDevice = $null
$NtlHash = [System.Security.Cryptography.SHA256]::Create()
$NtlBuffer = New-Object byte[] (4MB)
$NtlShown = -1
try {
    $NtlInput = New-Object System.IO.FileStream($NtlSource, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
    [long]$NtlTotal = $NtlInput.Length
    Assert-NtlikeUsbImageSize $NtlTotal
    Assert-NtlikeUsbErasable (Get-NtlikePreparedUsbDisk)
    $NtlDevice = Open-NtlikeUsbDevice $true
    [long]$NtlDone = 0
    while ($NtlDone -lt $NtlTotal) {
        $NtlCount = [int][math]::Min([long]$NtlBuffer.Length, $NtlTotal - $NtlDone)
        Read-NtlikeUsbBlock $NtlInput $NtlBuffer $NtlCount
        [void]$NtlHash.TransformBlock($NtlBuffer, 0, $NtlCount, $null, 0)
        $NtlBlock = [int](Get-NtlikeUsbRound $NtlCount)
        [array]::Clear($NtlBuffer, $NtlCount, $NtlBlock - $NtlCount)
        if ($NtlDone -eq 0) {
            $NtlHead = New-Object byte[] ([int][math]::Min([long]1MB, $NtlBlock))
            [array]::Copy($NtlBuffer, $NtlHead, $NtlHead.Length)
            [array]::Clear($NtlBuffer, 0, $NtlHead.Length)
        }
        $NtlDevice.Write($NtlBuffer, 0, $NtlBlock)
        $NtlDone += $NtlCount
        $NtlPercent = [math]::Floor(1000.0 * $NtlDone / $NtlTotal) / 10
        if ($NtlPercent -gt $NtlShown) {
            $NtlShown = $NtlPercent
            Write-Host ('[{0}%]' -f $NtlPercent.ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture))
        }
    }
    $NtlDevice.Flush($true)
    [void]$NtlHash.TransformFinalBlock($NtlBuffer, 0, 0)
    $NtlSum = [System.BitConverter]::ToString($NtlHash.Hash).Replace('-', '').ToLowerInvariant()
}
finally {
    if ($NtlDevice) { $NtlDevice.Dispose() }
    if ($NtlInput) { $NtlInput.Dispose() }
    $NtlHash.Dispose()
}
$NtlHeadFile = Join-Path (Split-Path -Parent $NtlState) 'debut.bin'
[System.IO.File]::WriteAllBytes($NtlHeadFile, $NtlHead)
Write-NtlikeUsbState ([pscustomobject]@{ source = $NtlSource; image = ''; staging = ''; letter = ''; length = $NtlTotal; sha256 = $NtlSum; head = $NtlHeadFile })
Write-Host ('SHA-256 : {0}' -f $NtlSum)
