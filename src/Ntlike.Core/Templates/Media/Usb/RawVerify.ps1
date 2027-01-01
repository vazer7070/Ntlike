# --- Clé USB : relecture, comparée à l'image copiée ---

$NtlStateData = Read-NtlikeUsbState
[void](Get-NtlikeUsbDisk)
$NtlDevice = $null
$NtlHash = [System.Security.Cryptography.SHA256]::Create()
$NtlBuffer = New-Object byte[] (4MB)
$NtlShown = -1
try {
    $NtlDevice = Open-NtlikeUsbDevice $false
    [long]$NtlTotal = $NtlStateData.length
    [long]$NtlDone = 0
    while ($NtlDone -lt $NtlTotal) {
        $NtlCount = [int][math]::Min([long]$NtlBuffer.Length, $NtlTotal - $NtlDone)
        Read-NtlikeUsbBlock $NtlDevice $NtlBuffer ([int](Get-NtlikeUsbRound $NtlCount))
        [void]$NtlHash.TransformBlock($NtlBuffer, 0, $NtlCount, $null, 0)
        $NtlDone += $NtlCount
        $NtlPercent = [math]::Floor(1000.0 * $NtlDone / $NtlTotal) / 10
        if ($NtlPercent -gt $NtlShown) {
            $NtlShown = $NtlPercent
            Write-Host ('[{0}%]' -f $NtlPercent.ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture))
        }
    }
    [void]$NtlHash.TransformFinalBlock($NtlBuffer, 0, 0)
    $NtlSum = [System.BitConverter]::ToString($NtlHash.Hash).Replace('-', '').ToLowerInvariant()
}
finally {
    if ($NtlDevice) { $NtlDevice.Dispose() }
    $NtlHash.Dispose()
}
if ($NtlSum -ne $NtlStateData.sha256) { throw 'La clé ne rend pas ce qui y a été écrit : elle est abîmée.' }
Remove-Item -LiteralPath $NtlState -Force -ErrorAction SilentlyContinue
Write-Host 'Clé prête. Ne la formatez pas si Windows le propose.'
