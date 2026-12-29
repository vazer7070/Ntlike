# --- Langues et fonctionnalités à la demande d'une édition ---
# $NtlAdd : langues (Tag, Name, IsPackage) ; $NtlFeatures : composants de langue, dans l'ordre d'ajout ; $NtlCapabilities : fonctionnalités
# demandées ; $NtlSettings : commandes internationales ; $NtlRemove : langues retirées ; $NtlKeep : langues qui restent.

$NtlSourceMissing = -2146498529 # 0x800F081F
$NtlFailures = @()
# Langue du système demandée ; « $NtlUnset » : elle n'a pas pu être ajoutée ou réglée.
$NtlWanted = @($NtlSettings | Where-Object { $_ -match '^/Set-(AllIntl|SKUIntlDefaults|UILang):' } | ForEach-Object { ($_ -split ':')[1] }) | Select-Object -First 1
$NtlUnset = $false
try {
    $NtlOpened = @(Open-NtlikeSources)

    if ($NtlAdd.Count -gt 0) {
        $NtlInstalled = @(Get-NtlikePackages)
        $NtlKinds = @('Client', 'Lip')
        if ($NtlServer) { $NtlKinds = @('Server') }
        foreach ($NtlLanguage in $NtlAdd) {
            if (-not $NtlLanguage.IsPackage) { continue }
            if (@($NtlInstalled | Where-Object { $_.Language -eq $NtlLanguage.Tag -and $_.Name -match 'Language-?Pack' }).Count -gt 0) {
                Write-NtlikeEntry -Status 'info' -Name $NtlLanguage.Name -Detail 'Déjà dans l''image'
                continue
            }
            $NtlFound = $null
            foreach ($NtlKind in $NtlKinds) {
                $NtlFound = Find-NtlikeFile -Sources $NtlOpened -Name ('Microsoft-Windows-{0}-Language-Pack_{1}_{2}.cab' -f $NtlKind, $NtlArchitecture, $NtlLanguage.Tag)
                if ($NtlFound) { break }
            }
            if (-not $NtlFound) {
                Write-NtlikeEntry -Status 'notFound' -Name $NtlLanguage.Name -Detail 'Module linguistique absent des sources'
                $NtlFailures += ('{0} : module linguistique introuvable' -f $NtlLanguage.Name)
                if ($NtlLanguage.Tag -eq $NtlWanted) { $NtlUnset = $true }
                continue
            }
            $NtlCode = Invoke-NtlikeDism ('/Add-Package /PackagePath:{0}' -f (ConvertTo-NtlikeArgument $NtlFound.File.FullName))
            if (Test-NtlikeDismSuccess $NtlCode) {
                Write-NtlikeEntry -Status 'added' -Name $NtlLanguage.Name -Detail ('{0} ({1})' -f $NtlFound.File.Name, $NtlFound.Source.Path)
            }
            else {
                Write-NtlikeEntry -Status 'refused' -Name $NtlLanguage.Name -Detail ('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
                $NtlFailures += ('{0} : refusé par DISM ({1})' -f $NtlLanguage.Name, (Format-NtlikeCode $NtlCode))
                if ($NtlLanguage.Tag -eq $NtlWanted) { $NtlUnset = $true }
            }
        }
    }

    if ($NtlFeatures.Count + $NtlCapabilities.Count -gt 0) {
        # Dossiers qui contiennent des fonctionnalités à la demande : DISM les veut un à un, il ne parcourt pas les sous-dossiers.
        $NtlFolders = @()
        foreach ($NtlSource in $NtlOpened) {
            $NtlWith = @($NtlSource.Files | Where-Object { $_.Name -like '*~31bf3856ad364e35~*' } | ForEach-Object { $_.DirectoryName } | Select-Object -Unique)
            if ($NtlWith.Count -eq 0 -and $NtlSource.Path -notmatch '\.iso$') { $NtlWith = @($NtlSource.Root) }
            foreach ($NtlFolder in $NtlWith) { $NtlFolders += [pscustomobject]@{ Path = $NtlFolder; Source = $NtlSource.Path } }
        }
        $NtlOptions = ''
        foreach ($NtlFolder in $NtlFolders) { $NtlOptions += ' /Source:' + (ConvertTo-NtlikeArgument $NtlFolder.Path) }
        if ($NtlLimitAccess) { $NtlOptions += ' /LimitAccess' }
        $NtlOrigin = @($NtlFolders | ForEach-Object { $_.Source } | Select-Object -Unique) -join ', '
        if (-not $NtlOrigin) { $NtlOrigin = 'image' }

        $NtlPresent = @(Get-NtlikeCapabilities)
        foreach ($NtlFeature in $NtlFeatures) {
            if ($NtlPresent -contains $NtlFeature.Identity) { continue }
            $NtlFound = Find-NtlikeFile -Sources $NtlOpened -Name ('{0}~31bf3856ad364e35~{1}~~.cab' -f $NtlFeature.Package, $NtlCabArchitecture)
            if (-not $NtlFound -and $NtlLimitAccess) {
                Write-NtlikeEntry -Status 'notFound' -Name $NtlFeature.Name -Detail 'Absent des sources'
                continue
            }
            $NtlCode = Invoke-NtlikeDism ('/Add-Capability /CapabilityName:{0}{1}' -f $NtlFeature.Identity, $NtlOptions)
            if (Test-NtlikeDismSuccess $NtlCode) {
                $NtlFrom = $NtlOrigin
                if ($NtlFound) { $NtlFrom = $NtlFound.Source.Path }
                Write-NtlikeEntry -Status 'added' -Name $NtlFeature.Name -Detail $NtlFrom
            }
            else {
                Write-NtlikeEntry -Status 'refused' -Name $NtlFeature.Name -Detail ('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
                Write-Warning ('{0} : refusé par DISM ({1})' -f $NtlFeature.Name, (Format-NtlikeCode $NtlCode))
            }
        }
        foreach ($NtlCapability in $NtlCapabilities) {
            if ($NtlPresent -contains $NtlCapability.Identity) {
                Write-NtlikeEntry -Status 'info' -Name $NtlCapability.Name -Detail 'Déjà dans l''image'
                continue
            }
            $NtlCode = Invoke-NtlikeDism ('/Add-Capability /CapabilityName:{0}{1}' -f $NtlCapability.Identity, $NtlOptions)
            if (Test-NtlikeDismSuccess $NtlCode) {
                Write-NtlikeEntry -Status 'added' -Name $NtlCapability.Name -Detail $NtlOrigin
                continue
            }
            $NtlReason = 'refusé par DISM ({0})' -f (Format-NtlikeCode $NtlCode)
            $NtlStatus = 'refused'
            if ($NtlCode -eq $NtlSourceMissing) { $NtlReason = 'absent des sources (0x800F081F)'; $NtlStatus = 'notFound' }
            Write-NtlikeEntry -Status $NtlStatus -Name $NtlCapability.Name -Detail $NtlReason
            $NtlFailures += ('{0} : {1}' -f $NtlCapability.Name, $NtlReason)
        }
    }

    foreach ($NtlSetting in $NtlSettings) {
        $NtlCode = Invoke-NtlikeDism $NtlSetting
        if (-not (Test-NtlikeDismSuccess $NtlCode)) {
            $NtlFailures += ('{0} : code {1}' -f $NtlSetting, (Format-NtlikeCode $NtlCode))
            if ($NtlSetting -match '^/Set-(AllIntl|SKUIntlDefaults|UILang):') { $NtlUnset = $true }
        }
    }

    if ($NtlRemove.Count -gt 0) {
        function Test-NtlikeRemoved([string]$Tag) {
            if (-not $Tag -or $Tag -like 'und*' -or $Tag -eq 'neutral') { return $false }
            foreach ($NtlPattern in $NtlKeep) { if ($Tag -like $NtlPattern) { return $false } }
            foreach ($NtlPattern in $NtlRemove) { if ($Tag -like $NtlPattern) { return $true } }
            return $false
        }
        # Un motif ne retire jamais la langue d'interface de l'image ; ni une langue nommée, si la nouvelle n'a pas pu être réglée.
        if ($NtlUnset -or @($NtlRemove | Where-Object { $_ -match '[*?]' }).Count -gt 0) {
            foreach ($NtlLine in (Read-NtlikeDism '/Get-Intl')) {
                $NtlMatch = [regex]::Match($NtlLine, '^\s*Default system UI language\s*:\s*([A-Za-z0-9-]+)')
                if (-not $NtlMatch.Success) { continue }
                $NtlSystem = $NtlMatch.Groups[1].Value
                if ($NtlUnset -and (Test-NtlikeRemoved $NtlSystem)) { Write-NtlikeEntry -Status 'info' -Name $NtlSystem -Detail 'Reste : c''est encore la langue du système' }
                $NtlKeep += $NtlSystem
            }
        }
        # Ordre inverse de l'ajout : la reconnaissance vocale demande la synthèse, qui demande les composants de base.
        $NtlPresent = @(Get-NtlikeCapabilities)
        foreach ($NtlKind in @('Speech', 'TextToSpeech', 'Handwriting', 'OCR', 'Basic')) {
            foreach ($NtlIdentity in $NtlPresent) {
                $NtlParts = $NtlIdentity -split '~'
                if ($NtlParts[0] -ne "Language.$NtlKind" -or $NtlParts.Count -lt 4 -or -not (Test-NtlikeRemoved $NtlParts[3])) { continue }
                $NtlCode = Invoke-NtlikeDism ('/Remove-Capability /CapabilityName:{0}' -f $NtlIdentity)
                if (Test-NtlikeDismSuccess $NtlCode) { Write-NtlikeEntry -Status 'removed' -Name $NtlIdentity }
                else { Write-Warning ('{0} : retrait refusé ({1})' -f $NtlIdentity, (Format-NtlikeCode $NtlCode)); Write-NtlikeEntry -Status 'refused' -Name $NtlIdentity -Detail (Format-NtlikeCode $NtlCode) }
            }
        }
        $NtlPackages = @(Get-NtlikePackages | Where-Object { $_.Name -match 'Language-?Pack' -and (Test-NtlikeRemoved $_.Language) })
        foreach ($NtlPackage in $NtlPackages) {
            $NtlCode = Invoke-NtlikeDism ('/Remove-Package /PackageName:{0}' -f $NtlPackage.Identity)
            if (Test-NtlikeDismSuccess $NtlCode) { Write-NtlikeEntry -Status 'removed' -Name $NtlPackage.Language }
            else { Write-Warning ('{0} : retrait refusé ({1})' -f $NtlPackage.Language, (Format-NtlikeCode $NtlCode)); Write-NtlikeEntry -Status 'refused' -Name $NtlPackage.Language -Detail (Format-NtlikeCode $NtlCode) }
        }
        foreach ($NtlLine in (Read-NtlikeDism '/Get-ProvisionedAppxPackages')) {
            $NtlMatch = [regex]::Match($NtlLine, '^\s*PackageName\s*:\s*(Microsoft\.LanguageExperiencePack([A-Za-z0-9-]+)_\S+)')
            if (-not $NtlMatch.Success -or -not (Test-NtlikeRemoved $NtlMatch.Groups[2].Value)) { continue }
            $NtlCode = Invoke-NtlikeDism ('/Remove-ProvisionedAppxPackage /PackageName:{0}' -f $NtlMatch.Groups[1].Value)
            if (Test-NtlikeDismSuccess $NtlCode) { Write-NtlikeEntry -Status 'removed' -Name $NtlMatch.Groups[2].Value }
            else { Write-Warning ('{0} : retrait refusé ({1})' -f $NtlMatch.Groups[1].Value, (Format-NtlikeCode $NtlCode)) }
        }
    }
}
finally {
    Dismount-NtlikeDiscs
}
if ($NtlFailures.Count -gt 0) { throw ($NtlFailures -join ' ; ') }
