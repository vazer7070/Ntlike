# --- Langues retirées d'une édition ---
# $NtlRemove : motifs des langues retirées ; $NtlKeep : langues qui restent ; $NtlWanted : langue demandée pour le système, ou vide.

$NtlFailures = @()

function Test-NtlikeRemoved([string]$Tag) {
    if (-not $Tag -or $Tag -like 'und*' -or $Tag -eq 'neutral') { return $false }
    foreach ($NtlPattern in $NtlKeep) { if ($Tag -like $NtlPattern) { return $false } }
    foreach ($NtlPattern in $NtlRemove) { if ($Tag -like $NtlPattern) { return $true } }
    return $false
}

# Un motif ne retire jamais la langue d'interface de l'image ; ni une langue nommée, si celle qui la remplace n'a pas pu être réglée.
$NtlHasPattern = @($NtlRemove | Where-Object { $_ -match '[*?]' }).Count -gt 0
$NtlSystem = ''
try {
    foreach ($NtlLine in (Read-NtlikeDism '/Get-Intl')) {
        $NtlMatch = [regex]::Match($NtlLine, '^\s*Default system UI language\s*:\s*([A-Za-z0-9-]+)')
        if ($NtlMatch.Success) { $NtlSystem = $NtlMatch.Groups[1].Value; break }
    }
}
catch { if ($NtlHasPattern -or $NtlWanted) { throw } }
if ($NtlSystem -and $NtlWanted -and $NtlSystem -ne $NtlWanted -and (Test-NtlikeRemoved $NtlSystem)) {
    Write-NtlikeEntry -Status 'info' -Name $NtlSystem -Detail 'Reste : c''est encore la langue du système'
    $NtlFailures += ('{0} : c''est encore la langue du système' -f $NtlSystem)
    $NtlKeep += $NtlSystem
}
elseif ($NtlSystem -and $NtlHasPattern) { $NtlKeep += $NtlSystem }

$NtlPresent = @(Get-NtlikeCapabilities)
$NtlPackages = @(Get-NtlikePackages | Where-Object { Test-NtlikeRemoved $_.Language })
$NtlPacks = @($NtlPackages | Where-Object { $_.Name -match 'Language-?Pack' })
foreach ($NtlFile in @('pending.xml', 'reboot.xml')) {
    if (Test-Path -LiteralPath (Join-Path $NtlImage ('Windows\WinSxS\' + $NtlFile)) -PathType Leaf) { $NtlState.Pending = $true }
}

# DISM peut garder la langue d'une image qui a une maintenance à finir, ou celle du système : son module passe alors le premier, et s'il
# reste, rien d'autre ne part.
$NtlGone = @()
foreach ($NtlPackage in $NtlPacks) {
    $NtlReason = $null
    if ($NtlPackage.Language -eq $NtlSystem) { $NtlReason = 'c''est la langue du système' }
    elseif ($NtlState.Pending) { $NtlReason = 'l''image a une maintenance à finir à son premier démarrage' }
    if (-not $NtlReason -or $NtlKeep -contains $NtlPackage.Language) { continue }
    $NtlCode = Invoke-NtlikeDism ('/Remove-Package /PackageName:{0}' -f $NtlPackage.Identity)
    if (Test-NtlikeDismSuccess $NtlCode) {
        Write-NtlikeEntry -Status 'removed' -Name $NtlPackage.Language
        $NtlGone += $NtlPackage.Identity
        continue
    }
    $NtlReason = 'rien n''a été retiré : {0} (DISM : {1})' -f $NtlReason, (Format-NtlikeCode $NtlCode)
    Write-NtlikeEntry -Status 'refused' -Name $NtlPackage.Language -Detail $NtlReason
    $NtlFailures += ('{0} : {1}' -f $NtlPackage.Language, $NtlReason)
    $NtlKeep += $NtlPackage.Language
}

# Ordre inverse de l'ajout : la reconnaissance vocale demande la synthèse, qui demande les composants de base ; puis les textes des
# fonctionnalités, et le module en dernier.
$NtlItems = @()
foreach ($NtlKind in @('Speech', 'TextToSpeech', 'Handwriting', 'OCR', 'Basic')) {
    foreach ($NtlIdentity in $NtlPresent) {
        $NtlParts = $NtlIdentity -split '~'
        if ($NtlParts[0] -ne "Language.$NtlKind" -or $NtlParts.Count -lt 4 -or -not (Test-NtlikeRemoved $NtlParts[3])) { continue }
        $NtlItems += [pscustomobject]@{ Arguments = ('/Remove-Capability /CapabilityName:{0}' -f $NtlIdentity); Name = $NtlIdentity; Identity = $null }
    }
}
foreach ($NtlPackage in @($NtlPackages | Where-Object { $_.Name -notmatch 'Language-?Pack' }) + $NtlPacks) {
    if ($NtlGone -contains $NtlPackage.Identity -or -not (Test-NtlikeRemoved $NtlPackage.Language)) { continue }
    $NtlName = $NtlPackage.Identity
    if ($NtlPackage.Name -match 'Language-?Pack') { $NtlName = $NtlPackage.Language }
    $NtlItems += [pscustomobject]@{ Arguments = ('/Remove-Package /PackageName:{0}' -f $NtlPackage.Identity); Name = $NtlName; Identity = $NtlPackage.Identity }
}
foreach ($NtlLine in (Read-NtlikeDism '/Get-ProvisionedAppxPackages')) {
    $NtlMatch = [regex]::Match($NtlLine, '^\s*PackageName\s*:\s*(Microsoft\.LanguageExperiencePack([A-Za-z0-9-]+)_\S+)')
    if (-not $NtlMatch.Success -or -not (Test-NtlikeRemoved $NtlMatch.Groups[2].Value)) { continue }
    $NtlItems += [pscustomobject]@{ Arguments = ('/Remove-ProvisionedAppxPackage /PackageName:{0}' -f $NtlMatch.Groups[1].Value); Name = $NtlMatch.Groups[2].Value; Identity = $null }
}
foreach ($NtlItem in $NtlItems) {
    $NtlCode = Invoke-NtlikeDism $NtlItem.Arguments
    # Un texte peut être parti avec un autre paquet : DISM ne le connaît plus.
    if ((Test-NtlikeDismSuccess $NtlCode) -or ($NtlItem.Identity -and @(Get-NtlikePackages | ForEach-Object { $_.Identity }) -notcontains $NtlItem.Identity)) {
        Write-NtlikeEntry -Status 'removed' -Name $NtlItem.Name
        continue
    }
    Write-NtlikeEntry -Status 'refused' -Name $NtlItem.Name -Detail ('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
    $NtlFailures += ('{0} : retrait refusé ({1})' -f $NtlItem.Name, (Format-NtlikeCode $NtlCode))
}
if ($NtlFailures.Count -gt 0) { throw ($NtlFailures -join ' ; ') }
