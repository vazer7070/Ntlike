# --- Langues du programme d'installation : textes de « sources » du support, puis lang.ini, identique dans boot.wim ---
# L'image est l'index 2 de boot.wim. $NtlAdd : langues (Tag, Name) ; $NtlMedia : support ; $NtlSetupLanguage : langue au démarrage ;
# $NtlSetupAsked : le preset la nomme, elle est mise par défaut même sans textes ;
# $NtlLangIniFromImage : le support a une édition par langue, dont aucune ne connaît toutes les langues.

$NtlFailures = @()
try {
    $NtlOpened = @(Open-NtlikeSources)
    $NtlImageSources = Join-Path $NtlImage 'sources'
    $NtlImageIni = Join-Path $NtlImageSources 'lang.ini'
    $NtlMediaSources = Join-Path $NtlMedia 'sources'
    $NtlMediaIni = Join-Path $NtlMediaSources 'lang.ini'
    foreach ($NtlLanguage in $NtlAdd) {
        # Textes d'un support traduit, sinon ceux que la langue vient d'ajouter à boot.wim.
        $NtlFrom = $null
        foreach ($NtlSource in $NtlOpened) {
            $NtlCandidate = Join-Path (Join-Path $NtlSource.Root 'sources') $NtlLanguage.Tag
            if (Test-Path -LiteralPath (Join-Path $NtlCandidate 'setup.exe.mui') -PathType Leaf) { $NtlFrom = $NtlCandidate; break }
        }
        $NtlTo = Join-Path $NtlMediaSources $NtlLanguage.Tag
        if (-not $NtlFrom) { $NtlFrom = Join-Path $NtlImageSources $NtlLanguage.Tag }
        if (-not (Test-Path -LiteralPath $NtlFrom -PathType Container)) {
            if (-not (Test-Path -LiteralPath $NtlTo -PathType Container)) {
                $NtlFailures += ('{0} : textes du programme d''installation introuvables' -f $NtlLanguage.Name)
                Write-NtlikeEntry -Status 'notFound' -Name $NtlLanguage.Name -Detail 'Textes du programme d''installation'
            }
            continue
        }
        [System.IO.Directory]::CreateDirectory($NtlTo) | Out-Null
        foreach ($NtlItem in @(Get-ChildItem -LiteralPath $NtlFrom -Force)) { Copy-Item -LiteralPath $NtlItem.FullName -Destination $NtlTo -Recurse -Force }
        foreach ($NtlItem in @(Get-ChildItem -LiteralPath $NtlTo -Recurse -File -Force)) { $NtlItem.Attributes = [System.IO.FileAttributes]::Normal }
        Write-Host ('Copié : {0} -> {1}' -f $NtlFrom, $NtlTo)
        Write-NtlikeEntry -Status 'added' -Name $NtlLanguage.Name -Detail 'Programme d''installation'
    }

    if ($NtlLangIniFromImage -or -not (Test-Path -LiteralPath $NtlMediaIni -PathType Leaf)) {
        $NtlCode = Invoke-NtlikeDism ('/Gen-LangINI /Distribution:{0}' -f (ConvertTo-NtlikeArgument $NtlMedia))
        if (-not (Test-NtlikeDismSuccess $NtlCode)) { throw ('lang.ini : DISM, code {0}.' -f (Format-NtlikeCode $NtlCode)) }
    }
    $NtlCode = 0
    if ($NtlSetupLanguage -and ($NtlSetupAsked -or (Test-NtlikeSetupText -Media $NtlMedia -Tag $NtlSetupLanguage))) {
        if (-not (Test-NtlikeSetupText -Media $NtlMedia -Tag $NtlSetupLanguage)) { Write-Warning ('lang.ini : {0} par défaut, sans textes du programme d''installation' -f $NtlSetupLanguage) }
        $NtlCode = Set-NtlikeSetupLanguage -Media $NtlMedia -Tag $NtlSetupLanguage
    }
    elseif (Test-Path -LiteralPath $NtlMediaIni -PathType Leaf) { $NtlCode = Repair-NtlikeSetupLanguage -Media $NtlMedia }
    if (-not (Test-NtlikeDismSuccess $NtlCode)) {
        $NtlText = 'Langue au démarrage du programme d''installation refusée (DISM : {0})' -f (Format-NtlikeCode $NtlCode)
        if (@($NtlAdd | ForEach-Object { $_.Tag }) -contains $NtlSetupLanguage) { $NtlFailures += $NtlText } else { Write-Warning $NtlText }
    }
    if (Test-Path -LiteralPath $NtlMediaIni -PathType Leaf) {
        if (Test-Path -LiteralPath $NtlImageIni -PathType Leaf) { [System.IO.File]::SetAttributes($NtlImageIni, [System.IO.FileAttributes]::Normal) }
        Copy-Item -LiteralPath $NtlMediaIni -Destination $NtlImageIni -Force
        Write-Host ([System.IO.File]::ReadAllText($NtlMediaIni).Trim())
    }
}
finally {
    Dismount-NtlikeDiscs
}
if ($NtlFailures.Count -gt 0) { throw ($NtlFailures -join ' ; ') }
