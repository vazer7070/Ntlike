# --- Clé USB : relecture, comparée à l'image copiée, puis premier Mo ---
# Variables : $NtlProtected (chemins à ne pas effacer).

$NtlStateData = Read-NtlikeUsbState
if (-not [System.IO.File]::Exists($NtlStateData.head)) { throw 'La création de la clé doit reprendre depuis le début.' }
$NtlHead = [System.IO.File]::ReadAllBytes($NtlStateData.head)
[void](Get-NtlikePreparedUsbDisk)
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
        if ($NtlDone -eq 0) { [array]::Copy($NtlHead, $NtlBuffer, $NtlHead.Length) }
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
$NtlBroken = 'La clé ne rend pas ce qui y a été écrit : elle est abîmée.'
if ($NtlSum -ne $NtlStateData.sha256) { throw $NtlBroken }

# Premier Mo, relu aussitôt. La table GPT (octets 440 à 17407) n'est pas comparée : Windows peut déjà l'avoir adaptée à la taille de la clé.
Assert-NtlikeUsbErasable (Get-NtlikePreparedUsbDisk)
$NtlBuffer = New-Object byte[] $NtlHead.Length
$NtlDevice = Open-NtlikeUsbDevice $true
try {
    $NtlDevice.Write($NtlHead, 0, $NtlHead.Length)
    $NtlDevice.Flush($true)
    [void]$NtlDevice.Seek(0, [System.IO.SeekOrigin]::Begin)
    Read-NtlikeUsbBlock $NtlDevice $NtlBuffer $NtlHead.Length
}
finally { $NtlDevice.Dispose() }
foreach ($NtlBytes in $NtlBuffer, $NtlHead) { [array]::Clear($NtlBytes, 440, [int][math]::Min([long]16968, $NtlBytes.Length - 440)) }
if ([System.Convert]::ToBase64String($NtlBuffer) -cne [System.Convert]::ToBase64String($NtlHead)) { throw $NtlBroken }
Update-Disk -Number $NtlNumber -ErrorAction SilentlyContinue
Set-NtlikeUsbMark
Remove-Item -LiteralPath $NtlState, $NtlStateData.head -Force -ErrorAction SilentlyContinue
Write-Host 'Clé prête. Ne la formatez pas si Windows le propose.'
