# Découpe l'image en parties .swm.
# Variables : $NtlSource (ou -1), $NtlImage, $NtlTarget (première partie), $NtlPartMb, $NtlCheckIntegrity, $NtlDelete (image provisoire).
$NtlFrom = $NtlImage
if ($NtlSource -ge 0) { $NtlFrom = Resolve-NtlikeSource -Number $NtlSource -Path $NtlImage }
New-NtlikeDirectory -Path (Split-Path -Parent $NtlTarget)
if ($NtlDelete -and (Get-Item -LiteralPath $NtlFrom -Force).Length -le [long]$NtlPartMb * 1MB) {
    # DISM refuse (code 87) de découper une image qui tient dans une partie : elle est cette partie.
    Move-NtlikeFile -Source $NtlFrom -Destination $NtlTarget
    Write-Host ('Une seule partie : {0:N0} Mo.' -f ((Get-Item -LiteralPath $NtlTarget -Force).Length / 1MB))
}
else {
    $NtlArguments = '/Split-Image ' + (Format-NtlikeDismOption -Name 'ImageFile' -Value $NtlFrom) + ' ' + (Format-NtlikeDismOption -Name 'SWMFile' -Value $NtlTarget) + ' /FileSize:' + $NtlPartMb
    if ($NtlCheckIntegrity) { $NtlArguments += ' /CheckIntegrity' }
    Invoke-NtlikeDism -Arguments $NtlArguments | Out-Null
    if ($NtlDelete) { Remove-NtlikeFile -Path $NtlFrom }
}
