# Démonte ce que la conversion a monté, même après une interruption ; un ISO déjà monté avant elle le reste.
# Variable : $NtlNumbers (sources).
foreach ($NtlNumber in $NtlNumbers) {
    $NtlOpen = Get-NtlikeSourceState -Number $NtlNumber
    if ($null -eq $NtlOpen) { continue }
    if ($NtlOpen.letter) {
        [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: /D' -f $NtlOpen.letter))
    }
    foreach ($NtlImage in @($NtlOpen.image, $NtlOpen.staging)) {
        if (-not $NtlImage -or -not (Test-Path -LiteralPath $NtlImage -PathType Leaf)) { continue }
        try {
            if ((Get-DiskImage -ImagePath $NtlImage -ErrorAction Stop).Attached) { Dismount-DiskImage -ImagePath $NtlImage -ErrorAction Stop | Out-Null }
        }
        catch { Write-NtlikeNotice ('La source reste montée : {0} ({1})' -f $NtlImage, $_.Exception.Message) }
    }
    if ($NtlOpen.staging -and (Test-Path -LiteralPath $NtlOpen.staging -PathType Leaf)) { Remove-Item -LiteralPath $NtlOpen.staging -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath (Join-Path $NtlState ('source-' + $NtlNumber + '.json')) -Force -ErrorAction SilentlyContinue
}
