# --- Langues d'une image Windows PE : WinRE, boot.wim ---
# $NtlAdd : langues (Tag, Name) ; $NtlSettings : commandes internationales.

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

        # Une langue n'est ajoutée que si tous ses paquets le sont : le rapport nomme les autres.
        $NtlDone = 0
        $NtlRefused = @()
        foreach ($NtlFile in $NtlFiles) {
            $NtlCode = Invoke-NtlikeDism ('/Add-Package /PackagePath:{0}' -f (ConvertTo-NtlikeArgument $NtlFile))
            if (Test-NtlikeDismSuccess $NtlCode) { $NtlDone++; continue }
            if ((Split-Path -Leaf $NtlFile) -eq 'lp.cab') {
                $NtlRefused = @('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
                break
            }
            $NtlRefused += ('{0} (DISM : {1})' -f (Split-Path -Leaf $NtlFile), (Format-NtlikeCode $NtlCode))
        }
        if ($NtlRefused.Count -eq 0) {
            Write-NtlikeEntry -Status 'added' -Name $NtlLanguage.Name -Detail ('{0} paquet(s), {1}' -f $NtlDone, $NtlFolder)
            continue
        }
        Write-NtlikeEntry -Status 'refused' -Name $NtlLanguage.Name -Detail ($NtlRefused -join ', ')
        Write-Warning ('{0} : refusé, {1}' -f $NtlLanguage.Name, ($NtlRefused -join ', '))
    }

    foreach ($NtlSetting in $NtlSettings) {
        $NtlCode = Invoke-NtlikeDism $NtlSetting
        if (-not (Test-NtlikeDismSuccess $NtlCode)) { Write-Warning ('{0} : code {1}' -f $NtlSetting, (Format-NtlikeCode $NtlCode)) }
    }
}
finally {
    Dismount-NtlikeDiscs
}
