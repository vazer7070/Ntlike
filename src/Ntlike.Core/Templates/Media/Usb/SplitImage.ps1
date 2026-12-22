# --- Clé USB : install.wim de plus de 4 Go découpé en .swm sur la clé, sans toucher à la source ---
# Variables : $NtlDism, $NtlLog, $NtlPartMb.

$NtlStateData = Read-NtlikeUsbState
$NtlImage = @(Get-NtlikeUsbFiles $NtlStateData.source | Where-Object { Test-NtlikeUsbSplit $_ })
if ($NtlImage.Count -eq 0) { Write-Host 'Aucun découpage nécessaire.' }
else {
    Assert-NtlikeUsbLetters $NtlStateData
    $NtlTarget = Join-Path (Join-Path (Get-NtlikeUsbRoot $NtlStateData.boot) 'sources') 'install.swm'
    $NtlArguments = '/English /Split-Image /ImageFile:{0} /SWMFile:{1} /FileSize:{2} /LogPath:{3}' -f (ConvertTo-NtlikeArgument $NtlImage[0].Path), (ConvertTo-NtlikeArgument $NtlTarget), $NtlPartMb, (ConvertTo-NtlikeArgument $NtlLog)
    $NtlCode = Invoke-NtlikeProcess -FilePath $NtlDism -Arguments $NtlArguments
    if ($NtlCode -ne 0) { throw "install.wim n'a pas pu être découpé (DISM, code $NtlCode, journal $NtlLog)." }
}
