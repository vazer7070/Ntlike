# Changement d'édition hors ligne, vérifié avec /Get-TargetEditions.
$image = Format-NtlikeDismOption -Name 'Image' -Value $NtlMount
$scratch = Format-NtlikeDismOption -Name 'ScratchDir' -Value $NtlScratch
$text = Invoke-NtlikeDism -Arguments ($image + ' ' + $scratch + ' /Get-CurrentEdition') -Capture
$current = [regex]::Match($text, '(?m)^\s*Current Edition\s*:\s*(\S+)').Groups[1].Value
if ($current -eq $NtlEdition) {
    Write-Host ('Édition déjà en place : ' + $current)
    return
}
$text = Invoke-NtlikeDism -Arguments ($image + ' ' + $scratch + ' /Get-TargetEditions') -Capture
$targets = @([regex]::Matches($text, '(?m)^\s*Target Edition\s*:\s*(\S+)') | ForEach-Object { $_.Groups[1].Value })
$target = $targets | Where-Object { $_ -eq $NtlEdition } | Select-Object -First 1
if (-not $target) {
    $available = 'aucune'
    if ($targets.Count -gt 0) { $available = $targets -join ', ' }
    throw ('Édition ' + $NtlEdition + ' impossible depuis ' + $current + '. Éditions possibles : ' + $available + '.')
}
Invoke-NtlikeDism -Arguments ($image + ' ' + $scratch + ' /Set-Edition:' + $target) | Out-Null
Write-Host ('Édition ' + $current + ' convertie en ' + $target)
