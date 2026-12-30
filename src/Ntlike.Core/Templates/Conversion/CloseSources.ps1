# Démonte ce que la conversion a monté, ou celle qui a été coupée avant elle ; un ISO déjà monté avant elle le reste.
$NtlStates = @()
if (Test-Path -LiteralPath $NtlState -PathType Container) { $NtlStates = @(Get-ChildItem -LiteralPath $NtlState -Filter 'source-*.json' -Force -File) }
foreach ($NtlFile in $NtlStates) {
    try { $NtlOpen = Get-Content -LiteralPath $NtlFile.FullName -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $NtlOpen = $null }
    foreach ($NtlImage in @($NtlOpen.image, $NtlOpen.staging)) {
        if (-not $NtlImage -or -not (Test-Path -LiteralPath $NtlImage -PathType Leaf)) { continue }
        try {
            if (-not (Get-DiskImage -ImagePath $NtlImage -ErrorAction Stop).Attached) { continue }
            # Après un redémarrage, la lettre peut être celle d'un autre disque : elle n'est rendue que si l'image est encore là.
            if ($NtlOpen.letter) { [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: /D' -f $NtlOpen.letter)) }
            Dismount-DiskImage -ImagePath $NtlImage -ErrorAction Stop | Out-Null
        }
        catch { Write-NtlikeNotice ('La source reste montée : {0} ({1})' -f $NtlImage, $_.Exception.Message) }
    }
    if ($NtlOpen.staging -and (Test-Path -LiteralPath $NtlOpen.staging -PathType Leaf)) { Remove-Item -LiteralPath $NtlOpen.staging -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $NtlFile.FullName -Force -ErrorAction SilentlyContinue
}
