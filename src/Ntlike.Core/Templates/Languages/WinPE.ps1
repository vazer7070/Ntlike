# --- Langues d'une image Windows PE : WinRE, boot.wim ---
# $NtlAdd : langues (Tag, Name) ; $NtlSettings : commandes internationales ; $NtlSetup : programme d'installation (boot.wim, index 2) ;
# $NtlMedia : support ; $NtlSetupLanguage : langue du programme d'installation ; $NtlLangIniFromImage : lang.ini vient de cette image.

try {
    $NtlOpened = @(Open-NtlikeSources)
    $NtlInstalled = @(Get-NtlikePackages)
    foreach ($NtlLanguage in $NtlAdd) {
        $NtlFolder = $null
        foreach ($NtlSource in $NtlOpened) {
            foreach ($NtlFile in $NtlSource.Files) {
                if ($NtlFile.Name -ne 'lp.cab' -or $NtlFile.Directory.Name -ne $NtlLanguage.Tag -or $NtlFile.Directory.Parent.Name -ne 'WinPE_OCs') { continue }
                if (@('x64', 'amd64', 'x86', 'arm64') -contains $NtlFile.Directory.Parent.Parent.Name -and @($NtlArchitecture, $NtlCabArchitecture) -notcontains $NtlFile.Directory.Parent.Parent.Name) { continue }
                $NtlFolder = $NtlFile.DirectoryName
                break
            }
            if ($NtlFolder) { break }
        }
        if (-not $NtlFolder) {
            Write-NtlikeEntry -Status 'notFound' -Name $NtlLanguage.Name -Detail 'Langue de Windows PE absente des sources'
            Write-Warning ('{0} : langue de Windows PE introuvable' -f $NtlLanguage.Name)
            continue
        }
        $NtlRoot = Split-Path -Parent $NtlFolder

        # lp.cab d'abord, puis la langue de chaque composant présent, puis les polices et la synthèse vocale.
        $NtlFiles = @((Join-Path $NtlFolder 'lp.cab'))
        foreach ($NtlPackage in $NtlInstalled) {
            if ($NtlPackage.Name -notlike 'WinPE-*-Package' -or $NtlPackage.Language) { continue }
            $NtlCab = Join-Path $NtlFolder ('{0}_{1}.cab' -f $NtlPackage.Name.Substring(0, $NtlPackage.Name.Length - '-Package'.Length), $NtlLanguage.Tag)
            if ((Test-Path -LiteralPath $NtlCab -PathType Leaf) -and $NtlFiles -notcontains $NtlCab) { $NtlFiles += $NtlCab }
        }
        $NtlFonts = Join-Path $NtlRoot ('WinPE-FontSupport-{0}.cab' -f $NtlLanguage.Tag)
        if (Test-Path -LiteralPath $NtlFonts -PathType Leaf) { $NtlFiles += $NtlFonts }
        $NtlSpeech = Join-Path $NtlRoot ('WinPE-Speech-TTS-{0}.cab' -f $NtlLanguage.Tag)
        if (Test-Path -LiteralPath $NtlSpeech -PathType Leaf) { $NtlFiles += @((Join-Path $NtlRoot 'WinPE-Speech-TTS.cab'), $NtlSpeech) }

        $NtlDone = 0
        foreach ($NtlFile in $NtlFiles) {
            $NtlCode = Invoke-NtlikeDism ('/Add-Package /PackagePath:{0}' -f (ConvertTo-NtlikeArgument $NtlFile))
            if (Test-NtlikeDismSuccess $NtlCode) { $NtlDone++; continue }
            Write-Warning ('{0} : refusé par DISM ({1})' -f (Split-Path -Leaf $NtlFile), (Format-NtlikeCode $NtlCode))
            if ($NtlFile -like '*\lp.cab') { break }
        }
        if ($NtlDone -gt 0) { Write-NtlikeEntry -Status 'added' -Name $NtlLanguage.Name -Detail ('{0} paquet(s), {1}' -f $NtlDone, $NtlFolder) }
        else { Write-NtlikeEntry -Status 'refused' -Name $NtlLanguage.Name }
    }

    foreach ($NtlSetting in $NtlSettings) {
        $NtlCode = Invoke-NtlikeDism $NtlSetting
        if (-not (Test-NtlikeDismSuccess $NtlCode)) { Write-Warning ('{0} : code {1}' -f $NtlSetting, (Format-NtlikeCode $NtlCode)) }
    }

    if ($NtlSetup) {
        $NtlImageSources = Join-Path $NtlImage 'sources'
        $NtlImageIni = Join-Path $NtlImageSources 'lang.ini'
        if ($NtlMedia) {
            $NtlMediaSources = Join-Path $NtlMedia 'sources'
            foreach ($NtlLanguage in $NtlAdd) {
                # Textes du programme d'installation : ceux d'un support traduit, sinon ceux que sa langue vient d'ajouter à boot.wim.
                $NtlFrom = $null
                foreach ($NtlSource in $NtlOpened) {
                    $NtlCandidate = Join-Path (Join-Path $NtlSource.Root 'sources') $NtlLanguage.Tag
                    if (Test-Path -LiteralPath (Join-Path $NtlCandidate 'setup.exe.mui') -PathType Leaf) { $NtlFrom = $NtlCandidate; break }
                }
                if (-not $NtlFrom) { $NtlFrom = Join-Path $NtlImageSources $NtlLanguage.Tag }
                if (-not (Test-Path -LiteralPath $NtlFrom -PathType Container)) {
                    Write-Warning ('{0} : textes du programme d''installation introuvables' -f $NtlLanguage.Name)
                    continue
                }
                $NtlTo = Join-Path $NtlMediaSources $NtlLanguage.Tag
                [System.IO.Directory]::CreateDirectory($NtlTo) | Out-Null
                foreach ($NtlItem in @(Get-ChildItem -LiteralPath $NtlFrom -Force)) { Copy-Item -LiteralPath $NtlItem.FullName -Destination $NtlTo -Recurse -Force }
                foreach ($NtlItem in @(Get-ChildItem -LiteralPath $NtlTo -Recurse -File -Force)) { $NtlItem.Attributes = [System.IO.FileAttributes]::Normal }
                Write-Host ('Copié : {0} -> {1}' -f $NtlFrom, $NtlTo)
            }
        }
        $NtlMediaIni = $null
        if ($NtlMedia) { $NtlMediaIni = Join-Path $NtlMediaSources 'lang.ini' }
        if ($NtlLangIniFromImage -or -not $NtlMediaIni -or -not (Test-Path -LiteralPath $NtlMediaIni -PathType Leaf)) {
            $NtlCode = Invoke-NtlikeDism ('/Gen-LangINI /Distribution:{0}' -f (ConvertTo-NtlikeArgument $NtlImage))
            if (-not (Test-NtlikeDismSuccess $NtlCode)) { throw ('lang.ini : DISM, code {0}.' -f (Format-NtlikeCode $NtlCode)) }
            if ($NtlMediaIni) { Copy-Item -LiteralPath $NtlImageIni -Destination $NtlMediaIni -Force }
        }
        if ($NtlSetupLanguage -and $NtlMedia) {
            $NtlCode = Invoke-NtlikeDism ('/Set-SetupUILang:{0} /Distribution:{1}' -f $NtlSetupLanguage, (ConvertTo-NtlikeArgument $NtlMedia))
            if (-not (Test-NtlikeDismSuccess $NtlCode)) { Write-Warning ('Langue du programme d''installation refusée : code {0}' -f (Format-NtlikeCode $NtlCode)) }
        }
        if ($NtlMediaIni -and (Test-Path -LiteralPath $NtlMediaIni -PathType Leaf)) {
            if (Test-Path -LiteralPath $NtlImageIni -PathType Leaf) { [System.IO.File]::SetAttributes($NtlImageIni, [System.IO.FileAttributes]::Normal) }
            Copy-Item -LiteralPath $NtlMediaIni -Destination $NtlImageIni -Force
            Write-Host ([System.IO.File]::ReadAllText($NtlMediaIni).Trim())
        }
    }
}
finally {
    Dismount-NtlikeDiscs
}
