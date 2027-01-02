# ----- Langues ---------------------------------------------------------------

# $NtlReference.languages : add (tag, name, interface, packageFrom), features (identity, name), remove, keep, names (noms des langues
# retirées), default, fallback, sources, limited (sources seulement).

# Langue du système que le preset demande, quand « default » n'est plus dans la référence (« Again »).
$script:NtlAwaitedLanguage = ''

# Module d'une langue. D'autres paquets s'appellent « LanguagePack » : masqués, ou d'un autre produit, ils ne décident de rien.
$script:NtlMainPack = '^Microsoft-Windows-((Client|Server|Lip)-Language-?Pack|LanguagePack).*-Package$'

function Test-NtlServer { return ([string][Ntlike.Offline.Registry]::Read($NtlHost.Software + '\Microsoft\Windows NT\CurrentVersion', 'InstallationType') -like 'Server*') }

function Get-NtlLanguageInterfaces {
    # Langues dont l'interface est installée : paquets du magasin de composants, puis applications LanguageExperiencePack.
    $key = $NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($key)) {
        $parts = $name -split '~'
        if ($parts.Count -lt 4 -or -not $parts[3] -or $parts[0] -notmatch $script:NtlMainPack) { continue }
        if (Test-NtlPackageInstalled -Package $name) { @{ Tag = $parts[3]; Package = $name } }
    }
    if (Test-NtlServer) { return }
    foreach ($app in @(Get-NtlHostPackages | Where-Object { $_.Name -like 'Microsoft.LanguageExperiencePack*' })) {
        @{ Tag = $app.Name.Substring('Microsoft.LanguageExperiencePack'.Length); App = $app }
    }
}

function Get-NtlSystemLanguage {
    # Langue du système telle qu'elle est réglée : une nouvelle ne sert qu'après le redémarrage.
    if (-not $NtlHost.Online) {
        # Un « \ » final fermerait mal les guillemets d'un chemin avec espaces.
        $root = $(if ($NtlHost.Mount -match '\s') { $NtlHost.Mount.TrimEnd('\') } else { $NtlHost.Mount })
        $lines = @(Invoke-NtlDism { & (Join-Path $env:SystemRoot 'System32\dism.exe') '/English' ('/Image:' + $root) '/Get-Intl' })
        foreach ($line in $lines) { if ($line -match '^\s*Default system UI language\s*:\s*([A-Za-z0-9-]+)') { return $Matches[1] } }
        # DISM ne lit pas ce Windows : langue réglée, sinon celle de l'installation.
        $set = [string](@([Ntlike.Offline.Registry]::Read((Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Control\MUI\Settings'), 'PreferredUILanguages')) | Select-Object -First 1)
        if ($set) { return $set }
        $code = [string][Ntlike.Offline.Registry]::Read((Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language'), 'InstallLanguage')
        if (-not $code) { throw 'langue du système illisible' }
        return [System.Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32($code, 16)).Name
    }
    if (-not ('Ntlike.Installed.Languages' -as [type])) {
        Add-Type -Namespace 'Ntlike.Installed' -Name 'Languages' -MemberDefinition @'
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
private static extern bool GetSystemPreferredUILanguages(uint flags, out uint count, char[] buffer, ref uint size);

// MUI_LANGUAGE_NAME ; MUI_MACHINE_LANGUAGE_SETTINGS : la liste réglée, puis, si elle est vide, la langue d'installation.
public static string System()
{
    foreach (uint flags in new uint[] { 0x408, 0x8 })
    {
        uint count, size = 0;
        if (!GetSystemPreferredUILanguages(flags, out count, null, ref size)) { throw new global::System.ComponentModel.Win32Exception(); }
        char[] buffer = new char[size];
        if (!GetSystemPreferredUILanguages(flags, out count, buffer, ref size)) { throw new global::System.ComponentModel.Win32Exception(); }
        string first = new string(buffer).Split('\0')[0];
        if (first.Length > 0) { return first; }
    }
    return "";
}
'@
    }
    return [Ntlike.Installed.Languages]::System()
}

function Open-NtlLanguageSources {
    # Fichiers de langues et de capacités de chaque source ; une source absente est signalée.
    foreach ($path in @(@($NtlReference.languages.sources) | Where-Object { $_ })) {
        try {
            if (-not (Test-Path -LiteralPath $path)) { throw 'source introuvable' }
            $root = $path
            if ($path -match '\.iso$') { $root = Mount-NtlDisc -Path $path }
            Get-ChildItem -LiteralPath $root -Recurse -File -Force -ErrorAction SilentlyContinue | Where-Object { @('.cab', '.appx', '.msix') -contains $_.Extension }
        }
        catch { Write-NtlWarning ($path + ' : ' + (Get-NtlMessage $_)) }
    }
}

function Test-NtlLanguageUpdate {
    # Windows Update peut donner ce que les sources n'ont pas. Une source introuvable ne l'y autorise pas.
    return ($NtlHost.Online -and -not $NtlReference.languages.limited)
}

function Add-NtlLanguage {
    param($Language, [object[]]$Files, [bool]$Server, [int]$Build)
    $image = Get-NtlImage
    $quiet = @{}
    if ($NtlHost.Online) { $quiet['NoRestart'] = $true }
    if ($Language.interface -and -not $Server -and -not ($Language.packageFrom -and $Build -ge [int]$Language.packageFrom)) {
        $file = @($Files | Where-Object { $_.Name -like ('LanguageExperiencePack.' + $Language.tag + '.Neutral.*') } | Select-Object -First 1)
        if ($file.Count -eq 0) { throw 'module d''interface absent des sources' }
        $license = Join-Path $file[0].DirectoryName 'License.xml'
        $option = @{ SkipLicense = $true }
        if (Test-Path -LiteralPath $license -PathType Leaf) { $option = @{ LicensePath = $license } }
        $result = Invoke-NtlDism { Add-AppxProvisionedPackage @image -PackagePath $file[0].FullName @option }
        if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
        return
    }
    $architecture = switch ([string][Ntlike.Offline.Registry]::Read((Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment'), 'PROCESSOR_ARCHITECTURE')) { 'x86' { 'x86' } 'ARM64' { 'arm64' } default { 'x64' } }
    foreach ($kind in $(if ($Server) { @('Server') } else { @('Client', 'Lip') })) {
        $file = @($Files | Where-Object { $_.Name -eq ('Microsoft-Windows-{0}-Language-Pack_{1}_{2}.cab' -f $kind, $architecture, $Language.tag) } | Select-Object -First 1)
        if ($file.Count -eq 0) { continue }
        $result = Invoke-NtlDism { Add-WindowsPackage @image -PackagePath $file[0].FullName @quiet }
        $script:NtlFromMedia = $true
        if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
        return
    }
    if ($Server -or -not (Test-NtlLanguageUpdate)) { throw 'module linguistique absent des sources' }
    if (-not (Get-Command -Name 'Install-Language' -ErrorAction SilentlyContinue)) { throw 'cette version de Windows n''a pas Install-Language : ajoutez une source' }
    $null = Install-Language -Language $Language.tag -ExcludeFeatures
    $script:NtlRestart = $true
    if (@(Get-InstalledLanguage -Language $Language.tag | Where-Object { [string]$_.LanguagePacks -ne 'None' }).Count -eq 0) { throw 'toujours absente après Windows Update' }
}

# Langues retirées par le preset, sauf celles qu'il ajoute ou qu'un motif épargne.
function Test-NtlLanguageRemoved {
    param([string]$Tag, [string[]]$Keep)
    foreach ($pattern in $Keep) { if ($Tag -like (ConvertTo-NtlLikePattern -Pattern $pattern)) { return $false } }
    foreach ($pattern in @($NtlReference.languages.remove)) { if ($Tag -like (ConvertTo-NtlLikePattern -Pattern $pattern)) { return $true } }
    return $false
}

function Get-NtlLanguageName {
    param([string]$Tag)
    $known = $NtlReference.languages.names.PSObject.Properties[$Tag]
    if ($known) { return ([string]$known.Value + ' (' + $known.Name + ')') }
    return $Tag
}

function Get-NtlDisplayLanguage {
    # Langue d'interface propre à un compte ; vide s'il suit le système. « Pending » : choisie, en usage à la prochaine session.
    param([string]$Root)
    foreach ($name in @('PreferredUILanguagesPending', 'PreferredUILanguages')) {
        $tag = [string](@([Ntlike.Offline.Registry]::Read($Root + '\Control Panel\Desktop', $name)) | Select-Object -First 1)
        if ($tag) { return $tag }
    }
    return ''
}

function Get-NtlAccountDisplays {
    # Comptes existants qui ont leur propre langue d'interface.
    foreach ($account in @(Get-NtlAccounts)) {
        $mounted = $false
        try {
            if ($account.File) { Mount-NtlUserHive -Name $account.Root -File $account.File; $mounted = $true }
            $tag = Get-NtlDisplayLanguage -Root $account.Root
            if ($tag) { @{ Name = $account.Name; Tag = $tag } }
        }
        catch { Add-NtlNote ('Langue d''affichage de ' + $account.Name + ' non lue : ' + (Get-NtlMessage $_)) }
        finally { if ($mounted) { Dismount-NtlUserHive -Name $account.Root } }
    }
}

function Get-NtlLanguageCapabilities {
    # Composants de langue installés, avec leur genre et leur langue.
    param([object[]]$Capabilities)
    foreach ($item in $Capabilities) {
        $parts = $item.Name -split '~'
        if ($item.State -in @('Installed', 'InstallPending') -and $parts[0] -match '^Language\.(Speech|TextToSpeech|Handwriting|OCR|Basic)$' -and $parts.Count -ge 4) {
            @{ Name = $item.Name; Kind = $Matches[1]; Tag = $parts[3] }
        }
    }
}

function Get-NtlLanguageTexts {
    # Paquets installés dont le champ de langue est rempli, hors modules : les textes des fonctionnalités. Un paquet masqué part avec le sien.
    $key = $NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'
    foreach ($name in [Ntlike.Offline.Registry]::SubKeys($key)) {
        $parts = $name -split '~'
        if ($parts.Count -lt 4 -or -not $parts[3] -or $parts[0] -match $script:NtlMainPack) { continue }
        if ([Ntlike.Offline.Registry]::Read($key + '\' + $name, 'Visibility') -ne 1) { continue }
        if (Test-NtlPackageInstalled -Package $name) { @{ Tag = $parts[3]; Package = $name } }
    }
}

function Test-NtlPackageInstalled {
    # 112 : installé ; 96 : installation à finir au démarrage ; 128 : permanent.
    param([string]$Package)
    return ([Ntlike.Offline.Registry]::Read($NtlHost.Software + '\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages\' + $Package, 'CurrentState') -in @(112, 96, 128))
}

function Remove-NtlLanguagePackage {
    param([string]$Package)
    $image = Get-NtlImage
    $quiet = @{}
    if ($NtlHost.Online) { $quiet['NoRestart'] = $true }
    $result = Invoke-NtlDism { Remove-WindowsPackage @image -PackageName $Package @quiet }
    if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
}

function Sync-NtlRemovedLanguages {
    param([object[]]$Capabilities)
    $patterns = @($NtlReference.languages.remove | Where-Object { $_ })
    if ($patterns.Count -eq 0) { return }
    $keep = [string[]]@($NtlReference.languages.keep | Where-Object { $_ })
    $interfaces = @(Get-NtlLanguageInterfaces | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    $features = @(Get-NtlLanguageCapabilities -Capabilities $Capabilities | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    $texts = @(Get-NtlLanguageTexts | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    $tags = @(@($interfaces) + @($features) + @($texts) | ForEach-Object { $_.Tag })
    if ($tags.Count -eq 0) { return }
    # Un motif ne retire jamais la langue du système ; ni une langue nommée, tant que celle qui la remplace n'est pas réglée.
    $wild = @($patterns | Where-Object { $_ -match '[*?]' }).Count -gt 0
    $awaited = $(if ($NtlReference.languages.default) { [string]$NtlReference.languages.default.interface } else { $script:NtlAwaitedLanguage })
    if ($wild -or $awaited) {
        $system = [string](Get-NtlSystemLanguage)
        $waits = $awaited -and $system -ne $awaited
        # En comparaison, une correction la remplacera : elle reste une différence, sauf si Windows n'a pas de commande pour la régler.
        if ($waits -and -not $script:NtlApply) { $waits = $NtlHost.Online -and -not (Get-Command -Name 'Set-SystemPreferredUILanguage' -ErrorAction SilentlyContinue) }
        if ($waits -and $tags -contains $system) { Add-NtlNote ((Get-NtlLanguageName -Tag $system) + ' reste : c''est encore la langue du système.') }
        if ($wild -or $waits) { $keep += $system }
    }
    # Un motif ne retire pas non plus celle qu'un compte affiche ; nommée, elle part, et son compte est nommé.
    foreach ($account in @(Get-NtlAccountDisplays | Where-Object { $tags -contains $_.Tag -and $keep -notcontains $_.Tag })) {
        if ($patterns -contains $account.Tag) { Add-NtlNote ((Get-NtlLanguageName -Tag $account.Tag) + ' est la langue d''affichage de ' + $account.Name + ', qui prendra celle du système.') }
        else { $keep += $account.Tag }
    }
    $interfaces = @($interfaces | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    $features = @($features | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    $texts = @($texts | Where-Object { Test-NtlLanguageRemoved -Tag $_.Tag -Keep $keep })
    if (-not $script:NtlApply) {
        foreach ($tag in @($interfaces | ForEach-Object { $_.Tag } | Select-Object -Unique)) { Add-NtlDifference -Section 'features' -Kind 'present' -Name (Get-NtlLanguageName -Tag $tag) }
        foreach ($tag in @(@($features) + @($texts) | ForEach-Object { $_.Tag } | Where-Object { @($interfaces | ForEach-Object { $_.Tag }) -notcontains $_ } | Select-Object -Unique)) {
            Add-NtlDifference -Section 'features' -Kind 'present' -Name ((Get-NtlLanguageName -Tag $tag) + ' : composants de langue')
        }
        return
    }
    # Windows peut garder une langue : son interface passe la première, et si elle reste, rien d'autre ne part. C'est son module ou, sans
    # module, son application.
    $image = Get-NtlImage
    $packs = @($interfaces | Where-Object { $_.Package } | ForEach-Object { $_.Tag })
    $gone = @()
    foreach ($item in $interfaces) {
        if ($keep -contains $item.Tag) { continue }
        $removal = @{ Done = $false }
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'removed' -NtlName (Get-NtlLanguageName -Tag $item.Tag) -NtlDetail $(if ($item.Package) { $item.Package } else { $item.App.Package }) -NtlChange {
            try {
                if ($item.Package) { Remove-NtlLanguagePackage -Package $item.Package }
                elseif ($item.App.Provisioned) { $null = Invoke-NtlDism { Remove-AppxProvisionedPackage @image -PackageName $item.App.Package } }
                else { Remove-AppxPackage -Package $item.App.Package -AllUsers }
            }
            catch {
                if ($gone -contains $item.Tag) { throw }
                throw ('rien n''a été retiré : ' + (Get-NtlMessage $_))
            }
            $removal.Done = $true
        }
        if ($removal.Done) { $gone += $item.Tag }
        elseif ($item.Package -or $packs -notcontains $item.Tag) { $keep += $item.Tag }
    }
    # Ordre inverse de l'ajout : la reconnaissance vocale demande la synthèse, qui demande les composants de base.
    foreach ($kind in @('Speech', 'TextToSpeech', 'Handwriting', 'OCR', 'Basic')) {
        foreach ($item in @($features | Where-Object { $_.Kind -eq $kind -and $keep -notcontains $_.Tag })) {
            Invoke-NtlChange -NtlArea 'features' -NtlStatus 'removed' -NtlName $item.Name -NtlChange {
                try {
                    $result = Invoke-NtlDism { Remove-WindowsCapability @image -Name $item.Name }
                    if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
                }
                catch {
                    # Un composant part quelquefois avec le module.
                    if (@(Get-NtlHostCapabilities | Where-Object { $_.Name -eq $item.Name -and $_.State -in @('Installed', 'InstallPending') }).Count -gt 0) { throw }
                }
            }
        }
    }
    foreach ($item in @($texts | Where-Object { $keep -notcontains $_.Tag })) {
        # Un texte part quelquefois avec un autre paquet.
        if (-not (Test-NtlPackageInstalled -Package $item.Package)) { continue }
        Invoke-NtlChange -NtlArea 'features' -NtlStatus 'removed' -NtlName $item.Package -NtlChange { Remove-NtlLanguagePackage -Package $item.Package }
    }
}

function Sync-NtlLanguages {
    $wanted = $NtlReference.languages
    if (-not $wanted) { return }
    $features = @($wanted.features | Where-Object { $_ })
    $capabilities = @()
    if ($features.Count -gt 0 -or @($wanted.remove | Where-Object { $_ }).Count -gt 0) { $capabilities = @(Get-NtlHostCapabilities | Where-Object { $_.Name -like 'Language.*' }) }
    $installed = @(Get-NtlLanguageInterfaces | ForEach-Object { $_.Tag })
    $missing = @($wanted.add | Where-Object { $_ -and $installed -notcontains $_.tag })
    # Un composant que cette version de Windows ne connaît pas n'est pas une différence : il est nommé.
    $unknown = @($features | Where-Object { $capabilities.Count -gt 0 -and @($capabilities | ForEach-Object { $_.Name }) -notcontains $_.identity } | ForEach-Object { $_.name })
    if ($unknown.Count -gt 0) { Add-NtlNote ('Inconnu de cette version de Windows : ' + ($unknown -join ', ') + '.') }
    $waiting = @($features | Where-Object { $identity = $_.identity; @($capabilities | Where-Object { $_.Name -eq $identity -and $_.State -notin @('Installed', 'InstallPending') }).Count -gt 0 })
    if (-not $script:NtlApply) {
        foreach ($item in $missing) { Add-NtlDifference -Section 'features' -Kind 'missing' -Name $item.name }
        foreach ($item in $waiting) { Add-NtlDifference -Section 'features' -Kind 'missing' -Name $item.name }
    }
    elseif ($missing.Count + $waiting.Count -gt 0) {
        try {
            $files = @(Open-NtlLanguageSources)
            $server = Test-NtlServer
            $build = [int](([string](Get-NtlComputer).version) -split '\.')[0]
            foreach ($item in $missing) {
                Invoke-NtlChange -NtlArea 'features' -NtlStatus 'added' -NtlName $item.name -NtlChange { Add-NtlLanguage -Language $item -Files $files -Server $server -Build $build }
            }
            $image = Get-NtlImage
            $source = @{}
            $folders = [string[]]@($files | Where-Object { $_.Name -like '*~31bf3856ad364e35~*' } | ForEach-Object { $_.DirectoryName } | Select-Object -Unique)
            if ($folders.Count -gt 0) { $source['Source'] = $folders }
            if (-not (Test-NtlLanguageUpdate)) { $source['LimitAccess'] = $true }
            foreach ($item in $waiting) {
                Invoke-NtlChange -NtlArea 'features' -NtlStatus 'added' -NtlName $item.name -NtlChange {
                    $result = Invoke-NtlDism { Add-WindowsCapability @image -Name $item.identity @source }
                    if ($folders.Count -gt 0) { $script:NtlFromMedia = $true }
                    if ($result -and $result.RestartNeeded) { $script:NtlRestart = $true }
                }
            }
        }
        finally { Dismount-NtlDiscs }
    }
    if ($wanted.default) { Sync-NtlDefaultLanguage }
    Sync-NtlRemovedLanguages -Capabilities $capabilities
}

# ----- Langue par défaut -----------------------------------------------------

function Get-NtlAccountLanguage {
    # Langue d'un compte d'après sa ruche ; $null si elle est celle voulue.
    param([string]$Root)
    $wanted = $NtlReference.languages.default
    $locale = [string][Ntlike.Offline.Registry]::Read($Root + '\Control Panel\International', 'LocaleName')
    $interface = Get-NtlDisplayLanguage -Root $Root
    if ($wanted.interface -and $interface -and $interface -ne $wanted.interface) { return $interface }
    if ($locale -ne $wanted.locale) { if ($locale) { return $locale } else { return 'inconnue' } }
    return $null
}

function Sync-NtlDefaultLanguage {
    $wanted = $NtlReference.languages.default
    if ($script:NtlApply -and -not $NtlHost.Online) { [void]$script:NtlLeft.Add('Langue par défaut'); return }
    $system = Get-NtlSystemLanguage
    $command = $NtlHost.Online -and (Get-Command -Name 'Set-SystemPreferredUILanguage' -ErrorAction SilentlyContinue)
    # Une région (fr-BE) n'a pas d'interface : la langue du système reste, le reste est réglé.
    if ($wanted.interface -and $system -ne $wanted.interface) {
        if ($NtlHost.Online -and -not $command) { Add-NtlNote ('Langue du système : ' + $system + ', cette version de Windows n''a pas de commande pour elle.') }
        elseif (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Langue du système' -Expected $wanted.interface -Actual $system }
    }
    if (-not $NtlHost.Online) { return }
    if ($script:NtlApply -and $wanted.interface -and @(Get-NtlLanguageInterfaces | ForEach-Object { $_.Tag }) -notcontains $wanted.interface) {
        Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Langue par défaut' -NtlChange { throw ($wanted.interface + ' n''est pas installée') }
        return
    }
    if ($script:NtlApply -and $command -and $wanted.interface -and $system -ne $wanted.interface) {
        Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Langue du système' -NtlDetail $wanted.interface -NtlChange {
            Set-SystemPreferredUILanguage -Language $wanted.interface
            if ((Get-NtlSystemLanguage) -ne $wanted.interface) { throw 'refusé par Windows' }
            $script:NtlRestart = $true
        }
    }
    if ($wanted.systemLocale) {
        $expected = [System.Globalization.CultureInfo]::GetCultureInfo([string]$wanted.systemLocale).LCID
        $current = [string][Ntlike.Offline.Registry]::Read((Get-NtlKey 'HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language'), 'Default')
        if ($current -and [Convert]::ToInt32($current, 16) -ne $expected) {
            $actual = $(try { [System.Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32($current, 16)).Name } catch { $current })
            if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Programmes non Unicode' -Expected $wanted.systemLocale -Actual $actual }
            else {
                Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Programmes non Unicode' -NtlDetail $wanted.systemLocale -NtlChange {
                    Set-WinSystemLocale -SystemLocale $wanted.systemLocale
                    $script:NtlRestart = $true
                }
            }
        }
    }
    Sync-NtlAccountLanguages
}

function Sync-NtlAccountLanguages {
    $wanted = $NtlReference.languages.default
    # L'écran d'accueil et les prochains comptes changent ensemble : Windows copie l'un dans l'autre.
    $welcome = Get-NtlAccountLanguage -Root 'HKU\.DEFAULT'
    $accounts = @()
    $opened = Open-NtlDefaultUser -Write:$false
    try {
        if ($NtlHost.User) { $new = Get-NtlAccountLanguage -Root $NtlHost.User } else { $new = $null }
        $accounts = @(Get-NtlUsers | Where-Object { $_.Root -ne $NtlHost.User })
    }
    finally { Close-NtlDefaultUser $opened }
    if (-not $script:NtlApply) {
        if ($welcome) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Langue de l''écran d''accueil' -Expected $wanted.locale -Actual $welcome }
        if ($new) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name 'Langue des nouveaux comptes' -Expected $wanted.locale -Actual $new }
    }
    elseif ($welcome -or $new) {
        Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName 'Langue de l''écran d''accueil et des nouveaux comptes' -NtlDetail $wanted.locale -NtlChange {
            $null = Invoke-NtlAsSystem -Work 'languages'
            $script:NtlRestart = $true
        }
    }
    if ($NtlReference.languages.fallback -and (Get-Command -Name 'Copy-UserInternationalSettingsToSystem' -ErrorAction SilentlyContinue)) {
        Add-NtlNote ('Langue de secours ' + $NtlReference.languages.fallback + ' : Windows 11 démarré n''a pas de commande pour elle.')
    }
    foreach ($account in $accounts) {
        $mounted = $false
        try {
            if ($account.File) { Mount-NtlUserHive -Name $account.Root -File $account.File; $mounted = $true }
            Sync-NtlAccountLanguage -Account $account
        }
        catch { Add-NtlUnread -Area 'languages' -Name ('Compte ' + $account.Name) -ErrorRecord $_ }
        finally { if ($mounted) { Dismount-NtlUserHive -Name $account.Root } }
    }
}

# Un compte existant change lui-même sa langue, à sa prochaine session : Windows n'a de commandes que pour le compte qui les lance.
function Sync-NtlAccountLanguage {
    param($Account)
    $wanted = $NtlReference.languages.default
    $actual = Get-NtlAccountLanguage -Root $Account.Root
    $key = $Account.Root + '\Software\Microsoft\Windows\CurrentVersion\RunOnce'
    $command = '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "%SystemRoot%\Setup\NTLike\Language.ps1"'
    $file = Join-Path $NtlHost.Mount 'Windows\Setup\NTLike\Language.ps1'
    $ready = (Test-Path -LiteralPath $file -PathType Leaf) -and [System.IO.File]::ReadAllText($file) -ceq [string]$wanted.accountScript
    $waiting = [string][Ntlike.Offline.Registry]::Read($key, 'NTLikeLanguage') -ceq $command
    $name = 'Langue de ' + $Account.Name
    if (-not $actual) {
        # Le changement qu'un preset précédent a demandé attend encore : il ferait quitter à ce compte la langue voulue.
        if (-not $waiting -or $ready) { return }
        if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name $name -Expected $wanted.locale -Actual 'autre langue à sa prochaine session'; return }
        Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName $name -NtlDetail ($wanted.locale + ', déjà en place') -NtlChange { [void][Ntlike.Offline.Registry]::DeleteValue($key, 'NTLikeLanguage') }
        return
    }
    if ($ready -and $waiting) { Add-NtlNote ('Langue de ' + $Account.Name + ' : à sa prochaine session.'); return }
    if (-not $script:NtlApply) { Add-NtlDifference -Section 'settings' -Kind 'different' -Name $name -Expected $wanted.locale -Actual $actual; return }
    Invoke-NtlChange -NtlArea 'settings' -NtlStatus 'changed' -NtlName $name -NtlDetail ($wanted.locale + ', à sa prochaine session') -NtlChange {
        if (-not $ready) {
            $null = New-Item -ItemType Directory -Path (Split-Path -Path $file -Parent) -Force
            [System.IO.File]::WriteAllText($file, [string]$wanted.accountScript, (New-Object System.Text.UTF8Encoding($true)))
        }
        [Ntlike.Offline.Registry]::WriteBytes($key, 'NTLikeLanguage', 2, [System.Text.Encoding]::Unicode.GetBytes($command + "`0"))
    }
}

function Set-NtlSystemAccountLanguage {
    # Compte SYSTEM : ses réglages sont ceux de l'écran d'accueil, puis Windows les copie dans le profil des nouveaux comptes.
    $wanted = $NtlReference.languages.default
    if (Get-Command -Name 'Copy-UserInternationalSettingsToSystem' -ErrorAction SilentlyContinue) {
        $place = Get-WinHomeLocation
        & ([scriptblock]::Create([string]$wanted.accountScript))
        # Le pays n'est pas une langue : il reste celui d'avant.
        if ($place) { Set-WinHomeLocation -GeoId $place.GeoId }
        Copy-UserInternationalSettingsToSystem -WelcomeScreen $true -NewUser $true
    }
    else {
        $file = Join-Path (Split-Path -Path $NtlScript -Parent) ('langue-' + [Guid]::NewGuid().ToString('N') + '.xml')
        [System.IO.File]::WriteAllText($file, [string]$wanted.accountXml, (New-Object System.Text.UTF8Encoding($false)))
        try {
            # Une seule chaîne : Windows PowerShell mettrait des guillemets autour d'un chemin qui a des espaces.
            Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\control.exe') -ArgumentList ('intl.cpl,,/f:"' + $file + '"') -Wait
            # Le panneau de configuration rend la main avant d'avoir fini.
            for ($try = 0; $try -lt 60 -and [string][Ntlike.Offline.Registry]::Read('HKU\.DEFAULT\Control Panel\International', 'LocaleName') -ne $wanted.locale; $try++) { Start-Sleep -Seconds 1 }
        }
        finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
    }
    if ([string][Ntlike.Offline.Registry]::Read('HKU\.DEFAULT\Control Panel\International', 'LocaleName') -ne $wanted.locale) { throw 'Windows n''a rien écrit' }
    return @{ done = $true }
}
