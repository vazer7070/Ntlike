# --- Modules d'interface livrés en application (LanguageExperiencePack), après la mise à jour cumulative ---
# $NtlAdd : langues (Tag, Name).

$NtlFailures = @()
try {
    $NtlOpened = @(Open-NtlikeSources)
    foreach ($NtlLanguage in $NtlAdd) {
        $NtlFound = $null
        foreach ($NtlExtension in @('appx', 'msix')) {
            $NtlFound = Find-NtlikeFile -Sources $NtlOpened -Name ('LanguageExperiencePack.{0}.Neutral.{1}' -f $NtlLanguage.Tag, $NtlExtension)
            if ($NtlFound) { break }
        }
        if (-not $NtlFound) {
            Write-NtlikeEntry -Status 'notFound' -Name $NtlLanguage.Name -Detail 'Module d''interface absent des sources'
            $NtlFailures += ('{0} : module d''interface introuvable' -f $NtlLanguage.Name)
            continue
        }
        $NtlLicense = Join-Path $NtlFound.File.DirectoryName 'License.xml'
        $NtlOption = '/SkipLicense'
        if (Test-Path -LiteralPath $NtlLicense -PathType Leaf) { $NtlOption = '/LicensePath:' + (ConvertTo-NtlikeArgument $NtlLicense) }
        $NtlCode = Invoke-NtlikeDism ('/Add-ProvisionedAppxPackage /PackagePath:{0} {1}' -f (ConvertTo-NtlikeArgument $NtlFound.File.FullName), $NtlOption)
        if (Test-NtlikeDismSuccess $NtlCode) {
            Write-NtlikeEntry -Status 'added' -Name $NtlLanguage.Name -Detail $NtlFound.Source.Path
        }
        else {
            Write-NtlikeEntry -Status 'refused' -Name $NtlLanguage.Name -Detail ('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
            $NtlFailures += ('{0} : refusé par DISM ({1})' -f $NtlLanguage.Name, (Format-NtlikeCode $NtlCode))
        }
    }
}
finally {
    Dismount-NtlikeDiscs
}
if ($NtlFailures.Count -gt 0) { throw ($NtlFailures -join ' ; ') }
