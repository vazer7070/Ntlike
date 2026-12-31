# --- Langues retirées d'une édition ---
# $NtlRemove : motifs des langues retirées ; $NtlKeep : langues qui restent ; $NtlWanted : langue demandée pour le système, ou vide ;
# $NtlHasCapabilities et $NtlHasApps : ce Windows a des capacités, des applications. DISM refuse d'en faire la liste sur les autres.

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

function Get-NtlikeLanguageApps {
    # Modules d'interface livrés en application.
    if (-not $NtlHasApps -or $NtlState.NoApps) { return }
    try { $lines = @(Read-NtlikeDism '/Get-ProvisionedAppxPackages') }
    catch {
        $NtlState.NoApps = $true
        Write-Warning ('Applications non lues : ' + $_.Exception.Message)
        return
    }
    foreach ($line in $lines) {
        $match = [regex]::Match($line, '^\s*PackageName\s*:\s*(Microsoft\.LanguageExperiencePack([A-Za-z0-9-]+)_\S+)')
        if ($match.Success) { [pscustomobject]@{ Identity = $match.Groups[1].Value; Language = $match.Groups[2].Value } }
    }
}

function Get-NtlikeInstalled {
    # Identités de ce que l'image a encore.
    if ($NtlHasCapabilities) { Get-NtlikeCapabilities }
    foreach ($item in @(Get-NtlikePackages) + @(Get-NtlikeLanguageApps)) { $item.Identity }
}

function New-NtlikeRemoval([string]$Option, [string]$Identity, [string]$Name) {
    return [pscustomobject]@{ Arguments = ('{0}:{1}' -f $Option, $Identity); Identity = $Identity; Name = $Name }
}

$NtlPresent = @()
if ($NtlHasCapabilities) { $NtlPresent = @(Get-NtlikeCapabilities) }
$NtlPackages = @(Get-NtlikePackages | Where-Object { Test-NtlikeRemoved $_.Language })
$NtlApps = @(Get-NtlikeLanguageApps | Where-Object { Test-NtlikeRemoved $_.Language })
foreach ($NtlFile in @('pending.xml', 'reboot.xml')) {
    if (Test-Path -LiteralPath (Join-Path $NtlImage ('Windows\WinSxS\' + $NtlFile)) -PathType Leaf) { $NtlState.Pending = $true }
}

# DISM peut garder une langue : son interface passe toujours la première, et si elle reste, rien d'autre ne part. C'est son module ou, sans
# module, son application. La cause connue ne sert qu'à le dire.
$NtlPacks = @($NtlPackages | Where-Object { $_.Name -match $NtlMainPack })
$NtlWithPack = @($NtlPacks | ForEach-Object { $_.Language })
$NtlInterfaces = @($NtlPacks | ForEach-Object { New-NtlikeRemoval '/Remove-Package /PackageName' $_.Identity $_.Language })
$NtlInterfaces += @($NtlApps | Where-Object { $NtlWithPack -notcontains $_.Language } | ForEach-Object { New-NtlikeRemoval '/Remove-ProvisionedAppxPackage /PackageName' $_.Identity $_.Language })
foreach ($NtlItem in $NtlInterfaces) {
    if ($NtlKeep -contains $NtlItem.Name) { continue }
    $NtlCode = Invoke-NtlikeDism $NtlItem.Arguments
    if ((Test-NtlikeDismSuccess $NtlCode) -or @(Get-NtlikeInstalled) -notcontains $NtlItem.Identity) {
        Write-NtlikeEntry -Status 'removed' -Name $NtlItem.Name
        continue
    }
    $NtlReason = 'rien n''a été retiré'
    if ($NtlWithPack -contains $NtlItem.Name) {
        if ($NtlItem.Name -eq $NtlSystem) { $NtlReason += ' : c''est la langue du système' }
        elseif ($NtlState.Pending) { $NtlReason += ' : l''image a une maintenance à finir à son premier démarrage' }
    }
    $NtlReason += ' (DISM : {0})' -f (Format-NtlikeCode $NtlCode)
    Write-NtlikeEntry -Status 'refused' -Name $NtlItem.Name -Detail $NtlReason
    $NtlFailures += ('{0} : {1}' -f $NtlItem.Name, $NtlReason)
    $NtlKeep += $NtlItem.Name
}

# Puis ses composants, dans l'ordre inverse de l'ajout (la reconnaissance vocale demande la synthèse, qui demande les composants de base), les
# textes des fonctionnalités, et l'application qui doublait le module.
$NtlItems = @()
foreach ($NtlKind in @('Speech', 'TextToSpeech', 'Handwriting', 'OCR', 'Basic')) {
    foreach ($NtlIdentity in $NtlPresent) {
        $NtlParts = $NtlIdentity -split '~'
        if ($NtlParts[0] -ne "Language.$NtlKind" -or $NtlParts.Count -lt 4 -or -not (Test-NtlikeRemoved $NtlParts[3])) { continue }
        $NtlItems += New-NtlikeRemoval '/Remove-Capability /CapabilityName' $NtlIdentity $NtlIdentity
    }
}
foreach ($NtlPackage in $NtlPackages) {
    if ($NtlPackage.Name -match $NtlMainPack -or -not (Test-NtlikeRemoved $NtlPackage.Language)) { continue }
    $NtlItems += New-NtlikeRemoval '/Remove-Package /PackageName' $NtlPackage.Identity $NtlPackage.Identity
}
foreach ($NtlApp in $NtlApps) {
    if ($NtlWithPack -notcontains $NtlApp.Language -or -not (Test-NtlikeRemoved $NtlApp.Language)) { continue }
    $NtlItems += New-NtlikeRemoval '/Remove-ProvisionedAppxPackage /PackageName' $NtlApp.Identity $NtlApp.Identity
}
$NtlInstalled = @()
if ($NtlItems.Count -gt 0) { $NtlInstalled = @(Get-NtlikeInstalled) }
foreach ($NtlItem in $NtlItems) {
    # Un composant ou un texte peut être parti avec un autre paquet : DISM ne le connaît plus.
    if ($NtlInstalled -contains $NtlItem.Identity) {
        $NtlCode = Invoke-NtlikeDism $NtlItem.Arguments
        if (-not (Test-NtlikeDismSuccess $NtlCode)) {
            $NtlInstalled = @(Get-NtlikeInstalled)
            if ($NtlInstalled -contains $NtlItem.Identity) {
                Write-NtlikeEntry -Status 'refused' -Name $NtlItem.Name -Detail ('DISM : {0}' -f (Format-NtlikeCode $NtlCode))
                $NtlFailures += ('{0} : retrait refusé ({1})' -f $NtlItem.Name, (Format-NtlikeCode $NtlCode))
                continue
            }
        }
    }
    Write-NtlikeEntry -Status 'removed' -Name $NtlItem.Name
}
if ($NtlFailures.Count -gt 0) { throw ($NtlFailures -join ' ; ') }
