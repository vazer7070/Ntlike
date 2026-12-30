# Copie l'image telle quelle : ses éditions et sa compression ne changent pas.
# Variables : $NtlSource, $NtlImage, $NtlTarget.
$NtlFrom = Resolve-NtlikeSource -Number $NtlSource -Path $NtlImage
Remove-NtlikeFile -Path $NtlTarget
New-NtlikeDirectory -Path (Split-Path -Parent $NtlTarget)
$NtlInput = [System.IO.File]::Open($NtlFrom, 'Open', 'Read', 'Read')
try {
    $NtlOutput = [System.IO.File]::Open($NtlTarget, 'CreateNew', 'Write', 'None')
    try {
        $NtlBuffer = New-Object byte[] 4194304
        $NtlDone = [long]0
        $NtlLast = -1
        while (($NtlRead = $NtlInput.Read($NtlBuffer, 0, $NtlBuffer.Length)) -gt 0) {
            $NtlOutput.Write($NtlBuffer, 0, $NtlRead)
            $NtlDone += $NtlRead
            $NtlPercent = [int][math]::Floor(100 * $NtlDone / $NtlInput.Length)
            if ($NtlPercent -ne $NtlLast) { Write-Host ('[ {0}.0% ]' -f $NtlPercent); $NtlLast = $NtlPercent }
        }
    }
    finally { $NtlOutput.Dispose() }
}
finally { $NtlInput.Dispose() }
