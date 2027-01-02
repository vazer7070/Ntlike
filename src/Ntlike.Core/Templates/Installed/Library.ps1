# =============================================================================
# Windows installé comparé à un preset, puis ramené à ce preset (Windows PowerShell 4.0 et suivants).
#
# $NtlHost : Mount (racine de Windows, « C:\ »), Online, Software et System (ruches sous HKLM), User (ruche du profil par
# défaut), Users (comptes existants compris). $NtlReference : ce que le preset demande. Une comparaison n'écrit rien.
# =============================================================================

$script:NtlApply = $false
$script:NtlDifferences = New-Object System.Collections.ArrayList
$script:NtlNotes = New-Object System.Collections.ArrayList
$script:NtlRestart = $false
$script:NtlFailures = 0
$script:NtlChanges = 0
# Retraits refaits après une mise à jour de Windows : rien n'est ajouté, démarré ni activé.
$script:NtlOnlyRemovals = $false
$script:NtlErrors = $null
# Une langue ou une capacité est venue d'un fichier, sans les derniers correctifs.
$script:NtlFromMedia = $false
$script:NtlLeft = New-Object System.Collections.ArrayList
[Ntlike.Offline.Registry]::Online = [bool]$NtlHost.Online

# Même ligne qu'une image, gardée aussi dans le journal de l'ordinateur quand il est ouvert.
$script:NtlLog = $null
function Write-NtlLine {
    param([string]$Text)
    [Console]::Out.WriteLine($Text)
    if ($script:NtlLog) {
        [System.IO.File]::AppendAllText($script:NtlLog, ([DateTime]::Now.ToString('yyyy-MM-dd HH:mm:ss ', [System.Globalization.CultureInfo]::InvariantCulture) + $Text + "`r`n"), (New-Object System.Text.UTF8Encoding($true)))
    }
}

function Add-NtlDifference {
    # Kind : present (à retirer), missing (absent) ou different.
    param([string]$Section, [string]$Kind, [string]$Name, [string]$Expected, [string]$Actual)
    foreach ($known in $script:NtlDifferences) {
        if ($known.section -eq $Section -and $known.kind -eq $Kind -and $known.name -eq $Name -and $known.expected -eq $Expected) { return }
    }
    [void]$script:NtlDifferences.Add([ordered]@{ section = $Section; kind = $Kind; name = $Name; expected = $Expected; actual = $Actual })
}

function Add-NtlNote {
    param([string]$Text)
    if ($script:NtlNotes -notcontains $Text) { [void]$script:NtlNotes.Add($Text) }
}

function Get-NtlMessage {
    param($ErrorRecord)
    return (($ErrorRecord.Exception.GetBaseException().Message) -replace '\s+', ' ').Trim()
}

# Nom de chaque partie, et sa section du rapport.
$NtlAreas = @{
    apps = 'Applications', 'components'; capabilities = 'Capacités', 'features'; features = 'Fonctionnalités', 'features'; languages = 'Langues', 'features'
    packages = 'Paquets', 'components'; paths = 'Fichiers', 'components'; tasks = 'Tâches planifiées', 'tasks'; services = 'Services', 'services'
    drivers = 'Pilotes', 'drivers'; registry = 'Réglages', 'settings'; software = 'Logiciels', 'software'; updates = 'Mises à jour', 'updates'; edition = 'Édition', 'settings'
}

# Ce qui n'a pas pu être lu, une partie entière si elle n'a pas de nom : un échec en correction ; en comparaison, le résultat est incomplet.
function Add-NtlUnread {
    param([string]$Area, [string]$Name, $ErrorRecord)
    $message = Get-NtlMessage $ErrorRecord
    $NtlSection = 'settings'
    if (-not $Name) { $Name, $NtlSection = $NtlAreas[$Area] }
    if ($script:NtlApply) {
        $script:NtlFailures++
        Write-NtlWarning ($Name + ' : ' + $message)
        Write-NtlReport -Status 'refused' -Name $Name -Detail $message
    }
    else { Add-NtlNote ('Non lu, ' + $Name.Substring(0, 1).ToLowerInvariant() + $Name.Substring(1) + ' : ' + $message) }
    if (-not $script:NtlErrors) { $script:NtlErrors = New-Object System.Collections.ArrayList }
    [void]$script:NtlErrors.Add($Area)
}

# Fait une correction et l'écrit au rapport ; un échec n'arrête pas les autres.
function Invoke-NtlChange {
    param([string]$NtlArea, [string]$NtlStatus, [string]$NtlName, [scriptblock]$NtlChange, [string]$NtlDetail)
    $NtlSection = $NtlArea
    try {
        $null = & $NtlChange
        $script:NtlChanges++
        $NtlDone = switch ($NtlStatus) { 'removed' { 'Retiré' } 'added' { 'Ajouté' } default { 'Modifié' } }
        Write-NtlLine ($NtlDone + ' : ' + $NtlName)
        Write-NtlReport -Status $NtlStatus -Name $NtlName -Detail $NtlDetail
    }
    catch {
        $script:NtlFailures++
        $NtlMessage = Get-NtlMessage $_
        Write-NtlWarning ($NtlName + ' : ' + $NtlMessage)
        Write-NtlReport -Status 'refused' -Name $NtlName -Detail $NtlMessage
    }
}

# Remplace celle des retraits d'une image : en comparaison, l'élément est noté ; en correction, il est d'abord arrêté.
function Invoke-NtlRemoval {
    param([string]$NtlLabel, [scriptblock]$NtlAction)
    if (-not $script:NtlApply) {
        Add-NtlDifference -Section $NtlSection -Kind 'present' -Name $NtlLabel
        return
    }
    Invoke-NtlChange -NtlArea $NtlSection -NtlStatus 'removed' -NtlName $NtlLabel -NtlChange {
        if ($NtlHost.Online -and $NtlBefore) { & $NtlBefore $NtlLabel }
        & $NtlAction
    }
}

# Remplace celle des retraits d'une image : ce qui est en cours d'utilisation part au prochain démarrage.
if (-not (Test-Path -LiteralPath 'Function:\Remove-NtlOfflineItem')) {
    Rename-Item -LiteralPath 'Function:\Remove-NtlItem' -NewName 'Remove-NtlOfflineItem'
}
function Remove-NtlItem {
    param([string]$Path)
    if (-not $NtlHost.Online) { return (Remove-NtlOfflineItem -Path $Path) }
    try { return (Remove-NtlOfflineItem -Path $Path) }
    catch {
        $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
        if ($null -eq $item) { return $true }
        Remove-NtlAtRestart -Item $item
        $script:NtlRestart = $true
        Write-NtlLine ('En cours d''utilisation, supprimé au prochain démarrage : ' + $Path)
        return $true
    }
}

function Remove-NtlAtRestart {
    param($Item)
    if ($Item.PSIsContainer -and -not (Test-NtlLink $Item)) {
        foreach ($child in @(Get-ChildItem -LiteralPath $Item.FullName -Force)) { Remove-NtlAtRestart -Item $child }
    }
    if (-not ('Ntlike.Installed.Files' -as [type])) {
        Add-Type -Namespace 'Ntlike.Installed' -Name 'Files' -MemberDefinition '[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool MoveFileExW(string source, string destination, int flags);'
    }
    if (-not [Ntlike.Installed.Files]::MoveFileExW($Item.FullName, $null, 4)) {
        throw (New-Object System.ComponentModel.Win32Exception([System.Runtime.InteropServices.Marshal]::GetLastWin32Error()))
    }
}

function Write-NtlSummary { param([hashtable]$Set) if ($script:NtlApply) { foreach ($line in @(Get-NtlKept -Set $Set)) { Write-NtlLine $line } } }

# Cible des cmdlets DISM : ce Windows ou un dossier.
function Get-NtlImage {
    if ($NtlHost.Online) { return @{ Online = $true } }
    return @{ Path = $NtlHost.Mount }
}

# DISM charge lui-même les ruches d'un Windows éteint et refuse celles qu'un autre programme tient : elles lui sont laissées le temps de chaque appel.
function Invoke-NtlDism {
    param([scriptblock]$NtlWork)
    if ($NtlHost.Online) { & $NtlWork; return }
    try {
        Close-NtlHives
        & $NtlWork
    }
    finally { Open-NtlHives -Tries 10 }
}

function Get-NtlPatterns {
    param([string]$List)
    $entry = $NtlReference.remove.PSObject.Properties[$List]
    if ($entry) { return [string[]]@($entry.Value) }
}

function Get-NtlProtected {
    param([string]$List)
    $entry = $NtlReference.protected.PSObject.Properties[$List]
    if ($entry) { return [string[]]@($entry.Value) }
}

function New-NtlHostSet {
    param([string]$List)
    return (New-NtlPatternSet -Patterns @(Get-NtlPatterns $List) -Protected @(Get-NtlProtected $List))
}

function Test-NtlList {
    param([string]$List)
    return (@(Get-NtlPatterns $List | Where-Object { $_ -and -not $_.StartsWith('!') }).Count -gt 0)
}

# ----- Lectures de Windows ---------------------------------------------------

# Liste refusée par un Windows qui n'en a pas : vide. Refusée par un autre, c'est une vraie erreur.
function Assert-NtlListExpected {
    param([string]$List, $ErrorRecord)
    $version = $NtlHost.Software + '\Microsoft\Windows NT\CurrentVersion'
    $build = [int][string][Ntlike.Offline.Registry]::Read($version, 'CurrentBuildNumber')
    $core = [string][Ntlike.Offline.Registry]::Read($version, 'InstallationType') -in @('Server Core', 'Nano Server')
    # Applications : Windows 8, jamais Server Core. Capacités : Windows 10.
    $lacks = $(if ($List -eq 'apps') { $core -or $build -lt 9200 } else { $build -lt 10240 })
    # 0 : registre illisible, rien ne dit que ce Windows n'a pas cette liste.
    if (-not $lacks -or $build -eq 0) { throw $ErrorRecord }
}

function Get-NtlHostPackages {
    # Applications : provisionnées pour les nouveaux comptes, puis installées pour ceux qui existent.
    $image = Get-NtlImage
    $provisioned = @()
    try { $provisioned = @(Invoke-NtlDism { Get-AppxProvisionedPackage @image }) } catch { Assert-NtlListExpected -List 'apps' -ErrorRecord $_ }
    foreach ($app in $provisioned) {
        @{ Provisioned = $true; Name = [string]$app.DisplayName; Package = [string]$app.PackageName }
    }
    if ($NtlHost.Online) {
        $installed = @()
        try { $installed = @(Get-AppxPackage -AllUsers) } catch { Assert-NtlListExpected -List 'apps' -ErrorRecord $_ }
        foreach ($app in $installed) {
            if ($app.IsFramework -or $app.IsResourcePackage -or ([string]$app.SignatureKind -eq 'System')) { continue }
            @{ Provisioned = $false; Name = [string]$app.Name; Package = [string]$app.PackageFullName }
        }
    }
}

function Get-NtlHostCapabilities {
    $image = Get-NtlImage
    $items = @()
    try { $items = @(Invoke-NtlDism { Get-WindowsCapability @image -LimitAccess }) } catch { Assert-NtlListExpected -List 'capabilities' -ErrorRecord $_ }
    foreach ($item in $items) { @{ Name = [string]$item.Name; State = [string]$item.State } }
}

function Get-NtlHostFeatures {
    $image = Get-NtlImage
    foreach ($item in @(Invoke-NtlDism { Get-WindowsOptionalFeature @image })) { @{ Name = [string]$item.FeatureName; State = [string]$item.State } }
}

function Get-NtlHostCbsPackages {
    # CurrentState 112 : installé. DISM ne montre pas les paquets masqués.
    $key = $NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($key)) {
        if ([Ntlike.Offline.Registry]::Read($key + '\' + $name, 'CurrentState') -eq 112) { $name }
    }
}

function Get-NtlHostDrivers {
    $image = Get-NtlImage
    foreach ($item in @(Invoke-NtlDism { Get-WindowsDriver @image })) {
        @{ Name = [string]$item.Driver; Original = (([string]$item.OriginalFileName) -replace '^.*\\', '') }
    }
}

# ----- Sections --------------------------------------------------------------

function Sync-NtlApps {
    if ((Test-NtlList 'appx')) {
        $set = New-NtlHostSet 'appx'
        $image = Get-NtlImage
        # Le provisionnement part d'abord : sinon Windows réinstalle l'application aux nouveaux comptes.
        foreach ($app in @(Get-NtlHostPackages)) {
            if ($null -eq (Find-NtlPattern -Set $set -Names @($app.Name, $app.Package))) { continue }
            if (-not $script:NtlApply) { Add-NtlDifference -Section 'components' -Kind 'present' -Name $app.Name; continue }
            Invoke-NtlChange -NtlArea 'components' -NtlStatus 'removed' -NtlName $app.Name -NtlDetail $app.Package -NtlChange {
                if ($app.Provisioned) {
                    $result = Invoke-NtlDism { Remove-AppxProvisionedPackage @image -PackageName $app.Package }
                    if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
                }
                else { Remove-AppxPackage -Package $app.Package -AllUsers }
            }
        }
        Write-NtlSummary -Set $set
    }
    if (Test-NtlList 'systemApps') {
        $NtlSection = 'components'
        $NtlBefore = {
            param($label)
            foreach ($app in @(Get-AppxPackage -AllUsers | Where-Object { ([string]$_.InstallLocation -like ('*\SystemApps\' + $label)) -or ([string]$_.PackageFullName -eq $label) })) {
                $store = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore'
                # Windows ne retire une application système que si elle est marquée en fin de vie pour chaque compte.
                foreach ($sid in @('S-1-5-18') + @([Ntlike.Offline.Registry]::SubKeys($store) | Where-Object { $_ -like 'S-1-5-21-*' })) {
                    [Ntlike.Offline.Registry]::CreateKey($store + '\EndOfLife\' + $sid + '\' + $app.PackageFullName)
                }
                Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $app.InstallLocation -and $_.Path.StartsWith($app.InstallLocation + '\', [System.StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
                Remove-AppxPackage -Package $app.PackageFullName -AllUsers
            }
        }
        Invoke-NtlSystemApps -patterns @(Get-NtlPatterns 'systemApps') -protected @(Get-NtlProtected 'systemApps') -software $NtlHost.Software -mount $NtlHost.Mount
    }
    if (-not $script:NtlApply) { Compare-NtlAddedApps }
}

function Compare-NtlAddedApps {
    $packages = $null
    foreach ($entry in @($NtlReference.addApps)) {
        if (-not $entry) { continue }
        if (-not $entry.match) { Add-NtlNote ('Présence non vérifiable : ' + $entry.name); continue }
        $like = ConvertTo-NtlLikePattern -Pattern $entry.match
        if ($null -eq $packages) { $packages = @(Get-NtlHostPackages) }
        if (@($packages | Where-Object { $_.Name -like $like -or $_.Package -like ($like + '_*') }).Count -eq 0) {
            Add-NtlDifference -Section 'components' -Kind 'missing' -Name $entry.name
        }
    }
}

# ISO montés par ce script, démontés dès que les capacités sont ajoutées.
$script:NtlDiscs = New-Object System.Collections.ArrayList

function Mount-NtlDisc {
    # Rend la racine d'un ISO ; un ISO déjà monté le reste.
    param([string]$Path)
    if (-not (Get-DiskImage -ImagePath $Path).Attached) {
        $null = Mount-DiskImage -ImagePath $Path -StorageType ISO -Access ReadOnly
        [void]$script:NtlDiscs.Add($Path)
    }
    for ($try = 0; $try -lt 40; $try++) {
        $letter = [string](Get-DiskImage -ImagePath $Path | Get-Volume -ErrorAction SilentlyContinue).DriveLetter
        if ($letter -match '^[A-Za-z]$') { return ($letter + ':\') }
        Start-Sleep -Milliseconds 250
    }
    throw 'ISO sans lettre de lecteur.'
}

function Dismount-NtlDiscs {
    foreach ($path in @($script:NtlDiscs)) {
        try { $null = Dismount-DiskImage -ImagePath $path } catch { Write-NtlWarning ('ISO resté monté : ' + $path + ' (' + (Get-NtlMessage $_) + ')') }
    }
    $script:NtlDiscs.Clear()
}

function Get-NtlCapabilityFolders {
    # Dossiers des paquets de chaque source : Windows ne parcourt pas les sous-dossiers.
    foreach ($path in @(@($NtlReference.languageSources) + @($NtlReference.capabilitySource) | Where-Object { $_ })) {
        try {
            if (-not (Test-Path -LiteralPath $path)) { throw 'source introuvable' }
            $root = $path
            if ($path -match '\.iso$') { $root = Mount-NtlDisc -Path $path }
            $folders = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force -Filter '*.cab' -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -like '*~31bf3856ad364e35~*' } | ForEach-Object { $_.DirectoryName } | Select-Object -Unique)
            if ($folders.Count -eq 0) { $folders = @($root) }
            $folders
        }
        catch { Write-NtlWarning ($path + ' : ' + (Get-NtlMessage $_)) }
    }
}

function Sync-NtlCapabilities {
    $added = @($NtlReference.addCapabilities | Where-Object { $_ })
    if (-not (Test-NtlList 'capabilities') -and $added.Count -eq 0) { return }
    $set = New-NtlHostSet 'capabilities'
    $image = Get-NtlImage
    $items = @(Get-NtlHostCapabilities)
    foreach ($item in $items) {
        if ($item.State -notin @('Installed', 'InstallPending')) { continue }
        if ($null -eq (Find-NtlPattern -Set $set -Names @($item.Name, ($item.Name -split '~')[0]))) { continue }
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'components' -Kind 'present' -Name $item.Name; continue }
        Invoke-NtlChange -NtlArea 'components' -NtlStatus 'removed' -NtlName $item.Name -NtlChange {
            $result = Invoke-NtlDism { Remove-WindowsCapability @image -Name $item.Name }
            if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
        }
    }
    Write-NtlSummary -Set $set
    $folders = $null
    try {
        foreach ($name in $added) {
            $like = ConvertTo-NtlLikePattern -Pattern $name
            $found = @($items | Where-Object { $_.Name -like $like -or ($_.Name -split '~')[0] -like $like })
            if (@($found | Where-Object { $_.State -in @('Installed', 'InstallPending') }).Count -gt 0) { continue }
            if (-not $script:NtlApply) { Add-NtlDifference -Section 'features' -Kind 'missing' -Name $name; continue }
            if ($null -eq $folders) { $folders = @(Get-NtlCapabilityFolders) }
            Invoke-NtlChange -NtlArea 'features' -NtlStatus 'added' -NtlName $name -NtlChange {
                if ($found.Count -eq 0) { throw 'capacité inconnue de cette version de Windows' }
                $source = @{}
                if ($folders.Count -gt 0) { $source['Source'] = [string[]]$folders; $script:NtlFromMedia = $true }
                if ($NtlReference.limitAccess -and ($folders.Count -gt 0 -or $NtlReference.capabilitySource -or @($NtlReference.languageSources | Where-Object { $_ }).Count -gt 0)) { $source['LimitAccess'] = $true }
                $result = Invoke-NtlDism { Add-WindowsCapability @image -Name $found[0].Name @source }
                if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
            }
        }
    }
    finally { Dismount-NtlDiscs }
}

function Test-NtlSysmonRules {
    # Sysmon garde au Registre l'empreinte du fichier qu'il a lu. Microsoft ne dit pas sous quel nom : seule la même empreinte répond.
    param([byte[]]$Content)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { $hash = 'SHA256=' + [BitConverter]::ToString($sha.ComputeHash($Content)).Replace('-', '') } finally { $sha.Dispose() }
    $key = (Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Services') + '\SysmonDrv\Parameters'
    foreach ($name in @([Ntlike.Offline.Registry]::ValueNames($key))) {
        $value = [Ntlike.Offline.Registry]::Read($key, $name)
        if ($value -is [string] -and $value -eq $hash) { return $true }
    }
    return $false
}

function Invoke-NtlSysmon {
    # « -i » l'installe, « -c » lui donne une autre configuration.
    param([string]$Verb, [byte[]]$Content)
    if (-not $Content) { Invoke-NtlTool -File 'Sysmon.exe' -Arguments @($Verb); return }
    $file = [System.IO.Path]::GetTempFileName()
    try {
        [System.IO.File]::WriteAllBytes($file, $Content)
        Invoke-NtlTool -File 'Sysmon.exe' -Arguments @($Verb, $file)
    }
    finally { [System.IO.File]::Delete($file) }
}

function Sync-NtlFeatures {
    Sync-NtlFeatureList
    if (-not $NtlReference.sysmon) { return }
    if (-not $NtlHost.Online) { Add-NtlNote 'Sysmon : seulement sur un Windows démarré.'; return }
    $services = @(Get-Service -Name 'sysmon*' -ErrorAction SilentlyContinue)
    $stopped = @($services | Where-Object { [string]$_.Status -ne 'Running' })
    $rules = $null
    if ($NtlReference.sysmon.configuration) { $rules = [Convert]::FromBase64String($NtlReference.sysmon.configuration) }
    $loaded = $services.Count -eq 0 -or -not $rules -or (Test-NtlSysmonRules -Content $rules)
    if (-not $script:NtlApply) {
        if ($services.Count -eq 0 -or $stopped.Count -gt 0) { Add-NtlDifference -Section 'features' -Kind 'different' -Name 'Surveillance de Sysmon' -Expected 'en marche' -Actual 'arrêtée' }
        elseif (-not $loaded) { Add-NtlNote 'Sysmon : configuration non comparée.' }
        return
    }
    if ($services.Count -eq 0 -or $stopped.Count -gt 0) {
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'changed' -NtlName 'Surveillance de Sysmon' -NtlDetail 'en marche' -NtlChange {
            if ($services.Count -eq 0) { Invoke-NtlSysmon -Verb '-i' -Content $rules; return }
            foreach ($service in $stopped) { Start-Service -Name $service.Name -ErrorAction Stop }
        }
    }
    if (-not $loaded) {
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'changed' -NtlName 'Configuration de Sysmon' -NtlDetail 'chargée' -NtlChange { Invoke-NtlSysmon -Verb '-c' -Content $rules }
    }
}

function Sync-NtlFeatureList {
    $added = @($NtlReference.enableFeatures | Where-Object { $_ })
    if (-not (Test-NtlList 'features') -and $added.Count -eq 0) { return }
    $set = New-NtlHostSet 'features'
    $image = Get-NtlImage
    $items = @(Get-NtlHostFeatures)
    foreach ($item in $items) {
        $enabled = $item.State -in @('Enabled', 'EnablePending')
        if (-not $enabled -and -not ($NtlReference.removePayload -and $item.State -eq 'Disabled')) { continue }
        if ($null -eq (Find-NtlPattern -Set $set -Names @($item.Name))) { continue }
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'features' -Kind 'different' -Name $item.Name -Expected 'désactivée' -Actual $(if ($enabled) { 'activée' } else { 'fichiers présents' }); continue }
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'changed' -NtlName $item.Name -NtlDetail 'désactivée' -NtlChange {
            $payload = @{}
            if ($NtlReference.removePayload) { $payload['Remove'] = $true }
            if ($NtlHost.Online) { $payload['NoRestart'] = $true }
            $result = Invoke-NtlDism { Disable-WindowsOptionalFeature @image -FeatureName $item.Name @payload }
            if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
        }
    }
    Write-NtlSummary -Set $set
    foreach ($name in $added) {
        $like = ConvertTo-NtlLikePattern -Pattern $name
        $found = @($items | Where-Object { $_.Name -like $like })
        $waiting = @($found | Where-Object { $_.State -notin @('Enabled', 'EnablePending') })
        if ($found.Count -gt 0 -and $waiting.Count -eq 0) { continue }
        if ($found.Count -eq 0 -and 'NetFx3' -like $like) {
            # Depuis Windows 11 26H1, un programme de Microsoft l'installe : ce n'est plus une fonctionnalité.
            if ([Ntlike.Offline.Registry]::Read($NtlHost.Software + '\Microsoft\NET Framework Setup\NDP\v3.5', 'Install') -eq 1) { continue }
            if ($script:NtlApply) { Add-NtlNote '.NET Framework 3.5 : son programme d''installation reste à lancer.'; continue }
        }
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'features' -Kind 'different' -Name $name -Expected 'activée' -Actual $(if ($found.Count) { 'désactivée' } else { 'absente' }); continue }
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'changed' -NtlName $name -NtlDetail 'activée' -NtlChange {
            if ($found.Count -eq 0) { throw 'fonctionnalité inconnue de cette version de Windows' }
            $source = @{}
            if ($NtlReference.featureSource -and (Test-Path -LiteralPath $NtlReference.featureSource)) { $source['Source'] = $NtlReference.featureSource; $source['LimitAccess'] = [bool]$NtlReference.limitAccess }
            if ($NtlHost.Online) { $source['NoRestart'] = $true }
            foreach ($feature in $waiting) {
                $result = Invoke-NtlDism { Enable-WindowsOptionalFeature @image -FeatureName $feature.Name -All @source }
                if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
            }
        }
    }
}

function Sync-NtlPackages {
    if (-not (Test-NtlList 'packages')) { return }
    $set = New-NtlHostSet 'packages'
    $image = Get-NtlImage
    $found = @(Get-NtlHostCbsPackages | Where-Object { $null -ne (Find-NtlPattern -Set $set -Names @($_)) })
    if (-not $script:NtlApply) {
        foreach ($name in $found) { Add-NtlDifference -Section 'components' -Kind 'present' -Name $name }
        return
    }
    $key = $NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\'
    foreach ($name in $found) {
        # Un paquet part quelquefois avec un autre.
        if ([Ntlike.Offline.Registry]::Read($key + $name, 'CurrentState') -ne 112) { continue }
        Invoke-NtlChange -NtlArea 'components' -NtlStatus 'removed' -NtlName $name -NtlChange {
            if ([Ntlike.Offline.Registry]::Read($key + $name, 'Visibility') -ne 1) { [Ntlike.Offline.Registry]::Write($key + $name, 'Visibility', [int]1) }
            [void][Ntlike.Offline.Registry]::DeleteKey($key + $name + '\Owners')
            $quiet = @{}
            if ($NtlHost.Online) { $quiet['NoRestart'] = $true }
            $result = Invoke-NtlDism { Remove-WindowsPackage @image -PackageName $name @quiet }
            if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
        }
    }
    Write-NtlSummary -Set $set
}

function Sync-NtlPaths {
    if (-not (Test-NtlList 'paths')) { return }
    Sync-NtlServiceDependencies
    $NtlBefore = {
        param($label)
        $folder = (Join-Path $NtlHost.Mount $label)
        Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.Path -and ($_.Path -eq $folder -or $_.Path.StartsWith($folder + '\', [System.StringComparison]::OrdinalIgnoreCase)) } | Stop-Process -Force -ErrorAction SilentlyContinue
    }
    Invoke-NtlPaths -patterns @(Get-NtlPatterns 'paths') -protected @(Get-NtlProtected 'paths') -services @(Get-NtlProtected 'services') -system $NtlHost.System -mount $NtlHost.Mount
}

function Sync-NtlServiceDependencies {
    # Avant les retraits de fichiers et de services : un service qui n'a plus besoin d'un autre ne le garde pas.
    foreach ($entry in @($NtlReference.serviceDependencies)) {
        if (-not $entry) { continue }
        $key = (Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Services') + '\' + $entry.name
        $current = @([Ntlike.Offline.Registry]::Read($key, 'DependOnService') | Where-Object { $_ })
        $found = @($current | Where-Object { @($entry.dependencies) -contains $_ })
        if ($found.Count -eq 0) { continue }
        $detail = 'ne dépend plus de ' + ($found -join ', ')
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'services' -Kind 'different' -Name $entry.name -Expected $detail -Actual ('dépend de ' + ($current -join ', ')); continue }
        Invoke-NtlChange -NtlArea 'services' -NtlStatus 'changed' -NtlName $entry.name -NtlDetail $detail -NtlChange {
            $left = [string[]]@($current | Where-Object { $found -notcontains $_ })
            if ($left.Count -eq 0) { [void][Ntlike.Offline.Registry]::DeleteValue($key, 'DependOnService') }
            else { [Ntlike.Offline.Registry]::Write($key, 'DependOnService', $left) }
            # Le gestionnaire garde l'ancienne liste en mémoire, sauf s'il l'apprend lui-même ; « + » y désigne un groupe.
            if ($NtlHost.Online) {
                $groups = @([Ntlike.Offline.Registry]::Read($key, 'DependOnGroup') | Where-Object { $_ } | ForEach-Object { '+' + $_ })
                $null = & (Join-Path $env:SystemRoot 'System32\sc.exe') config $entry.name 'depend=' $(if ($left.Count + $groups.Count -eq 0) { '/' } else { @($left + $groups) -join '/' })
            }
        }
    }
}

function Sync-NtlServices {
    Sync-NtlServiceDependencies
    if (Test-NtlList 'services') {
        $NtlBefore = {
            param($label)
            if (Get-Service -Name $label -ErrorAction SilentlyContinue) {
                Stop-Service -Name $label -Force -ErrorAction SilentlyContinue
                # Le gestionnaire oublie le service ; sa clé part ensuite, protégée ou non.
                $null = & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $label
                $script:NtlRestart = $true
            }
        }
        Invoke-NtlServices -patterns @(Get-NtlPatterns 'services') -protected @(Get-NtlProtected 'services') -system $NtlHost.System
    }
    $names = @('au démarrage', 'système', 'automatique', 'manuel', 'désactivé')
    $services = (Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Services')
    foreach ($entry in @($NtlReference.services)) {
        if (-not $entry) { continue }
        $key = $services + '\' + $entry.name
        $start = [Ntlike.Offline.Registry]::Read($key, 'Start')
        if ($null -eq $start) { continue }
        $delayed = [Ntlike.Offline.Registry]::Read($key, 'DelayedAutostart') -eq 1
        if ($start -eq $entry.start -and ($start -ne 2 -or $delayed -eq [bool]$entry.delayed)) { continue }
        $actual = $names[[Math]::Min([Math]::Max([int]$start, 0), 4)] + $(if ($start -eq 2 -and $delayed) { ' différé' } else { '' })
        $expected = $names[$entry.start] + $(if ($entry.delayed) { ' différé' } else { '' })
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'services' -Kind 'different' -Name $entry.name -Expected $expected -Actual $actual; continue }
        Invoke-NtlChange -NtlArea 'services' -NtlStatus 'changed' -NtlName $entry.name -NtlDetail $expected -NtlChange {
            [Ntlike.Offline.Registry]::Write($key, 'Start', [int]$entry.start)
            if ($entry.delayed) { [Ntlike.Offline.Registry]::Write($key, 'DelayedAutostart', [int]1) }
            else { [void][Ntlike.Offline.Registry]::DeleteValue($key, 'DelayedAutostart') }
            # Le gestionnaire garde l'ancien mode en mémoire jusqu'au redémarrage, sauf s'il l'apprend lui-même.
            if ($NtlHost.Online -and $entry.start -ge 2) {
                $mode = switch ([int]$entry.start) { 2 { if ($entry.delayed) { 'delayed-auto' } else { 'auto' } } 3 { 'demand' } default { 'disabled' } }
                $null = & (Join-Path $env:SystemRoot 'System32\sc.exe') config $entry.name 'start=' $mode
                if ($entry.start -eq 4) { Stop-Service -Name $entry.name -Force -ErrorAction SilentlyContinue }
            }
        }
    }
}

function Get-NtlScheduledTasks {
    # Toutes les tâches, par le planificateur : les cmdlets sont bien plus lentes.
    $scheduler = New-Object -ComObject 'Schedule.Service'
    $scheduler.Connect()
    $folders = New-Object System.Collections.Queue
    $folders.Enqueue($scheduler.GetFolder('\'))
    while ($folders.Count -gt 0) {
        $folder = $folders.Dequeue()
        foreach ($child in @($folder.GetFolders(0))) { $folders.Enqueue($child) }
        foreach ($task in @($folder.GetTasks(1))) { $task }
    }
}

function Sync-NtlTasks {
    if (Test-NtlList 'tasks') {
        $NtlBefore = {
            param($label)
            $scheduler = New-Object -ComObject 'Schedule.Service'
            $scheduler.Connect()
            $at = $label.LastIndexOf('\')
            $folder = $scheduler.GetFolder($(if ($at -gt 0) { $label.Substring(0, $at) } else { '\' }))
            try { $folder.DeleteTask($label.Substring($at + 1), 0) } catch { $null = $_ }
        }
        Invoke-NtlTasks -patterns @(Get-NtlPatterns 'tasks') -protected @(Get-NtlProtected 'tasks') -software $NtlHost.Software -mount $NtlHost.Mount
    }
    $enabled = @($NtlReference.enableTasks | Where-Object { $_ })
    if (-not (Test-NtlList 'disabledTasks') -and $enabled.Count -eq 0) { return }
    if (-not $NtlHost.Online) { Add-NtlNote 'Tâches activées ou désactivées : seulement sur un Windows démarré.'; return }
    $disable = New-NtlHostSet 'disabledTasks'
    $enable = New-NtlPatternSet -Patterns $enabled
    foreach ($task in @(Get-NtlScheduledTasks)) {
        $path = [string]$task.Path
        $names = @($path, $path.TrimStart('\'))
        # Une tâche demandée dans les deux listes est activée.
        $on = $null -ne (Find-NtlPattern -Set $enable -Names $names)
        if ([bool]$task.Enabled -eq $on -or (-not $on -and $null -eq (Find-NtlPattern -Set $disable -Names $names))) { continue }
        if ($on -and $script:NtlOnlyRemovals) { continue }
        $wanted = $(if ($on) { 'activée' } else { 'désactivée' })
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'tasks' -Kind 'different' -Name $path -Expected $wanted -Actual $(if ($on) { 'désactivée' } else { 'activée' }); continue }
        Invoke-NtlChange -NtlArea 'tasks' -NtlStatus 'changed' -NtlName $path -NtlDetail $wanted -NtlChange { $task.Enabled = $on }
    }
}

function Sync-NtlDrivers {
    if (Test-NtlList 'drivers') {
        $set = New-NtlHostSet 'drivers'
        $image = Get-NtlImage
        foreach ($driver in @(Get-NtlHostDrivers)) {
            if ($null -eq (Find-NtlPattern -Set $set -Names @($driver.Name, $driver.Original))) { continue }
            $label = $driver.Original + ' (' + $driver.Name + ')'
            if (-not $script:NtlApply) { Add-NtlDifference -Section 'drivers' -Kind 'present' -Name $label; continue }
            Invoke-NtlChange -NtlArea 'drivers' -NtlStatus 'removed' -NtlName $label -NtlChange {
                if (-not $NtlHost.Online) { $null = Invoke-NtlDism { Remove-WindowsDriver @image -Driver $driver.Name } }
                elseif ([Environment]::OSVersion.Version.Build -lt 14393) { Invoke-NtlTool -File 'pnputil.exe' -Arguments @('-f', '-d', $driver.Name) }
                else { Invoke-NtlTool -File 'pnputil.exe' -Arguments @('/delete-driver', $driver.Name, '/uninstall', '/force') }
            }
        }
    }
    if ($script:NtlApply -or -not $NtlHost.Online -or -not $NtlReference.checkDevices) { return }
    foreach ($device in @(Get-CimInstance -ClassName 'Win32_PnPEntity' -Filter 'ConfigManagerErrorCode <> 0' -ErrorAction SilentlyContinue)) {
        $code = [int]$device.ConfigManagerErrorCode
        # 22 : désactivé par une personne ; 45 : débranché.
        if ($code -in @(22, 45)) { continue }
        $name = [string]$device.Name
        if (-not $name) { $name = [string]$device.DeviceID }
        if ($code -eq 28) { Add-NtlDifference -Section 'drivers' -Kind 'missing' -Name $name -Actual 'sans pilote' }
        else { Add-NtlDifference -Section 'drivers' -Kind 'different' -Name $name -Expected 'en marche' -Actual ('erreur ' + $code) }
    }
}

# Lance un programme de Windows ; un code autre que 0, 3010 ou 1641 est un échec.
function Invoke-NtlTool {
    param([string]$File, [string[]]$Arguments, [int[]]$Success = @(0))
    $path = Join-Path (Join-Path $env:SystemRoot 'System32') $File
    if (-not [System.IO.File]::Exists($path)) { throw ('Programme introuvable : ' + $path) }
    # Avec « Stop », Windows PowerShell 5.1 arrête l'appel à la première ligne écrite sur la sortie d'erreur, avant le code de sortie.
    $ErrorActionPreference = 'Continue'
    $output = @(& $path @Arguments 2>&1 | ForEach-Object { ([string]$_).Trim() } | Where-Object { $_ })
    if ($LASTEXITCODE -in @(3010, 1641)) { $script:NtlRestart = $true; return }
    if ($LASTEXITCODE -notin $Success) { throw ('{0} : code {1}. {2}' -f $File, $LASTEXITCODE, (@($output | Select-Object -Last 2) -join ' ')) }
}

# ----- Registre --------------------------------------------------------------

function Get-NtlKey {
    # Clé « comme sur un Windows démarré » vers celle à ouvrir ; $null si la ruche n'est pas chargée.
    param([string]$Key, [string]$User = $NtlHost.User)
    $root, $rest = $Key -split '\\', 2
    switch ($root.ToUpperInvariant()) {
        'HKLM' {
            $hive, $path = $rest -split '\\', 2
            if ($hive -eq 'SOFTWARE') { return ($NtlHost.Software + '\' + $path) }
            if ($hive -ne 'SYSTEM') { if ($NtlHost.Online) { return $rest } else { return $null } }
            if (-not $NtlHost.Online) {
                $current = [Ntlike.Offline.Registry]::Read($NtlHost.System + '\Select', 'Current')
                $path = $path -replace '^CurrentControlSet(?=\\|$)', ('ControlSet{0:d3}' -f [int]$current)
            }
            return ($NtlHost.System + '\' + $path)
        }
        'HKCR' { return ($NtlHost.Software + '\Classes\' + $rest) }
        'HKCU' { if ($User) { return ($User + '\' + $rest) } else { return $null } }
        'HKU' { if ($NtlHost.Online) { return ('HKU\' + $rest) } else { return $null } }
    }
    return $null
}

function ConvertTo-NtlValueText {
    param($Value)
    if ($null -eq $Value) { return $null }
    if ($Value -is [byte[]]) { return ([BitConverter]::ToString($Value) -replace '-', '').ToLowerInvariant() }
    if ($Value -is [array]) { return ($Value -join "`n") }
    if ($Value -is [int]) { return ([uint32]([long]$Value -band 0xFFFFFFFFL)).ToString([System.Globalization.CultureInfo]::InvariantCulture) }
    return [string]$Value
}

function Get-NtlUsers {
    # Profil par défaut, puis chaque compte existant dont la ruche est chargée ou peut l'être.
    if ($NtlHost.User) { @{ Name = 'Nouveaux comptes'; Root = $NtlHost.User } }
    if ($NtlHost.Users) { Get-NtlAccounts }
}

function Get-NtlAccounts {
    # Comptes existants d'un Windows démarré.
    if (-not $NtlHost.Online) { return }
    $profiles = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    foreach ($sid in [Ntlike.Offline.Registry]::SubKeys($profiles)) {
        if ($sid -notlike 'S-1-5-21-*' -and $sid -notlike 'S-1-12-1-*') { continue }
        $folder = [Environment]::ExpandEnvironmentVariables([string][Ntlike.Offline.Registry]::Read($profiles + '\' + $sid, 'ProfileImagePath'))
        $name = ($folder -replace '^.*\\', '')
        if ([Ntlike.Offline.Registry]::Exists('HKU\' + $sid + '\Software')) { @{ Name = $name; Root = 'HKU\' + $sid; Classes = 'HKU\' + $sid + '_Classes' }; continue }
        $file = Join-Path $folder 'NTUSER.DAT'
        # Une comparaison ne décharge pas la ruche d'une correction en cours : elle a ses propres noms.
        $root = $(if ($script:NtlApply) { 'NTLIKE_USER_' } else { 'NTLIKE_READ_' }) + ($sid -replace '^.*-', '')
        if (Test-Path -LiteralPath $file) { @{ Name = $name; Root = $root; File = $file; ClassesFile = (Join-Path $folder 'AppData\Local\Microsoft\Windows\UsrClass.dat') } }
    }
}

function Mount-NtlUserHive {
    param([string]$Name, [string]$File)
    # Une exécution interrompue l'a laissée chargée.
    if ([Ntlike.Offline.Registry]::Exists($Name)) { Dismount-NtlUserHive -Name $Name }
    Invoke-NtlTool -File 'reg.exe' -Arguments @('load', ('HKLM\' + $Name), $File)
}

function Dismount-NtlUserHive {
    param([string]$Name)
    [GC]::Collect(); [GC]::WaitForPendingFinalizers()
    for ($try = 1; ; $try++) {
        try { Invoke-NtlTool -File 'reg.exe' -Arguments @('unload', ('HKLM\' + $Name)); return }
        catch { if ($try -ge 5) { throw }; Start-Sleep -Seconds 1 }
    }
}

# Copie du profil par défaut, pour le lire sans y toucher.
function Open-NtlDefaultUser {
    param([switch]$Write)
    if ($NtlHost.User -or -not (Test-Path -LiteralPath (Join-Path $NtlHost.Mount 'Users\Default\NTUSER.DAT'))) { return $null }
    $file = Join-Path $NtlHost.Mount 'Users\Default\NTUSER.DAT'
    $folder = $null
    $name = 'NTLIKE_INSTALLED_USER'
    if (-not $Write) {
        $name = 'NTLIKE_INSTALLED_COPY'
        $folder = Join-Path ([System.IO.Path]::GetTempPath()) ('ntlike-profil-' + [Guid]::NewGuid().ToString('N'))
        $null = New-Item -ItemType Directory -Path $folder
        $copy = Join-Path $folder 'NTUSER.DAT'
        Copy-Item -LiteralPath $file -Destination $copy
        $file = $copy
    }
    try { Mount-NtlUserHive -Name $name -File $file }
    catch {
        Add-NtlUnread -Area 'registry' -Name 'Réglages des nouveaux comptes' -ErrorRecord $_
        if ($folder) { Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue }
        return $null
    }
    $NtlHost.User = $name
    return @{ Folder = $folder; Name = $name }
}

function Close-NtlDefaultUser {
    param($Opened)
    if (-not $Opened) { return }
    $NtlHost.User = ''
    try { Dismount-NtlUserHive -Name $Opened.Name }
    finally { if ($Opened.Folder) { Remove-Item -LiteralPath $Opened.Folder -Recurse -Force -ErrorAction SilentlyContinue } }
}

# Donnée et type d'une valeur ; $null si elle est absente.
function Get-NtlRawValue {
    param([string]$Key, [string]$Name)
    $type = 0
    $data = [Ntlike.Offline.Registry]::ReadBytes($Key, $Name, [ref]$type)
    if ($null -ne $data) { return @{ Type = $type; Hex = ([BitConverter]::ToString($data) -replace '-', '').ToLowerInvariant() } }
}

function Get-NtlTypeName {
    param([int]$Type)
    $names = @{ 0 = 'REG_NONE'; 1 = 'REG_SZ'; 2 = 'REG_EXPAND_SZ'; 3 = 'REG_BINARY'; 4 = 'REG_DWORD'; 7 = 'REG_MULTI_SZ'; 11 = 'REG_QWORD' }
    if ($names.ContainsKey($Type)) { return $names[$Type] }
    return 'type ' + $Type
}

# Compare une opération à une clé ; renvoie $null si elle est déjà faite, sinon la donnée actuelle (« absent »).
function Get-NtlOperationState {
    param($Operation, [string]$Key)
    $exists = [Ntlike.Offline.Registry]::Exists($Key)
    switch ($Operation.kind) {
        'deleteKey' { if ($exists) { return 'présente' } else { return $null } }
        'createKey' { if ($exists) { return $null } else { return 'absente' } }
        'deleteValue' { if ($exists -and $null -ne ([Ntlike.Offline.Registry]::Read($Key, [string]$Operation.name))) { return 'présente' } else { return $null } }
    }
    if ($Operation.ifKey -and -not $exists) { return $null }
    $raw = Get-NtlRawValue -Key $Key -Name ([string]$Operation.name)
    if ($null -eq $raw) { return 'absente' }
    if ($Operation.hidden) {
        $secret = $NtlSecrets[[string]$Operation.id]
        if (-not $secret) { Add-NtlNote ('Valeur secrète non vérifiée : ' + $Operation.setting); return $null }
        if ($raw.Type -eq [int]$Operation.type -and $raw.Hex -eq $secret) { return $null }
        return 'autre valeur'
    }
    $actual = ConvertTo-NtlValueText ([Ntlike.Offline.Registry]::Read($Key, [string]$Operation.name))
    if ($raw.Type -ne [int]$Operation.type) { return ($actual + ' (' + (Get-NtlTypeName $raw.Type) + ')') }
    if ($actual -ceq [string]$Operation.text) { return $null }
    return $actual
}

function Set-NtlOperation {
    param($Operation, [string]$Key)
    if ($Operation.ifKey -and -not [Ntlike.Offline.Registry]::Exists($Key)) { return }
    switch ($Operation.kind) {
        'deleteKey' { [void][Ntlike.Offline.Registry]::DeleteKey($Key) }
        'createKey' { [Ntlike.Offline.Registry]::CreateKey($Key) }
        'deleteValue' { [void][Ntlike.Offline.Registry]::DeleteValue($Key, [string]$Operation.name) }
        default {
            $bytes = [string]$Operation.bytes
            if ($Operation.hidden) {
                $bytes = $NtlSecrets[[string]$Operation.id]
                if (-not $bytes) { throw 'valeur secrète non fournie' }
            }
            # Pas de fonction : ses paramètres peuvent finir dans un journal de Windows.
            $data = [byte[]](@(0) * ($bytes.Length / 2))
            for ($i = 0; $i -lt $data.Length; $i++) { $data[$i] = [Convert]::ToByte($bytes.Substring($i * 2, 2), 16) }
            [Ntlike.Offline.Registry]::WriteBytes($Key, [string]$Operation.name, [int]$Operation.type, $data)
            # UCPD laisse croire à une écriture réussie.
            $raw = Get-NtlRawValue -Key $Key -Name ([string]$Operation.name)
            if ($null -eq $raw -or $raw.Type -ne [int]$Operation.type -or $raw.Hex -ne $bytes) { throw 'écriture refusée par Windows' }
        }
    }
}

function Sync-NtlRegistry {
    $operations = @($NtlReference.registry | Where-Object { $_ })
    if ($operations.Count -eq 0) { return }
    $personal = @($operations | Where-Object { $_.key -like 'HKCU\*' })
    $classes = @($personal | Where-Object { $_.key -match '^HKCU\\Software\\Classes(\\|$)' })
    $opened = $null
    if ($personal.Count -gt 0) { $opened = Open-NtlDefaultUser -Write:$script:NtlApply }
    try {
        $accounts = @()
        if ($personal.Count -gt 0) { $accounts = @(Get-NtlUsers) }
        foreach ($account in @(@{ Name = ''; Root = '' }) + $accounts) {
            $mounted = @()
            try {
                if ($account.File) {
                    try {
                        Mount-NtlUserHive -Name $account.Root -File $account.File
                        $mounted += $account.Root
                        if ($classes.Count -gt 0) {
                            Mount-NtlUserHive -Name ($account.Root + '_Classes') -File $account.ClassesFile
                            $account.Classes = $account.Root + '_Classes'
                            $mounted += $account.Classes
                        }
                    }
                    catch { Add-NtlUnread -Area 'registry' -Name ('Compte ' + $account.Name) -ErrorRecord $_ }
                    if ($mounted.Count -eq 0) { continue }
                }
                Sync-NtlRegistryRoot -Operations $operations -Account $account
                if ($account.Root -and $account.Root -eq $NtlHost.User -and $classes.Count -gt 0) { Sync-NtlFirstLogon -Operations $classes }
            }
            finally { foreach ($name in $mounted) { Dismount-NtlUserHive -Name $name } }
        }
    }
    finally { Close-NtlDefaultUser $opened }
}

# HKCU\Software\Classes n'existe qu'après la première session : un nouveau compte l'écrit lui-même, une fois.
function Sync-NtlFirstLogon {
    param($Operations)
    foreach ($operation in @($Operations | Where-Object { $_.hidden })) { Add-NtlNote ('Valeur secrète absente des nouveaux comptes : ' + $operation.setting) }
    $content = [string]$NtlReference.classesScript
    if (-not $content) { return }
    $folder = Join-Path $NtlHost.Mount 'Windows\Setup\NTLike'
    # L'image le fait déjà.
    $image = Join-Path $folder 'Scripts\UserFirstLogon.ps1'
    if (Test-Path -LiteralPath $image -PathType Leaf) {
        $text = [System.IO.File]::ReadAllText($image)
        if (@($Operations | Where-Object { -not $_.hidden -and $text.IndexOf(([string]$_.key).Substring(5), [System.StringComparison]::OrdinalIgnoreCase) -lt 0 }).Count -eq 0) { return }
    }
    $file = Join-Path $folder 'Classes.ps1'
    $key = $NtlHost.User + '\Software\Microsoft\Windows\CurrentVersion\RunOnce'
    $command = '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "%SystemRoot%\Setup\NTLike\Classes.ps1"'
    $current = $null
    if (Test-Path -LiteralPath $file -PathType Leaf) { $current = [System.IO.File]::ReadAllText($file) }
    if ($current -ceq $content -and [string][Ntlike.Offline.Registry]::Read($key, 'NTLikeClasses') -ceq $command) { return }
    $name = 'HKCU\Software\Classes (Nouveaux comptes)'
    if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'missing' -Name $name; return }
    Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName $name -NtlDetail 'à la première session' -NtlChange {
        $null = New-Item -ItemType Directory -Path $folder -Force
        [System.IO.File]::WriteAllText($file, $content, (New-Object System.Text.UTF8Encoding($true)))
        [Ntlike.Offline.Registry]::WriteBytes($key, 'NTLikeClasses', 2, [System.Text.Encoding]::Unicode.GetBytes($command + "`0"))
    }
}

function Sync-NtlRegistryRoot {
    param($Operations, $Account)
    $user = [string]$Account.Root
    # Un réglage est une seule ligne, quel que soit le nombre de ses valeurs.
    $states = [ordered]@{}
    foreach ($operation in $Operations) {
        $personal = $operation.key -like 'HKCU\*'
        if ($personal -ne [bool]$user) { continue }
        $key = Get-NtlKey -Key $operation.key -User $user
        if ($personal -and $operation.key -match '^HKCU\\Software\\Classes(\\|$)') {
            # Compte non lu, déjà signalé ; nouveau compte : Sync-NtlFirstLogon.
            if (-not $Account.Classes) { continue }
            $key = $Account.Classes + ($operation.key -replace '^HKCU\\Software\\Classes', '')
        }
        if (-not $key) { Add-NtlNote ('Ruche non lue : ' + $operation.key); continue }
        if ($operation.file -and -not (Test-Path -LiteralPath (Join-Path $NtlHost.Mount $operation.file) -PathType Leaf)) {
            # Le registre ne désigne jamais un fichier absent.
            if ($script:NtlApply) { [void]$script:NtlLeft.Add([string]$operation.setting) }
            else { Add-NtlDifference -Section $operation.section -Kind 'missing' -Name $operation.setting }
            continue
        }
        $actual = Get-NtlOperationState -Operation $operation -Key $key
        if ($null -eq $actual) { continue }
        $label = [string]$operation.setting
        if (-not $states.Contains($label)) { $states[$label] = New-Object System.Collections.ArrayList }
        [void]$states[$label].Add(@{ Operation = $operation; Key = $key; Actual = $actual })
    }
    foreach ($label in @($states.Keys)) {
        $name = $label
        if ($user) { $name = $label + ' (' + $Account.Name + ')' }
        $first = $states[$label][0]
        if (-not $script:NtlApply) {
            $expected = switch ($first.Operation.kind) { 'deleteKey' { 'absente' } 'deleteValue' { 'absente' } 'createKey' { 'présente' } default { if ($first.Operation.hidden) { 'valeur secrète' } else { [string]$first.Operation.text } } }
            if ($first.Operation.name) { $expected = $first.Operation.name + ' = ' + $expected }
            Add-NtlDifference -Section $first.Operation.section -Kind 'different' -Name $name -Expected $expected -Actual $first.Actual
            continue
        }
        $entries = $states[$label]
        Invoke-NtlChange -NtlArea $first.Operation.section -NtlStatus 'changed' -NtlName $name -NtlChange {
            foreach ($entry in $entries) { Set-NtlOperation -Operation $entry.Operation -Key $entry.Key }
        }
    }
}

# ----- Logiciels et mises à jour ---------------------------------------------

function Get-NtlInstalledNames {
    foreach ($view in @('SOFTWARE\', 'SOFTWARE\WOW6432Node\')) {
        $key = $view + 'Microsoft\Windows\CurrentVersion\Uninstall'
        foreach ($name in [Ntlike.Offline.Registry]::SubKeys($key)) {
            $label = [string][Ntlike.Offline.Registry]::Read($key + '\' + $name, 'DisplayName')
            if ($label) { $label }
        }
    }
}

function Compare-NtlSoftware {
    if ($NtlSoftware.Count -eq 0) { return }
    if (-not $NtlHost.Online) { Add-NtlNote 'Logiciels : seulement sur un Windows démarré.'; return }
    $names = $null
    foreach ($item in $NtlSoftware) {
        if ($item.Conditions -and ($null -ne (Get-NtlikeUnmetCondition -Conditions $item.Conditions))) { continue }
        if ($item.Detection) {
            try { if (-not (Test-NtlikeDetection -Detection $item.Detection)) { Add-NtlDifference -Section 'software' -Kind 'missing' -Name $item.Name } }
            catch { Add-NtlNote ('Détection impossible : ' + $item.Name + ' (' + (Get-NtlMessage $_) + ')') }
            continue
        }
        if ($item.Chocolatey) {
            if (-not (Test-Path -LiteralPath (Join-Path $env:ProgramData ('chocolatey\lib\' + $item.Chocolatey)))) { Add-NtlDifference -Section 'software' -Kind 'missing' -Name $item.Name }
            continue
        }
        if ($null -eq $names) { $names = @(Get-NtlInstalledNames) }
        $like = '*' + (ConvertTo-NtlLikePattern -Pattern $item.Name) + '*'
        # Le nom affiché par Windows peut différer de celui du preset : sans détection, une absence n'est pas une certitude.
        if (@($names | Where-Object { $_ -like $like }).Count -eq 0) { Add-NtlNote ('Présence non vérifiable sans détection : ' + $item.Name) }
    }
}

function Get-NtlInstalledUpdates {
    foreach ($item in @(Get-CimInstance -ClassName 'Win32_QuickFixEngineering' -ErrorAction SilentlyContinue)) {
        if ([string]$item.HotFixID -match '(\d{6,8})') { [int]$Matches[1] }
    }
}

function Compare-NtlUpdates {
    $updates = @($NtlReference.updates | Where-Object { $_ })
    if ($NtlReference.catalogUpdates) { Add-NtlNote 'Mises à jour du catalogue non vérifiées.' }
    if ($updates.Count -eq 0) { return }
    if (-not $NtlHost.Online) { Add-NtlNote 'Mises à jour : voir la page « Mises à jour ».'; return }
    $installed = @(Get-NtlInstalledUpdates)
    $computer = Get-NtlComputer
    $revision = [int](([string]$computer.version) -split '\.')[1]
    $packages = $null
    foreach ($update in $updates) {
        $editions = @($update.editions | Where-Object { $_ })
        if ($editions.Count -gt 0 -and @($editions | Where-Object { $computer.edition -like $_ }).Count -eq 0) {
            # Un index désigne une image, pas un Windows installé.
            if (@($editions | Where-Object { $_ -match '^\d+$' }).Count -gt 0) { Add-NtlNote ('Mise à jour non vérifiable : ' + $update.name) }
            continue
        }
        if (-not $update.kb) { Add-NtlNote ('Mise à jour non vérifiable : ' + $update.name); continue }
        if ($installed -contains [int]$update.kb) { continue }
        if ($null -eq $packages) { $packages = @(Get-NtlHostCbsPackages) }
        if (@($packages | Where-Object { $_ -like ('*KB' + $update.kb + '*') }).Count -gt 0) { continue }
        if ($update.cumulative) {
            # Une cumulative plus récente remplace les précédentes, qui disparaissent de la liste ; une autre mise à jour a aussi un numéro plus grand.
            if ($update.revision) { if ($revision -ge [int]$update.revision) { continue } }
            elseif (@($installed | Where-Object { $_ -gt [int]$update.kb }).Count -gt 0) { Add-NtlNote ('Mise à jour non vérifiable : ' + $update.name); continue }
        }
        Add-NtlDifference -Section 'updates' -Kind 'missing' -Name $update.name
    }
}

# Ce que le preset demande et que ce script seul n'installe pas : noms de ce qui manque à cet ordinateur.
function Get-NtlLeft {
    $script:NtlApply = $false
    foreach ($check in @({ Compare-NtlAddedApps }, { Compare-NtlSoftware }, { Compare-NtlUpdates })) {
        try { & $check } catch { Add-NtlUnread -Area 'left' -Name 'éléments ajoutés' -ErrorRecord $_ }
    }
    foreach ($item in @($script:NtlLeft) + @($script:NtlDifferences | ForEach-Object { $_.name })) { if ($item) { $item } }
}

# ----- Enchaînement ----------------------------------------------------------

$NtlSections = [ordered]@{
    apps = { Sync-NtlApps }
    capabilities = { Sync-NtlCapabilities }
    features = { Sync-NtlFeatures }
    languages = { Sync-NtlLanguages }
    packages = { Sync-NtlPackages }
    paths = { Sync-NtlPaths }
    tasks = { Sync-NtlTasks }
    services = { Sync-NtlServices }
    drivers = { Sync-NtlDrivers }
    registry = { Sync-NtlRegistry }
    software = { if (-not $script:NtlApply) { Compare-NtlSoftware } }
    updates = { if (-not $script:NtlApply) { Compare-NtlUpdates } }
    edition = { Sync-NtlEdition }
}

# Une section illisible n'empêche pas les autres. Sans les ruches d'un Windows éteint, aucune ne répond juste : tout paraîtrait absent.
function Invoke-NtlSections {
    param([string[]]$Names, [bool]$Apply)
    $script:NtlApply = $Apply
    foreach ($name in $Names) {
        try { Open-NtlHives } catch { Add-NtlUnread -Area $name -Name 'Registre' -ErrorRecord $_; return }
        try { & $NtlSections[$name] } catch { Add-NtlUnread -Area $name -ErrorRecord $_ }
    }
}

function Get-NtlComputer {
    $version = $NtlHost.Software + '\Microsoft\Windows NT\CurrentVersion'
    $read = { param($name) [Ntlike.Offline.Registry]::Read($version, $name) }
    $control = Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Control'
    return [ordered]@{
        name = [string][Ntlike.Offline.Registry]::Read($control + '\ComputerName\ComputerName', 'ComputerName')
        edition = [string](& $read 'EditionID')
        release = [string](& $read 'DisplayVersion')
        version = ([string](& $read 'CurrentBuildNumber') + '.' + [string](& $read 'UBR'))
    }
}

function Get-NtlComparison {
    $computer = Get-NtlComputer
    Invoke-NtlSections -Names @($NtlSections.Keys) -Apply $false
    return [ordered]@{
        format = 1
        kind = 'ntlike-installed'
        written = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
        preset = [string]$NtlReference.preset
        computer = $computer
        differences = @($script:NtlDifferences)
        notes = @($script:NtlNotes)
        incomplete = [bool]$script:NtlErrors
    }
}
