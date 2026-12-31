# --- Clé USB : copie des fichiers, avec la progression ---
# Variables : $NtlTwoPartitions.

$NtlStateData = Read-NtlikeUsbState
Assert-NtlikeUsbLetters $NtlStateData
$NtlJobs = New-Object System.Collections.Generic.List[object]
$NtlFiles = @(Get-NtlikeUsbFiles $NtlStateData.source)
$NtlBootRoot = Get-NtlikeUsbRoot $NtlStateData.boot
if ($NtlTwoPartitions) {
    $NtlDataRoot = Get-NtlikeUsbRoot $NtlStateData.data
    foreach ($NtlFile in $NtlFiles) {
        if (Test-NtlikeUsbBootFile $NtlFile.Relative) { $NtlJobs.Add([pscustomobject]@{ File = $NtlFile; Target = (Join-Path $NtlBootRoot $NtlFile.Relative) }) }
    }
    foreach ($NtlFile in $NtlFiles) { $NtlJobs.Add([pscustomobject]@{ File = $NtlFile; Target = (Join-Path $NtlDataRoot $NtlFile.Relative) }) }
}
else {
    foreach ($NtlFile in $NtlFiles) {
        if (-not (Test-NtlikeUsbSplit $NtlFile)) { $NtlJobs.Add([pscustomobject]@{ File = $NtlFile; Target = (Join-Path $NtlBootRoot $NtlFile.Relative) }) }
    }
}

[long]$NtlTotal = 0
foreach ($NtlJob in $NtlJobs) { $NtlTotal += $NtlJob.File.Length }
[long]$NtlDone = 0
$NtlShown = -1
$NtlBuffer = New-Object byte[] (4MB)
foreach ($NtlJob in $NtlJobs) {
    [System.IO.Directory]::CreateDirectory((Split-Path -Parent $NtlJob.Target)) | Out-Null
    $NtlInput = $null
    $NtlOutput = $null
    try {
        $NtlInput = New-Object System.IO.FileStream($NtlJob.File.Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
        $NtlOutput = New-Object System.IO.FileStream($NtlJob.Target, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write, [System.IO.FileShare]::None)
        while (($NtlRead = $NtlInput.Read($NtlBuffer, 0, $NtlBuffer.Length)) -gt 0) {
            $NtlOutput.Write($NtlBuffer, 0, $NtlRead)
            $NtlDone += $NtlRead
            $NtlPercent = [math]::Floor(1000.0 * $NtlDone / $NtlTotal) / 10
            if ($NtlPercent -gt $NtlShown) {
                $NtlShown = $NtlPercent
                Write-Host ('[{0}%]' -f $NtlPercent.ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture))
            }
        }
    }
    catch { throw ('Copie de {0} impossible : {1}' -f $NtlJob.File.Relative, $_.Exception.InnerException.Message) }
    finally {
        if ($NtlOutput) { $NtlOutput.Dispose() }
        if ($NtlInput) { $NtlInput.Dispose() }
    }
    # FAT32 refuse une date d'avant 1980 : le fichier garde alors celle de sa copie.
    try { [System.IO.File]::SetLastWriteTimeUtc($NtlJob.Target, $NtlJob.File.Date) } catch { Write-Verbose $_.Exception.Message }
}
Write-Host ('{0} fichiers copiés.' -f $NtlJobs.Count)
