<#
.SYNOPSIS
  Télécharge une image de Windows avec NTLike, la modifie, la contrôle avec DISM, puis l'essaie dans une machine virtuelle.
.DESCRIPTION
  Une image par lancement. Les commandes sont celles de la « Première image » du README, lues dans ce fichier : telles quelles pour
  windows11 ; pour les autres, avec leur identifiant, leur édition et un preset fait de ce que l'image contient vraiment.
  1. Téléchargement et préparation par NTLike : progression, empreinte, durée.
  2. « info » et « image inventory » comparés à ce que DISM et le registre disent de l'image montée ; Server Core aussi, quand il y est.
  3. Plan sans erreur, construction, puis ISO montée en lecture seule : ce qui est demandé est absent ou ajouté, le reste n'a pas bougé, et
     le rapport de construction dit la même chose.
  4. « trial run » sur cette ISO, puis lecture de la machine sans NTLike. Hyper-V n'ouvre pas de session dans Windows Server 2012 R2 : sa
     machine est lue éteinte, sur son disque, et ce qui ne s'y lit pas est marqué « ignoré ».
  À lancer en administrateur sur une machine jetable, avec Hyper-V. 80 Go libres pour windows11 et windows10, 60 pour les autres.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER System
  Image à essayer.
.PARAMETER Image
  ISO ou dossier de support déjà présent : rien n'est téléchargé.
.PARAMETER Core
  Windows Server : construit et installe Server Core au lieu de l'édition avec bureau.
.PARAMETER NoInstall
  S'arrête après le contrôle de l'ISO.
.PARAMETER TimeLimit
  Minutes. Au-delà, rien de long ne commence, et l'essai en cours est arrêté : ce sont des échecs.
.EXAMPLE
  .\Test-OtherImages.ps1 -Program D:\NTLike\ntlike.exe -System server-2025 -WorkDirectory D:\images
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [ValidateSet('windows11', 'windows10', 'server-2025', 'server-2022', 'server-2019', 'server-2016', 'server-2012r2')] [string] $System,
    [string] $Image = '',
    [string] $WorkDirectory = 'D:\images',
    [string] $ReportDirectory = (Join-Path $WorkDirectory 'rapport'),
    [int] $MemoryMegabytes = 4096,
    [int] $TimeLimit = 130,
    [switch] $Core,
    [switch] $NoInstall
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$WorkDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDirectory)
$ReportDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
$library = Join-Path $WorkDirectory 'telechargements'
$space = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$builtDisc = Join-Path $space 'Output\Win11-perso.iso'
$presetFile = Join-Path $WorkDirectory 'poste.ntlike.json'
$isServer = $System -like 'server-*'
# Avant Windows 10 et Server 2016 : ni session par Hyper-V, ni capacités, ni contrôle de la puce TPM.
$isOld = $System -eq 'server-2012r2'
$isReadme = $System -eq 'windows11'
$machineName = 'ESSAI-VM'
$marker = 'NTLikeEssai'
$keyboards = @{ 'fr-FR' = '040c:0000040c'; 'en-US' = '0409:00000409' }

# Ce qu'une partie laisse aux suivantes.
$script:lines = @()
$script:lastAnswer = @()
$script:lastSaid = @()
$script:lastCode = 0
$script:hostReady = $false
$script:hasTpm = $false
$script:memory = $MemoryMegabytes
$script:sourcePath = ''
$script:editionIndex = 0
$script:chosenEdition = $null
$script:installedBuild = ''
$script:language = 'fr-FR'
$script:installFile = ''
$script:sourceDisc = ''
$script:before = $null
$script:asked = $null
$script:isPlanned = $false
$script:journal = $null
$script:isBuilt = $false
$script:trial = $null

New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $library | Out-Null
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
# En clair, et tel qu'un fichier de réponses le porte.
$secrets = @($env:NTLIKE_ESSAI_MOTDEPASSE) + @('Password', 'AdministratorPassword' | ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($env:NTLIKE_ESSAI_MOTDEPASSE + $_)) })
if ($env:GITHUB_ACTIONS) { foreach ($secret in $secrets) { Write-Host "::add-mask::$secret" } }

# --- Commandes du README ---

# Bloc PowerShell de la « Première image », ligne par ligne.
function Read-Readme {
    $text = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\..\README.md'.Replace('\', [IO.Path]::DirectorySeparatorChar)), $script:Utf8) -replace "`r", ''
    if ($text -notmatch '(?ms)^## Première image\n.*?^```powershell\n(.*?)^```') { throw 'Le README n''a plus de commandes sous « Première image ».' }
    $found = @($Matches[1] -split "`n" | Where-Object { $_.Trim() })
    $awaited = 'ntlike download get', 'ntlike info', 'ntlike preset new', 'ntlike plan', 'ntlike build'
    if ($found.Count -ne $awaited.Count) { throw "Le README a $($found.Count) commandes au lieu de $($awaited.Count) : $($found -join ' | ')" }
    foreach ($i in 0..4) { if (-not $found[$i].Contains($awaited[$i])) { throw "Ligne $($i + 1) du README : « $($awaited[$i]) » attendu, lu « $($found[$i]) »" } }
    $found
}

# « ntlike », tel que la documentation l'écrit. Un ordinateur d'essai n'a ni place sur C: ni personne devant l'écran : C:\NTLike y devient le
# dossier de travail, et la confirmation est donnée d'avance. Ce qui est ajouté est affiché avec la commande.
function ntlike {
    $ErrorActionPreference = 'Continue'
    $words = @(foreach ($word in $args) { if ("$word".StartsWith('C:\NTLike\', [StringComparison]::OrdinalIgnoreCase)) { Join-Path $space "$word".Substring(10) } else { "$word" } })
    $added = @(switch ("$($words | Select-Object -First 1)") { 'download' { '--output', $library } 'plan' { '--workspace', $space } 'build' { '--workspace', $space, '--yes' } })
    Write-Host ('> ntlike {0}{1}' -f ($words -join ' '), $(if ($added) { "   [ajouté : $($added -join ' ')]" }))
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $out = New-Object 'System.Collections.Generic.List[string]'
    $err = New-Object 'System.Collections.Generic.List[string]'
    & $Program @words @added 2>&1 | ForEach-Object {
        if ($_ -is [Management.Automation.ErrorRecord]) { $err.Add("$_"); Write-Host "$_" } else { $out.Add("$_"); $_ }
    }
    $script:lastCode = $LASTEXITCODE
    $script:lastAnswer = $out.ToArray()
    $script:lastSaid = $err.ToArray()
    Write-Host ('code {0}, {1:N1} min' -f $script:lastCode, $watch.Elapsed.TotalMinutes)
}

# Valeur qu'une ligne « $nom = … » donne ; ce qu'une autre écrit est affiché.
function Invoke-Line([string] $Line, [string] $Variable) {
    Write-Host "PS> $Line"
    # Comme dans la console de qui suit le README : une commande sans réponse laisse la variable vide.
    Set-StrictMode -Off
    Push-Location -LiteralPath $WorkDirectory
    try {
        if (-not $Variable) { Invoke-Expression $Line | ForEach-Object { Write-Host "$_" }; return }
        Set-Variable -Name $Variable -Value $null
        Invoke-Expression $Line
        Get-Variable -Name $Variable -ValueOnly
    }
    finally { Pop-Location }
}

# Une partie que la limite empêche de commencer est un échec : sans elle, l'essai ne prouve pas ce qu'il annonce.
function Test-Time([string] $Title, [double] $Needed) {
    $passed = $script:Clock.Elapsed.TotalMinutes
    if ($passed + $Needed -le $TimeLimit) { return $true }
    Add-Check $Title 'ECHEC' ('{0:N0} min passées, {1:N0} nécessaires, {2} au plus' -f $passed, $Needed, $TimeLimit)
    $false
}

# --- Contenu de l'image ---

# Windows sans toutes les listes de DISM : Server Core pour les applications, Windows 8.1 et Server 2012 R2 pour les capacités.
function Test-MayRefuse([string] $List, $Edition) {
    ($List -eq 'Apps' -and "$($Edition.InstallationType)" -eq 'Server Core') -or ($List -eq 'Capabilities' -and $Edition.Build -lt 10240)
}

# Tâches inscrites dans le registre, que leur fichier existe ou non.
function Get-TaskEntry($Key, [string] $Parent) {
    foreach ($name in $Key.GetSubKeyNames()) {
        $child = $Key.OpenSubKey($name)
        if ($child.GetValue('Id')) { "$Parent\$name" }
        Get-TaskEntry $child "$Parent\$name"
        $child.Close()
    }
}

function Get-TaskList([string] $Path) {
    $folder = Join-Path $Path 'Windows\System32\Tasks'
    $found = @(if (Test-Path -LiteralPath $folder) { Get-ChildItem -LiteralPath $folder -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($folder.Length).Replace('/', '\') } })
    $found += @(Use-Hive $Path 'SOFTWARE' {
            param($Root)
            $tree = $Root.OpenSubKey('Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree')
            if ($tree) { Get-TaskEntry $tree ''; $tree.Close() }
        })
    $found | Sort-Object -Unique
}

# Contenu d'une image montée : les listes de Read-ImageContent, plus tâches, applications système et pilotes ajoutés.
function Read-Content([string] $Path, $Edition) {
    $refused = @{}
    $content = Read-ImageContent $Path -Refused $refused
    foreach ($name in $refused.Keys) {
        if (Test-MayRefuse $name $Edition) { Add-Check "Lecture de l'image : $name" 'IGNORE' "refusée par DISM : $($refused[$name])" }
        else { Add-Check "Lecture de l'image : $name" 'ECHEC' $refused[$name] }
    }
    $apps = Join-Path $Path 'Windows\SystemApps'
    $tasks = @(try { Get-TaskList $Path } catch { Add-Check "Lecture de l'image : tâches" 'ECHEC' $_.Exception.Message })
    $drivers = @(try { Get-WindowsDriver -Path $Path | ForEach-Object { "$(Split-Path -Leaf $_.OriginalFileName)" } } catch { Add-Check "Lecture de l'image : pilotes ajoutés" 'ECHEC' $_.Exception.Message })
    $content | Add-Member -PassThru -NotePropertyMembers @{
        Refused = $refused
        Tasks = $tasks
        SystemApps = @(if (Test-Path -LiteralPath $apps) { Get-ChildItem -LiteralPath $apps -Directory -Force | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'AppxManifest.xml') } | ForEach-Object Name })
        Drivers = $drivers
    }
}

# Ce que dit « image inventory » de la même image : mêmes noms, mêmes nombres, mêmes états que DISM et le registre.
function Confirm-Inventory([string] $Title, $Content, [string] $Path) {
    $answer = Invoke-Program @('image', 'inventory', $Path, '--json')
    Confirm-Equal "ntlike image inventory, $Title" 0 $answer.Code
    if ($answer.Code -ne 0) { return }
    $items = @{}
    foreach ($item in ($answer.Text | ConvertFrom-Json)) { if (-not $items.ContainsKey($item.kind)) { $items[$item.kind] = New-Object 'System.Collections.Generic.List[object]' }; $items[$item.kind].Add($item) }
    $starts = @{ 0 = 'boot'; 1 = 'system'; 2 = 'automatic'; 3 = 'manual'; 4 = 'disabled' }
    $kinds = @(
        @('applications', 'app', 'Apps', { $_.PackageName }, { $_.detail }),
        @('capacités', 'capability', 'Capabilities', { "$($_.Name) $($_.State)" }, { "$($_.name) $($_.state)" }),
        @('fonctionnalités', 'feature', 'Features', { "$($_.FeatureName) $($_.State)" }, { "$($_.name) $($_.state)" }),
        @('services', 'service', 'Services', { "$($_.Name) $(if ($null -ne $_.Start) { $starts[[int] $_.Start] })" }, { "$($_.name) $("$(Get-JsonValue $_ 'state')" -replace '^automaticDelayed$', 'automatic')" }),
        @('tâches', 'task', 'Tasks', { "$_" }, { $_.name }),
        @('applications système', 'systemApp', 'SystemApps', { "$_" }, { $_.name }),
        @('pilotes ajoutés', 'driver', 'Drivers', { "$_" }, { if ($_.state -eq 'added') { $_.title } }),
        @('paquets', 'package', 'Packages', { $_.PackageName }, { $_.name }))
    foreach ($kind in $kinds) {
        $label = "Inventaire, $Title : $($kind[0])"
        $theirs = @(if ($items.ContainsKey($kind[1])) { $items[$kind[1]] | ForEach-Object $kind[4] | Where-Object { $_ } })
        if ($Content.Refused.ContainsKey($kind[2])) {
            Confirm-That "$label, refusées par DISM et dites" { if ($theirs.Count) { "$($theirs.Count) lues par NTLike" } elseif (-not $answer.Errors) { 'aucun avertissement' } else { $true } } $Content.Refused[$kind[2]]
            continue
        }
        $ours = @($Content.($kind[2]) | ForEach-Object $kind[3] | Where-Object { $_ })
        $wrong = @(Compare-Name $ours $theirs)
        # NTLike lit aussi les paquets que DISM cache, et les applications système que seul le registre nomme.
        if ($kind[1] -in 'package', 'systemApp') { $wrong = @($wrong | Where-Object { $_ -like '- *' }) }
        Confirm-None $label $wrong $ours.Count "comme DISM et le registre" -Optional
    }
}

# Différences entre deux listes de noms, sans tenir compte de la casse : « - » pour ce qui n'est que dans la première.
function Compare-Name([string[]] $First, [string[]] $Second) {
    $a = New-Object 'System.Collections.Generic.HashSet[string]' ([string[]] @($First), [StringComparer]::OrdinalIgnoreCase)
    $b = New-Object 'System.Collections.Generic.HashSet[string]' ([string[]] @($Second), [StringComparer]::OrdinalIgnoreCase)
    foreach ($name in $a) { if (-not $b.Contains($name)) { "- $name" } }
    foreach ($name in $b) { if (-not $a.Contains($name)) { "+ $name" } }
}

# Nom et état de chaque élément d'une liste, à comparer d'une image à l'autre.
function Get-State($Content, [string] $List) {
    $states = @{}
    foreach ($item in @($Content.$List | Where-Object { $_ })) {
        switch ($List) {
            'Apps' { $states["$($item.DisplayName)"] = "$($item.PackageName)" }
            'Capabilities' { if ("$($item.State)" -match '^Install') { $states["$($item.Name)"] = 'Installed' } }
            'Features' { $states["$($item.FeatureName)"] = "$($item.State)" -replace 'Pending$', 'd' }
            'Packages' { $states["$($item.PackageName)"] = "$($item.PackageState)" }
            'Services' { $states["$($item.Name)"] = "$($item.Start)" }
            default { $states["$item"] = '' }
        }
    }
    $states
}

# Éléments d'une liste que l'un des motifs d'un preset désigne.
function Select-Matching([string[]] $Names, [string[]] $Patterns) { foreach ($name in $Names) { if (@($Patterns | Where-Object { $_ -and $name -like $_ }).Count) { $name } } }

# Premiers éléments présents d'une liste de souhaits.
function Select-Wish([string[]] $Names, [string[]] $Wishes, [int] $Count = 1) { @(foreach ($wish in $Wishes) { Select-Matching $Names $wish | Select-Object -First 1 }) | Select-Object -Unique -First $Count }

# Pilote de cet ordinateur que ce Windows peut recevoir, exporté ; rien s'il n'y en a pas. Le plus petit suffit.
function Export-Driver([int] $Build, [string] $Folder) {
    $found = foreach ($driver in Get-WindowsDriver -Online) {
        if (-not (Test-Path -LiteralPath $driver.OriginalFileName)) { continue }
        # Sections de modèles « NTamd64.10.0...17763 » : sans numéro de build, elles valent dès Windows 10 ; sans rien, pour tout Windows.
        $text = Get-Content -LiteralPath $driver.OriginalFileName -Raw
        $builds = @([regex]::Matches($text, '(?i)NTamd64(?:\.(\d*)\.?(\d*)\.?(\d*)\.?(\d*)\.?(\d*))?') | ForEach-Object { if ($_.Groups[5].Value) { [int] $_.Groups[5].Value } elseif ($_.Groups[1].Value -eq '10') { 10240 } else { 0 } })
        if (-not $builds.Count -or ($builds | Measure-Object -Minimum).Minimum -gt $Build) { continue }
        [pscustomobject]@{ Published = $driver.Driver; File = $driver.OriginalFileName; Size = (Get-ChildItem -LiteralPath (Split-Path -Parent $driver.OriginalFileName) -Recurse -File | Measure-Object Length -Sum).Sum
            Services = @([regex]::Matches($text, '(?im)^\s*AddService\s*=\s*"?([^,"\s]+)') | ForEach-Object { $_.Groups[1].Value }) }
    }
    $chosen = $found | Sort-Object Size | Select-Object -First 1
    if (-not $chosen) { return }
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $code = Invoke-Logged (Join-Path $env:SystemRoot 'System32\pnputil.exe') @('/export-driver', $chosen.Published, $Folder)
    if ($code -ne 0) { throw "Export du pilote $($chosen.Published) : code $code" }
    [pscustomobject]@{ Inf = Split-Path -Leaf $chosen.File; Services = $chosen.Services }
}

# --- Preset ---

function Get-TrialPart {
    # Les logiciels du README se téléchargent ; les autres images n'ont besoin de rien.
    $part = [ordered]@{ memoryMb = $script:memory; tpm = $script:hasTpm; timeoutMinutes = $(if ($isReadme) { 60 } else { 45 }) }
    if ($isReadme) { $part.switch = $script:NetworkName }
    $part
}

# Le preset du README laisse trois réponses à la personne qui installe : le disque, le nom et le mot de passe. L'essai les donne.
function Complete-Readme([string] $Path) {
    $preset = [IO.File]::ReadAllText($Path, $script:Utf8) | ConvertFrom-Json
    $bypass = -not ($script:hasTpm -and $script:memory -ge 4096)
    $given = [ordered]@{ computerNameMode = 'fixed'; computerName = $machineName; diskLayout = 'uefiGptWithRecovery'; wipeDisk = $true; bypassHardwareRequirements = $bypass }
    foreach ($name in $given.Keys) { $preset.unattend | Add-Member -NotePropertyName $name -NotePropertyValue $given[$name] -Force }
    $account = @($preset.unattend.localAccounts)[0]
    $account | Add-Member -NotePropertyName 'password' -NotePropertyValue ([pscustomobject]@{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }) -Force
    $preset | Add-Member -NotePropertyName 'trial' -NotePropertyValue (Get-TrialPart) -Force
    # Recompresser au maximum prendrait bien plus de temps, sans rien prouver de plus.
    $preset.output | Add-Member -NotePropertyName 'compression' -NotePropertyValue 'fast' -Force
    [IO.File]::WriteAllText($Path, ($preset | ConvertTo-Json -Depth 20), $script:Utf8)
    Write-Host "Réponses ajoutées au preset : $(ConvertTo-Json -InputObject $given -Compress), mot de passe de $($account.name)"
}

# Petit preset fait de ce que l'image contient : quelques retraits de chaque sorte, un ajout de chaque sorte.
function New-SmallPreset([string] $Path) {
    $content = $script:before
    $capabilities = @((Get-State $content 'Capabilities').Keys)
    $features = Get-State $content 'Features'
    $services = Get-State $content 'Services'
    $removed = [ordered]@{
        removeAppx = @(Select-Wish @((Get-State $content 'Apps').Keys) 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.BingWeather', 'Microsoft.XboxGamingOverlay', 'Microsoft.WindowsFeedbackHub', 'Microsoft.GetHelp', 'Microsoft.WindowsMaps', 'Microsoft.WindowsTerminal' 2)
        removeCapabilities = @(Select-Wish $capabilities 'App.StepsRecorder*', 'MathRecognizer*', 'Print.Fax.Scan*', 'XPS.Viewer*', 'Media.WindowsMediaPlayer*', 'Browser.InternetExplorer*', 'App.Support.QuickAssist*', 'OpenSSH.Client*' 2)
        removeSystemApps = @(Select-Wish $content.SystemApps 'ParentalControls_*', 'Microsoft.XboxGameCallableUI_*', 'Microsoft.Windows.PeopleExperienceHost_*')
        removeTasks = @(Select-Wish $content.Tasks '\Microsoft\Windows\Maps\MapsUpdateTask', '\Microsoft\Windows\Feedback\Siuf\DmClient', '\Microsoft\Windows\Customer Experience Improvement Program\Consolidator')
        disableFeatures = @(Select-Wish @($features.Keys | Where-Object { $features[$_] -eq 'Enabled' }) 'SMB1Protocol', 'Printing-XPSServices-Features', 'WorkFolders-Client', 'WindowsMediaPlayer', 'Internet-Explorer-Optional-amd64', 'MicrosoftWindowsPowerShellV2')
    }
    $enabled = @(Select-Wish @($features.Keys | Where-Object { $features[$_] -eq 'Disabled' }) 'TelnetClient', 'TFTP', 'SimpleTCP')
    $removedService = @(Select-Wish @($services.Keys) 'RetailDemo', 'WalletService', 'XblGameSave')
    $disabled = @(Select-Wish @($services.Keys | Where-Object { $services[$_] -in '2', '3' }) 'MapsBroker', 'SysMain', 'DiagTrack', 'Spooler')
    $driver = $null
    try {
        $driver = Export-Driver $script:chosenEdition.Build (Join-Path $WorkDirectory 'Pilotes')
        if (-not $driver) { Add-Check 'Pilote à ajouter' 'IGNORE' "aucun pilote de cet ordinateur ne va à la build $($script:chosenEdition.Build)" }
    }
    catch { Add-Check 'Pilote à ajouter' 'ECHEC' $_.Exception.Message }
    $password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }
    $unattend = [ordered]@{
        enabled = $true; writeToMedia = $true; diskLayout = 'uefiGptWithRecovery'; wipeDisk = $true
        uiLanguage = $script:language; inputLocale = $(if ($keyboards[$script:language]) { $keyboards[$script:language] } else { '0409:00000409' })
        systemLocale = $script:language; userLocale = $script:language; timeZone = 'Romance Standard Time'
        computerNameMode = 'fixed'; computerName = $machineName
        localAccounts = @(@{ name = 'Testeur'; password = $password; isAdministrator = $true })
    }
    # L'installation de Windows Server demande le mot de passe de son administrateur si le fichier de réponses ne le donne pas.
    if ($isServer) { $unattend.administratorPassword = $password }
    $preset = [ordered]@{
        schemaVersion = 1; name = "Essai $System"
        components = $removed
        features = @{ enableFeatures = $enabled }
        services = @{ changes = @($disabled | ForEach-Object { @{ name = $_; startMode = 'disabled' } }); remove = $removedService }
        registry = @{ tweaks = @(if ($isServer) { 'server.disable-server-manager' } else { 'privacy.disable-telemetry' }); operations = @(@{ kind = 'setValue'; key = "HKLM\SOFTWARE\$marker"; name = 'Image'; type = 'string'; data = $System }) }
        unattend = $unattend
        postSetup = @{ software = @(@{ name = 'Commande'; kind = 'command'; arguments = 'echo fait> C:\fait.txt'; phase = 'setupComplete' }) }
        output = @{ rebuildImage = $false }
        trial = Get-TrialPart
    }
    if ($driver) { $preset.drivers = @{ sources = @(@{ path = (Join-Path $WorkDirectory 'Pilotes'); targets = 'install' }) } }
    foreach ($kind in $removed.Keys) { if (-not $removed[$kind].Count) { Add-Check "Preset : $kind" 'IGNORE' "rien de la liste de l'essai dans cette image" } }
    [IO.File]::WriteAllText($Path, ($preset | ConvertTo-Json -Depth 10), $script:Utf8)
    Write-Host "Preset : $($preset | ConvertTo-Json -Depth 10 -Compress)"
    $driver
}

# Ce que le preset demande à cette image, lu dans son fichier : les éléments que ses motifs désignent.
function Get-Asked([string] $Path, $Driver) {
    $preset = [IO.File]::ReadAllText($Path, $script:Utf8) | ConvertFrom-Json
    $features = Get-State $script:before 'Features'
    $services = Get-State $script:before 'Services'
    $changes = @(Get-JsonValue $preset 'services.changes' | Where-Object { $_ })
    [pscustomobject]@{
        Apps = @(Select-Matching @((Get-State $script:before 'Apps').Keys) @(Get-JsonValue $preset 'components.removeAppx'))
        Capabilities = @(Select-Matching @((Get-State $script:before 'Capabilities').Keys) @(Get-JsonValue $preset 'components.removeCapabilities'))
        SystemApps = @(Select-Matching $script:before.SystemApps @(Get-JsonValue $preset 'components.removeSystemApps'))
        Tasks = @(Select-Matching $script:before.Tasks @(Get-JsonValue $preset 'components.removeTasks'))
        FeaturesOff = @(Select-Matching @($features.Keys | Where-Object { $features[$_] -eq 'Enabled' }) @(Get-JsonValue $preset 'components.disableFeatures'))
        FeaturesOn = @(Get-JsonValue $preset 'features.enableFeatures' | Where-Object { $_ })
        ServicesOff = @(Select-Matching @($services.Keys) @($changes | ForEach-Object name))
        ServicesGone = @(Select-Matching @($services.Keys) @(Get-JsonValue $preset 'services.remove'))
        Accounts = @(Get-JsonValue $preset 'unattend.localAccounts' | ForEach-Object name)
        # Personne n'ouvre de session pendant l'essai : les logiciels de la première ouverture l'attendent.
        Software = @(Get-JsonValue $preset 'postSetup.software' | Where-Object { $_ -and (Get-JsonValue $_ 'phase') -ne 'firstLogon' } | ForEach-Object name)
        Tweaks = @(Get-JsonValue $preset 'registry.tweaks' | Where-Object { $_ })
        Driver = $Driver
    }
}

# Valeurs que les réglages demandés écrivent, recopiées de la documentation de Microsoft et non du catalogue de NTLike.
$tweakValues = @{
    'server.disable-server-manager' = @('SOFTWARE\Policies\Microsoft\Windows\Server\ServerManager', 'DoNotOpenAtLogon', 1)
    'shell.disable-widgets' = @('SOFTWARE\Policies\Microsoft\Dsh', 'AllowNewsAndInterests', 0)
    'privacy.disable-telemetry' = @('SOFTWARE\Policies\Microsoft\Windows\DataCollection', 'AllowTelemetry', 1)
    'edge.disable-first-run' = @('SOFTWARE\Policies\Microsoft\Edge', 'HideFirstRunExperience', 1)
}

function Get-ExpectedValue {
    foreach ($tweak in $script:asked.Tweaks | Where-Object { $tweakValues.ContainsKey($_) }) { , $tweakValues[$tweak] }
    if (-not $isReadme) { , @("SOFTWARE\$marker", 'Image', $System) }
}

# Fonctionnalités qu'une capacité retirée emporte.
$carried = @{ 'Media.WindowsMediaPlayer*' = 'WindowsMediaPlayer'; 'Browser.InternetExplorer*' = 'Internet-Explorer-Optional'; 'Print.Fax.Scan*' = 'FaxServicesClientPackage'; 'XPS.Viewer*' = 'Xps-Foundation-Xps-Viewer' }

# --- ISO construite ---

# Une liste avant et après : ce qui est demandé y est, le reste n'a pas bougé. Rend les différences, pour les comparer au rapport.
function Confirm-Change([string] $Label, [string] $List, $After, [string[]] $Gone = @(), [hashtable] $States = @{}, [string] $Consequence = '^$') {
    if ($script:before.Refused.ContainsKey($List) -or $After.Refused.ContainsKey($List)) { Add-Check "$Label" 'IGNORE' 'liste refusée par DISM'; return }
    $old = Get-State $script:before $List
    $new = Get-State $After $List
    $lost = @($old.Keys | Where-Object { -not $new.ContainsKey($_) })
    $won = @($new.Keys | Where-Object { -not $old.ContainsKey($_) })
    $moved = @($new.Keys | Where-Object { $old.ContainsKey($_) -and $old[$_] -ne $new[$_] })
    if ($List -notin 'Packages', 'Features') { Confirm-None "$Label : ce qui est à retirer n'y est plus" @($Gone | Where-Object { $new.ContainsKey($_) }) $Gone.Count 'demandés' -Optional }
    foreach ($name in $States.Keys) { Confirm-Equal "$Label : $name" $States[$name] $new[$name] }
    $others = @($lost | Where-Object { $Gone -notcontains $_ } | ForEach-Object { "- $_" }) + @($won | ForEach-Object { "+ $_" }) + @($moved | Where-Object { -not $States.ContainsKey($_) } | ForEach-Object { "$_ : $($old[$_]) → $($new[$_])" })
    $expected = @($others | Where-Object { $_ -match $Consequence })
    if ($expected.Count) { Write-Host "$Label, suites des demandes : $($expected -join ' ; ')" }
    Confirm-None "$Label : rien d'autre n'a changé" @($others | Where-Object { $_ -notmatch $Consequence }) ([Math]::Max($old.Count, 1)) 'comparés'
    [pscustomobject]@{ Lost = $lost; Won = $won; Moved = $moved }
}

function Confirm-BuildReport($Changes) {
    $path = Join-Path $space "Constructions\$($script:journal.id)\rapport.json"
    if (-not (Test-Path -LiteralPath $path)) { throw "Rapport absent : $path" }
    $report = [IO.File]::ReadAllText($path, $script:Utf8) | ConvertFrom-Json
    $entries = @(Get-JsonValue $report 'sections' | ForEach-Object { $_.entries } | Where-Object { $_ })
    Confirm-None 'Rapport : rien de refusé ni en échec' @($entries | Where-Object { $_.status -in 'refused', 'failed', 'notRun', 'returned' } | ForEach-Object { "$($_.name) $($_.status) $(Get-JsonValue $_ 'detail')" }) $entries.Count 'lignes'
    $differences = @(Get-JsonValue $report 'images' | ForEach-Object { Get-JsonValue $_ 'differences' } | Where-Object { $_ })
    $titles = [ordered]@{ Apps = 'Applications'; Capabilities = 'Capacités'; Features = 'Fonctionnalités'; Services = 'Services'; SystemApps = 'Applications système'; Tasks = 'Tâches planifiées' }
    foreach ($list in $titles.Keys) {
        if (-not $Changes[$list]) { continue }
        $told = @($differences | Where-Object kind -eq $titles[$list] | ForEach-Object name)
        $seen = @($Changes[$list].Lost) + @($Changes[$list].Won) + @($Changes[$list].Moved)
        Confirm-None "Rapport comparé à DISM : $($titles[$list])" @(Compare-Name $seen $told) ([Math]::Max($seen.Count, $told.Count)) 'différences' -Optional
    }
}

function Confirm-Answer([string] $Path) {
    if (-not (Test-Path -LiteralPath $Path)) { Add-Check 'Fichier de réponses sur l''ISO' 'ECHEC' 'absent'; return }
    $text = [IO.File]::ReadAllText($Path)
    $answers = [xml] $text
    $read = { param([string] $Name) @($answers.SelectNodes("//*[local-name()='$Name']") | ForEach-Object InnerText | Select-Object -Unique) -join ', ' }
    Confirm-Equal 'Fichier de réponses : nom' $machineName (& $read 'ComputerName')
    $names = @($answers.SelectNodes("//*[local-name()='LocalAccount']/*[local-name()='Name']") | ForEach-Object InnerText)
    Confirm-Equal 'Fichier de réponses : comptes' ($script:asked.Accounts -join ', ') ($names -join ', ')
    Confirm-Equal 'Fichier de réponses : édition' $script:editionIndex $answers.SelectSingleNode("//*[local-name()='MetaData']/*[local-name()='Value']").InnerText
    Confirm-That 'Fichier de réponses : mot de passe masqué' { -not $text.Contains($env:NTLIKE_ESSAI_MOTDEPASSE) }
}

# --- Machine virtuelle ---

# Hyper-V refuse parfois une demande pendant qu'une machine change d'état : elle est refaite.
function Read-HyperV([scriptblock] $Reading) {
    foreach ($attempt in 1..5) {
        try { return & $Reading }
        catch { if ($attempt -eq 5) { throw }; Write-Host "Hyper-V : $($_.Exception.Message)"; Start-Sleep -Seconds 3 }
    }
}

# Machines que NTLike a créées pour cet espace de travail.
function Get-TrialMachine {
    foreach ($machine in @(Read-HyperV { Get-VM -ErrorAction Stop })) {
        if ("$($machine.Notes)" -match '(?m)^##ntlike-trial (\{.*\})' -and "$(($Matches[1] | ConvertFrom-Json).folder)".Replace('/', '\').StartsWith($space.Replace('/', '\') + '\', [StringComparison]::OrdinalIgnoreCase)) { $machine }
    }
}

# Une machine peut-elle démarrer avec une puce TPM ? Sans elle, Windows 11 refuse de s'installer, et cela se saurait une heure plus tard.
function Test-VirtualTpm {
    $name = 'ntlike-essai-tpm'
    try {
        New-VM -Name $name -Generation 2 -MemoryStartupBytes 512MB -NoVHD -Path $WorkDirectory -ErrorAction Stop | Out-Null
        Set-VMKeyProtector -VMName $name -NewLocalKeyProtector -ErrorAction Stop
        Enable-VMTPM -VMName $name -ErrorAction Stop
        Start-VM -Name $name -ErrorAction Stop
        $true
    }
    catch { Write-Host "Puce TPM virtuelle : $($_.Exception.Message)"; $false }
    finally {
        try { Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue; Remove-VM -Name $name -Force -ErrorAction SilentlyContinue } catch { Write-Host "$name reste : $($_.Exception.Message)" }
    }
}

# Ouvre le disque d'une machine éteinte et rend ce que le bloc lit dans chacune de ses grandes partitions, dont il reçoit la racine.
function Read-MachineDisk([string] $Machine, [scriptblock] $Reading) {
    $disk = "$(@(Read-HyperV { Get-VMHardDiskDrive -VMName $Machine -ErrorAction Stop })[0].Path)"
    try {
        Mount-DiskImage -ImagePath $disk | Out-Null
        Start-Sleep -Seconds 5
        $number = (Get-DiskImage -ImagePath $disk).Number
        foreach ($partition in @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Where-Object Size -gt 10GB)) {
            $letter = "$($partition.DriveLetter)".Trim([char[]] @(0, 32))
            if ($letter) { & $Reading "${letter}:\" } else { Write-Host "Partition $($partition.PartitionNumber) sans lettre." }
        }
    }
    finally { Dismount-DiskImage -ImagePath $disk -ErrorAction SilentlyContinue | Out-Null }
}

function Get-Account([string] $Name) { New-Object Management.Automation.PSCredential ".\$Name", ([Net.NetworkCredential]::new('', $env:NTLIKE_ESSAI_MOTDEPASSE).SecurePassword) }

function Show-Picture([string] $Label, [string] $Path) {
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

# Derniers écrans vus par NTLike, puis journaux de l'installation : par une session, sinon sur le disque de la machine éteinte.
function Show-Installation {
    $trials = Join-Path $space 'Essais'
    foreach ($file in @(Get-ChildItem -LiteralPath $trials -Recurse -File -ErrorAction SilentlyContinue | Where-Object Extension -in '.png', '.jpg' | Sort-Object LastWriteTime | Select-Object -Last 3)) { Show-Picture $file.Name $file.FullName }
    $reading = {
        param([string] $Root)
        foreach ($log in '$WINDOWS.~BT\Sources\Panther\setuperr.log', '$WINDOWS.~BT\Sources\Panther\setupact.log', 'Windows\Panther\setuperr.log', 'Windows\Panther\setupact.log', 'Windows\Panther\UnattendGC\setuperr.log', 'Windows\Panther\UnattendGC\setupact.log', 'Windows\Logs\NTLike\*.log') {
            foreach ($file in @(Get-ChildItem -Path (Join-Path $Root $log) -File -Force -ErrorAction SilentlyContinue)) {
                "--- $($file.FullName) ($($file.LastWriteTime.ToString('HH:mm:ss')))"
                Get-Content -LiteralPath $file.FullName -Tail 60 -Encoding UTF8 -ErrorAction SilentlyContinue
            }
        }
    }
    foreach ($machine in @(Get-TrialMachine)) {
        $name = $machine.Name
        Write-Host "Machine $name : $($machine.State)"
        try {
            Invoke-Command -VMName $name -Credential (Get-Account $script:asked.Accounts[0]) -ScriptBlock $reading -ArgumentList 'C:\' -ErrorAction Stop | ForEach-Object { Write-Host "$_" }
            continue
        }
        catch { Write-Host "Session dans $name : $($_.Exception.Message)" }
        try {
            Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
            Read-MachineDisk $name $reading | ForEach-Object { Write-Host "$_" }
        }
        catch { Write-Host "Disque de $name : $($_.Exception.Message)" }
    }
}

# Lance « trial run », dont la sortie va droit dans le journal, et l'arrête à la limite du script. Rend son code, ou la raison de l'arrêt.
function Invoke-Trial([string] $Report) {
    $words = 'trial', 'run', $presetFile, $builtDisc, '--workspace', $space, '--keep', '--output', $Report
    Write-Host "> ntlike $($words -join ' ')"
    $process = Start-Process -FilePath $Program -ArgumentList @($words | ForEach-Object { '"' + $_ + '"' }) -NoNewWindow -PassThru
    # Sans cette lecture, le code de sortie d'un programme lancé ainsi se perd.
    $null = $process.Handle
    while (-not $process.WaitForExit(5000)) {
        if ($script:Clock.Elapsed.TotalMinutes -le $TimeLimit) { continue }
        try { $process.Kill() } catch { Write-Host "Arrêt de l'essai : $($_.Exception.Message)" }
        $null = $process.WaitForExit(30000)
        return "arrêté : limite du script passée ($TimeLimit min)"
    }
    "$($process.ExitCode)"
}

function Confirm-Trial($Result) {
    $list = @{}
    foreach ($state in 'right', 'failed', 'review', 'skipped') {
        $list[$state] = @(Get-JsonValue $Result 'checks' | Where-Object { $_ -and $_.state -eq $state })
        if ($state -eq 'right') { continue }
        foreach ($check in $list[$state]) { Write-Host ('  {0} | {1} / {2} : « {3} » {4}' -f $state, $check.section, $check.name, (Get-JsonValue $check 'actual'), (Get-JsonValue $check 'expected')) }
    }
    Confirm-None 'Essai : aucun contrôle en échec' @($list.failed | ForEach-Object { "$($_.section) / $($_.name) : $(Get-JsonValue $_ 'actual')" }) @(Get-JsonValue $Result 'checks').Count 'contrôles'
    $awaited = if ($isOld) { 'Installation / Installation finie', 'Image / Image de cette construction', 'Services / Conforme au preset' } else { @('Installation / Windows installé', 'Installation / Post-installation', 'Nom et domaine / Nom', 'Région / Langue de Windows', 'Secrets / Secrets du preset', 'Image / Image de cette construction') +
        # Sans la liste des applications, que Server Core n'a pas, la comparaison est dite incomplète.
        @(if ($script:chosenEdition.InstallationType -ne 'Server Core') { 'Services / Conforme au preset' }) +
        @($script:asked.Accounts | ForEach-Object { "Comptes / $_" }) + @($script:asked.Software | ForEach-Object { "Logiciels / $_" })
    }
    if ($isOld) { Confirm-Equal 'Essai : machine lue sur son disque' 'sur le disque, machine éteinte' (Get-JsonValue $Result 'reading') }
    $right = @($list.right | ForEach-Object { "$($_.section) / $($_.name)" })
    Confirm-None 'Essai : contrôles conformes attendus' @($awaited | Where-Object { $right -notcontains $_ }) $awaited.Count 'contrôles'
}

# Lecture faite dans la machine, par Windows PowerShell. Une valeur illisible n'empêche pas de lire les autres.
$guestReading = {
    param([string[]] $Services, [string[]] $Values)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $current = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $readings = [ordered]@{
        Nom = { $env:COMPUTERNAME }
        Edition = { "$($current.EditionID) $($current.InstallationType) $($current.CurrentBuild)" }
        Langue = { (Get-CimInstance -ClassName Win32_OperatingSystem).MUILanguages -join ', ' }
        Compte = { '{0} {1}' -f $env:USERNAME, (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
        Construction = { (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\NTLike\Build').Id }
        Commande = { [IO.File]::ReadAllText('C:\fait.txt').Trim() }
        Applications = { @(Get-AppxPackage -AllUsers | ForEach-Object { $_.Name }) }
        Provisionnees = { @(Get-AppxProvisionedPackage -Online | ForEach-Object { $_.DisplayName }) }
        Capacites = { @(Get-WindowsCapability -Online -LimitAccess | Where-Object { "$($_.State)" -eq 'Installed' } | ForEach-Object { $_.Name }) }
        Fonctionnalites = { @(Get-WindowsOptionalFeature -Online | Where-Object { "$($_.State)" -eq 'Enabled' } | ForEach-Object { $_.FeatureName }) }
        Taches = { @(Get-ScheduledTask | ForEach-Object { $_.TaskPath + $_.TaskName }) }
        Pilotes = { @(Get-WindowsDriver -Online | ForEach-Object { Split-Path -Leaf $_.OriginalFileName }) }
        Demarrages = { @(foreach ($name in $Services) { $key = "HKLM:\SYSTEM\CurrentControlSet\Services\$name"; if (Test-Path -LiteralPath $key) { "$name $((Get-ItemProperty -LiteralPath $key).Start)" } else { "$name absent" } }) }
        Valeurs = { @(foreach ($value in $Values) { $part = $value.Split('|'); "$value|$((Get-ItemProperty -LiteralPath ('HKLM:\' + $part[0])).($part[1]))" }) }
    }
    $facts = [ordered]@{}
    foreach ($name in $readings.Keys) { $facts[$name] = try { & $readings[$name] } catch { "illisible : $($_.Exception.Message)" } }
    [pscustomobject] $facts
}

# Les mêmes valeurs, lues sur le disque de la machine éteinte. Ce que seul un Windows en marche dit commence par « non lu ».
function Read-GuestDisk([string] $Machine, [string[]] $Services, [string[]] $Values) {
    if ("$(Read-HyperV { Get-VM -Name $Machine -ErrorAction Stop } | ForEach-Object State)" -ne 'Off') { Stop-VM -Name $Machine -Force }
    $found = Read-MachineDisk $Machine {
        param([string] $Root)
        if (-not (Test-Path -LiteralPath (Join-Path $Root 'Windows\System32\config\SYSTEM'))) { return }
        $select = [int] (Use-Hive $Root 'SYSTEM' { param($Hive) Get-RegistryValue $Hive 'Select' 'Current' })
        $control = 'ControlSet{0:000}\Control' -f $select
        $readings = [ordered]@{
            Nom = { Use-Hive $Root 'SYSTEM' { param($Hive) Get-RegistryValue $Hive "$control\ComputerName\ComputerName" 'ComputerName' } }
            Edition = { (Use-Hive $Root 'SOFTWARE' { param($Hive) foreach ($value in 'EditionID', 'InstallationType', 'CurrentBuild') { Get-RegistryValue $Hive 'Microsoft\Windows NT\CurrentVersion' $value } }) -join ' ' }
            Langue = { (Use-Hive $Root 'SYSTEM' { param($Hive) $key = $Hive.OpenSubKey("$control\MUI\UILanguages"); try { $key.GetSubKeyNames() } finally { $key.Close() } }) -join ', ' }
            Compte = { 'non lu : machine éteinte' }
            Construction = { Get-BuildIdentity $Root }
            Commande = { [IO.File]::ReadAllText((Join-Path $Root 'fait.txt')).Trim() }
            Applications = { 'non lu : machine éteinte' }
            Provisionnees = { @(Get-AppxProvisionedPackage -Path $Root | ForEach-Object { $_.DisplayName }) }
            Capacites = { 'non lu : ce Windows n''a pas de capacités' }
            Fonctionnalites = { @(Get-WindowsOptionalFeature -Path $Root | Where-Object { "$($_.State)" -eq 'Enabled' } | ForEach-Object { $_.FeatureName }) }
            Taches = { @(Get-TaskList $Root) }
            Pilotes = { @(Get-WindowsDriver -Path $Root | ForEach-Object { Split-Path -Leaf $_.OriginalFileName }) }
            Demarrages = { $list = @(Get-ServiceList $Root); @(foreach ($wanted in $Services) { $service = $list | Where-Object Name -eq $wanted; if ($service) { "$wanted $($service.Start)" } else { "$wanted absent" } }) }
            Valeurs = { @(foreach ($wanted in $Values) { $part = $wanted.Split('|'); "$wanted|$(Use-Hive $Root 'SOFTWARE' { param($Hive) Get-RegistryValue $Hive ($part[0] -replace '^SOFTWARE\\', '') $part[1] })" }) }
        }
        $facts = [ordered]@{}
        foreach ($fact in $readings.Keys) { $facts[$fact] = try { & $readings[$fact] } catch { "illisible : $($_.Exception.Message)" } }
        [pscustomobject] $facts
    }
    if (-not $found) { throw "Aucun Windows sur le disque de $Machine." }
    @($found)[0]
}

# Éléments retirés de l'image et toujours là une fois Windows installé. Une liste que ce Windows n'a pas est ignorée.
function Confirm-Absent([string] $Label, [string[]] $Gone, $Found) {
    $text = "$(@($Found) | Select-Object -First 1)"
    if ($text -like 'non lu*') { Add-Check "Dans la machine : $Label" 'IGNORE' $text; return }
    if ($text -like 'illisible*') { Add-Check "Dans la machine : $Label" $(if ($Gone.Count) { 'ECHEC' } else { 'IGNORE' }) $text; return }
    Confirm-None "Dans la machine : $Label" @($Gone | Where-Object { @($Found) -contains $_ }) $Gone.Count 'absents' -Optional
}

function Confirm-Guest([string] $Name) {
    $values = @(Get-ExpectedValue)
    $arguments = @(, [string[]] @($script:asked.ServicesOff + $script:asked.ServicesGone)) + @(, [string[]] @($values | ForEach-Object { "$($_[0])|$($_[1])" }))
    $guest = $null
    if ($isOld) { $guest = Read-GuestDisk $Name @arguments }
    elseif ("$(Read-HyperV { Get-VM -Name $Name -ErrorAction Stop } | ForEach-Object State)" -ne 'Running') { Start-VM -Name $Name }
    foreach ($attempt in 1..36) {
        if ($guest) { break }
        try { $guest = Invoke-Command -VMName $Name -Credential (Get-Account $script:asked.Accounts[0]) -ScriptBlock $guestReading -ArgumentList $arguments -ErrorAction Stop; break }
        catch {
            if ($attempt -eq 36) { throw }
            if ($attempt % 6 -eq 1) { Write-Host "Session dans $Name : $($_.Exception.Message)" }
            Start-Sleep -Seconds 10
        }
    }
    Confirm-Equal 'Dans la machine : nom' $machineName $guest.Nom
    Confirm-Equal 'Dans la machine : édition, type, build' "$($script:chosenEdition.EditionId) $($script:chosenEdition.InstallationType) $script:installedBuild" $guest.Edition
    Confirm-Equal 'Dans la machine : langue' $script:language $guest.Langue
    if ($isOld) { Add-Check 'Dans la machine : compte administrateur' 'IGNORE' $guest.Compte }
    else { Confirm-Equal 'Dans la machine : compte administrateur' "$($script:asked.Accounts[0]) True" $guest.Compte }
    Confirm-Equal 'Dans la machine : construction' $script:journal.id $guest.Construction
    if ($script:asked.Software -contains 'Commande') { Confirm-Equal 'Dans la machine : commande de la post-installation' 'fait' $guest.Commande }
    Confirm-Absent 'applications retirées' $script:asked.Apps $guest.Applications
    Confirm-Absent 'applications retirées pour les prochains comptes' $script:asked.Apps $guest.Provisionnees
    Confirm-Absent 'capacités retirées' $script:asked.Capabilities $guest.Capacites
    Confirm-Absent 'fonctionnalités désactivées' $script:asked.FeaturesOff $guest.Fonctionnalites
    Confirm-Absent 'tâches retirées' $script:asked.Tasks $guest.Taches
    Confirm-None 'Dans la machine : fonctionnalités activées' @($script:asked.FeaturesOn | Where-Object { @($guest.Fonctionnalites) -notcontains $_ }) $script:asked.FeaturesOn.Count 'demandées' -Optional
    if ($script:asked.Driver) { Confirm-That 'Dans la machine : pilote ajouté' { @($guest.Pilotes) -contains $script:asked.Driver.Inf } $script:asked.Driver.Inf }
    $starts = @($script:asked.ServicesOff | ForEach-Object { "$_ 4" }) + @($script:asked.ServicesGone | ForEach-Object { "$_ absent" })
    Confirm-Equal 'Dans la machine : services' ($starts -join ', ') (@($guest.Demarrages) -join ', ')
    Confirm-Equal 'Dans la machine : valeurs du registre' (@($values | ForEach-Object { $_ -join '|' }) -join ', ') (@($guest.Valeurs) -join ', ')
}

# --- Essai ---

try {
    Invoke-Part 'Programme, README et Hyper-V' {
        $script:ServicingKeys = @(Get-ServicingKey)
        Assert-Program
        $script:lines = @(Read-Readme)
        if (-not $isReadme) {
            $id = if ($System -eq 'windows10') { 'windows10-consumer' } else { $System }
            $script:lines[0] = $script:lines[0].Replace('windows11-consumer', $id)
            if ($isServer) { $script:lines[1] = $script:lines[1].Replace("Where-Object editionId -eq 'Professional'", "Where-Object { `$_.installationType -eq '$(if ($Core) { 'Server Core' } else { 'Server' })' -and `$_.editionId -like 'ServerStandard*' }") }
        }
        Write-Host ($script:lines -join [Environment]::NewLine)
        $free = Get-FreeSpace $WorkDirectory
        $needed = if ($System -like 'windows*') { 80 } else { 60 }
        if ($free -lt $needed) { throw ('{0:N0} Go libres dans {1}, {2} nécessaires' -f $free, $WorkDirectory, $needed) }
        if (-not $NoInstall) {
            $answer = Invoke-Program @('trial', 'host', '--workspace', $space, '--json')
            Write-Host $answer.Text
            Confirm-Equal 'ntlike trial host' '0 ready' "$($answer.Code) $(Get-JsonValue ($answer.Text | ConvertFrom-Json) 'state')"
            if ($answer.Code -ne 0) { throw "Hyper-V n'est pas prêt." }
            $script:hasTpm = -not $isOld -and (Test-VirtualTpm)
            if ($isOld) { Add-Check 'Puce TPM virtuelle' 'IGNORE' "ce Windows n'en demande pas" }
            elseif (-not $script:hasTpm) { Add-Check 'Puce TPM virtuelle' 'IGNORE' "Hyper-V n'en donne pas ici : la machine s'en passe" }
            $script:memory = Get-VmMemory $MemoryMegabytes -Reserve 1000
            if ($isReadme) { Initialize-TestNetwork }
        }
        $script:hostReady = $true
    }

    Invoke-Part 'Téléchargement' -Possible $script:hostReady {
        if ($Image) { $script:sourcePath = (Convert-Path -LiteralPath $Image); Add-Check 'Téléchargement' 'IGNORE' "image déjà là : $Image"; return }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $path = $null
        foreach ($attempt in 1..3) {
            # Un téléchargement coupé reprend : la même commande est relancée, comme le dit la documentation. Un code 2 ne changerait pas.
            $path = Invoke-Line $script:lines[0] 'source'
            if ($script:lastCode -in 0, 2 -or $script:Clock.Elapsed.TotalMinutes -gt $TimeLimit / 2) { break }
        }
        if ($script:lastCode -eq 2 -and ($script:lastSaid -join ' ') -match 'Langue absente') {
            # Microsoft peut n'avoir gardé l'évaluation d'un ancien Windows qu'en anglais.
            Add-Check 'Image en français' $(if ($isOld) { 'IGNORE' } else { 'ECHEC' }) ($script:lastSaid -join ' ')
            $script:lines[0] = $script:lines[0].Replace('fr-FR', 'en-US')
            $path = Invoke-Line $script:lines[0] 'source'
        }
        Confirm-Equal 'Première commande du README : ntlike download get' 0 $script:lastCode
        if ($script:lastCode -ne 0 -or -not $path) { throw 'Aucune image téléchargée.' }
        $result = $script:lastAnswer -join "`n" | ConvertFrom-Json
        Write-Host ($script:lastAnswer -join "`n")
        Confirm-That 'Image rendue par la commande' { (Test-Path -LiteralPath $path) -and $path.StartsWith($library, [StringComparison]::OrdinalIgnoreCase) } $path
        Confirm-Equal 'État' 'ready' $result.state
        $shares = @($script:lastSaid | ForEach-Object { if ($_ -match '^Téléchargement +(\d+) %') { [int] $Matches[1] } })
        Confirm-That 'Progression : une ligne par tranche, sans retour en arrière' {
            # Un téléchargement repris commence là où il s'était arrêté.
            if (-not $shares.Count -or $shares.Count -lt (100 - $shares[0]) / 10 -or $shares.Count -gt 25) { "$($shares.Count) lignes : $shares" }
            elseif ("$($shares | Sort-Object)" -ne "$shares" -or $shares[-1] -lt 95) { "$shares" }
            else { $true }
        } "$($shares.Count) lignes, de $($shares | Select-Object -First 1) à $($shares | Select-Object -Last 1) %"
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Confirm-Equal 'Taille du fichier' $result.size (Get-Item -LiteralPath $path).Length
            $hash = Get-JsonValue $result 'sha256'
            if ($hash) { Confirm-Equal 'Empreinte, recalculée par Windows' $hash.ToUpperInvariant() (Get-FileHash -LiteralPath $path).Hash }
            if (-not $result.verified) { Write-Host 'Microsoft ne publie pas d''empreinte pour ce fichier.' }
        }
        else { Confirm-Equal 'Empreinte publiée contrôlée' $true $result.verified }
        Write-Host ('Image prête en {0:N1} min, {1:N1} Go' -f $watch.Elapsed.TotalMinutes, ($result.size / 1GB))
        $script:sourcePath = $path
    }

    Invoke-Part 'Éditions, comparées à DISM' -Possible ([bool] $script:sourcePath) {
        $source = $script:sourcePath
        $media = if (Test-Path -LiteralPath $source -PathType Container) { $source } else { $script:sourceDisc = $source; Mount-Iso $source }
        $file = Get-ChildItem -LiteralPath (Join-Path $media 'sources') -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        Confirm-None 'Support complet' @('setup.exe', 'bootmgr', 'efi\boot\bootx64.efi', 'sources\boot.wim' | Where-Object { -not (Test-Path -LiteralPath (Join-Path $media $_)) }) 4 'fichiers'
        if (-not $file) { throw "Pas d'image d'installation dans $source" }
        Write-Host ('{0} : {1:N1} Go' -f $file.FullName, ($file.Length / 1GB))
        $found = Invoke-Line $script:lines[1] 'index'
        Confirm-Equal 'Deuxième commande du README : ntlike info' 0 $script:lastCode
        $told = @(($script:lastAnswer -join "`n" | ConvertFrom-Json).editions)
        $seen = @(foreach ($summary in Get-WindowsImage -ImagePath $file.FullName) { Get-WindowsImage -ImagePath $file.FullName -Index $summary.ImageIndex })
        Confirm-Equal "Nombre d'éditions" $seen.Count $told.Count
        foreach ($one in $seen) {
            $other = $told | Where-Object index -eq $one.ImageIndex
            $tags = @($one.Languages | ForEach-Object { "$_" -replace '\s.*$', '' })
            # La révision est le quatrième nombre de la version, ou à part.
            $version = [version] "$($one.Version)"
            $ours = '{0} | {1} | {2} | {3}.{4} | {5} | {6}' -f $one.ImageName, $one.EditionId, $one.InstallationType, $version.ToString(3), $(if ($version.Revision -ge 0) { $version.Revision } else { $one.SPBuild }), ($tags -join ','), $one.ImageSize
            $theirs = if ($other) { '{0} | {1} | {2} | {3}.{4} | {5} | {6}' -f $other.name, $other.editionId, $other.installationType, $other.version, (Get-JsonValue $other 'revision'), (@(Get-JsonValue $other 'languages') -join ','), (Get-JsonValue $other 'sizeBytes') } else { 'absente' }
            Confirm-Equal "Édition $($one.ImageIndex)" $ours $theirs
        }
        if (@($found).Count -ne 1 -or -not $found) { throw "La commande du README a trouvé « $($found -join ', ') » au lieu d'une édition." }
        $script:editionIndex = [int] $found
        $chosen = $told | Where-Object index -eq $script:editionIndex
        $script:chosenEdition = [pscustomobject]@{ EditionId = $chosen.editionId; InstallationType = $chosen.installationType; Build = [int] $chosen.build; Name = $chosen.name }
        $script:language = "$(@($chosen.languages)[0])"
        $script:installFile = $file.FullName
        $script:editions = $told
        $script:chosenEdition | Format-List | Out-String | Write-Host
    }

    Invoke-Part 'Contenu, comparé à DISM et au registre' -Possible ([bool] $script:installFile) {
        Mount-Install $script:installFile $script:editionIndex $mount -ReadOnly
        try {
            $script:before = Read-Content $mount $script:chosenEdition
            # Un Windows 10 22H2 s'annonce 19041 dans son fichier, et 19045 dans son registre, comme une fois installé.
            $script:installedBuild = "$(Use-Hive $mount 'SOFTWARE' { param($Root) Get-RegistryValue $Root 'Microsoft\Windows NT\CurrentVersion' 'CurrentBuild' })"
            Write-Host "Build dans le registre : $script:installedBuild ; annoncée par le fichier : $($script:chosenEdition.Build)"
            Confirm-Inventory $script:chosenEdition.Name $script:before $mount
        }
        finally { Dismount-Install }
    }

    # Server Core n'a pas toutes les listes de DISM : son inventaire doit rendre les autres.
    $coreEdition = if ($script:installFile -and $isServer -and -not $Core) { $script:editions | Where-Object installationType -eq 'Server Core' | Select-Object -First 1 }
    if ($coreEdition) {
        Invoke-Part 'Contenu de Server Core' {
            Mount-Install $script:installFile $coreEdition.index $mount -ReadOnly
            try { Confirm-Inventory $coreEdition.name (Read-Content $mount ([pscustomobject]@{ InstallationType = 'Server Core'; Build = [int] $coreEdition.build })) $mount }
            finally { Dismount-Install }
        }
    }

    Invoke-Part 'Preset et plan' -Possible ($null -ne $script:before) {
        # NTLike ouvre lui-même le support : celui-ci ne doit plus l'être.
        if ($script:sourceDisc) { Dismount-DiskImage -ImagePath $script:sourceDisc | Out-Null }
        $driver = $null
        if ($isReadme) {
            if (Test-Path -LiteralPath $presetFile) { Remove-Item -LiteralPath $presetFile -Force }
            Invoke-Line $script:lines[2]
            Confirm-Equal 'Troisième commande du README : ntlike preset new' 0 $script:lastCode
            Complete-Readme $presetFile
        }
        else { $driver = New-SmallPreset $presetFile }
        $script:asked = Get-Asked $presetFile $driver
        $script:asked | ConvertTo-Json -Depth 4 | Write-Host
        $source = $script:sourcePath
        $index = $script:editionIndex
        Invoke-Line $script:lines[3]
        Confirm-Equal 'Quatrième commande du README : ntlike plan' 0 $script:lastCode
        if ($script:lastCode -ne 0) { throw 'Le plan a des erreurs.' }
        $answer = Invoke-Program @('plan', $presetFile, '--source', $source, '--index', "$index", '--iso', $builtDisc, '--workspace', $space, '--json')
        $plan = $answer.Text | ConvertFrom-Json
        $issues = @(Get-JsonValue $plan 'issues' | Where-Object { $_ })
        # Une propriété inconnue n'est qu'un avertissement : le preset de cet essai n'en a pas.
        Confirm-None 'Plan : ni erreur ni propriété inconnue' @($issues | Where-Object { $_.severity -eq 'error' -or $_.code -eq 'NTL-PRESET-010' } | ForEach-Object { "$($_.code) $($_.message)" }) @(Get-JsonValue $plan 'steps').Count 'étapes'
        foreach ($issue in $issues) { Write-Host "  $($issue.severity) $($issue.code) : $($issue.message)" }
        $script:isPlanned = $true
    }

    Invoke-Part 'Construction' -Possible $script:isPlanned {
        if (-not (Test-Time 'Construction' 25)) { return }
        $source = $script:sourcePath
        $index = $script:editionIndex
        Invoke-Line $script:lines[4]
        $code = $script:lastCode
        Show-Build $space ($code -ne 0)
        Confirm-Equal 'Cinquième commande du README : ntlike build' 0 $code
        if (-not (Test-Path -LiteralPath $builtDisc)) { throw 'Aucune ISO construite.' }
        $script:journal = Get-Journal $space
        Write-Host ('{0} : {1:N1} Go' -f $builtDisc, ((Get-Item -LiteralPath $builtDisc).Length / 1GB))
        $script:isBuilt = $true
        # Ni la source ni le support intermédiaire ne servent plus : leur place va à la machine virtuelle.
        Clear-Work @((Join-Path $space 'Media'), (Join-Path $space 'Temp'))
        if (-not $Image) { Clear-Work @($library) }
    }

    Invoke-Part 'ISO construite, relue par DISM' -Possible $script:isBuilt {
        $media = Mount-Iso $builtDisc
        try {
            $file = Get-ChildItem -LiteralPath (Join-Path $media 'sources') -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
            if (-not $file) { throw "Pas d'image d'installation dans l'ISO." }
            Confirm-Equal "Éditions de l'ISO" (@($script:editions | ForEach-Object index) -join ', ') (@(Get-WindowsImage -ImagePath $file.FullName | ForEach-Object ImageIndex) -join ', ')
            Confirm-Answer (Join-Path $media 'autounattend.xml')
            Mount-Install $file.FullName $script:editionIndex $mount -ReadOnly
            try {
                $after = Read-Content $mount $script:chosenEdition
                $wanted = $script:asked
                $changes = @{}
                $changes.Apps = Confirm-Change 'Applications' 'Apps' $after $wanted.Apps
                $changes.Capabilities = Confirm-Change 'Capacités' 'Capabilities' $after $wanted.Capabilities
                $states = @{}
                foreach ($name in $wanted.FeaturesOff) { $states[$name] = 'Disabled' }
                foreach ($name in $wanted.FeaturesOn) { $states[$name] = 'Enabled' }
                # Une fonctionnalité emporte celles qu'elle contient : SMB1Protocol, puis SMB1Protocol-Client.
                $family = @(@($states.Keys) + @(foreach ($part in $carried.Keys) { if ($wanted.Capabilities -like $part) { $carried[$part] } }) | ForEach-Object { [regex]::Escape($_) }) -join '|'
                $changes.Features = Confirm-Change 'Fonctionnalités' 'Features' $after @() $states $(if ($family) { "^([-+] )?($family)" } else { '^$' })
                $starts = @{}
                foreach ($name in $wanted.ServicesOff) { $starts[$name] = '4' }
                # Services que SMB 1, la télécopie, le lecteur multimédia, les dossiers de travail, OpenSSH ou le pilote ajouté emportent ou apportent ;
                # et celui de NTLike, qui lance la post-installation au premier démarrage puis s'efface.
                $tied = @('NTLikeLaunch', 'mrxsmb10', 'srv', 'Fax', 'WMPNetworkSvc', 'workfolderssvc', 'simptcp', 'ssh-agent', 'sshd') + @(if ($wanted.Driver) { $wanted.Driver.Services }) | ForEach-Object { [regex]::Escape($_) }
                $changes.Services = Confirm-Change 'Services' 'Services' $after $wanted.ServicesGone $starts "^([-+] )?($($tied -join '|'))( :|`$)"
                $changes.SystemApps = Confirm-Change 'Applications système' 'SystemApps' $after $wanted.SystemApps
                $changes.Tasks = Confirm-Change 'Tâches planifiées' 'Tasks' $after $wanted.Tasks @{} '^- \\Microsoft\\Windows\\(SMB|Windows Media Sharing|Work Folders)\\'
                # Une capacité ou une fonctionnalité retirée emporte ses paquets, jamais ceux de Windows, de sa langue ni de ses mises à jour ;
                # seule une fonctionnalité activée en ajoute.
                $lostParts = '^- (?!Package_for_|.*(Foundation|LanguagePack|LanguageFeatures|Licenses|Security-SPP))| : '
                $null = Confirm-Change 'Paquets' 'Packages' $after @() @{} $(if ($wanted.FeaturesOn.Count) { "$lostParts|^\+ " } elseif ($wanted.Capabilities.Count -or $states.Count) { $lostParts } else { '^$' })
                $drivers = @(Compare-Name $script:before.Drivers $after.Drivers)
                Confirm-Equal 'Pilotes ajoutés' $(if ($wanted.Driver) { "+ $($wanted.Driver.Inf)" }) ($drivers -join ', ')
                foreach ($value in Get-ExpectedValue) {
                    # Use-Hive a ses propres $Path et $Name, que ce bloc verrait à la place.
                    $keyPath, $valueName, $data = $value
                    Confirm-Equal "Registre : $keyPath\$valueName" $data (Use-Hive $mount 'SOFTWARE' { param($Root) Get-RegistryValue $Root ($keyPath -replace '^SOFTWARE\\', '') $valueName })
                }
                Confirm-Equal "Marque de la construction dans l'image" $script:journal.id (Get-BuildIdentity $mount)
                Confirm-BuildReport $changes
            }
            finally { Dismount-Install }
        }
        finally { Dismount-DiskImage -ImagePath $builtDisc | Out-Null }
    }

    if ($NoInstall) { Add-Check 'Essai dans une machine virtuelle' 'IGNORE' '-NoInstall' }
    else {
        Invoke-Part 'Essai dans une machine virtuelle' -Possible $script:isBuilt {
            if (-not (Test-Time 'Essai dans une machine virtuelle' 25)) { return }
            $file = Join-Path $ReportDirectory 'essai-vm.json'
            if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
            $code = Invoke-Trial $file
            Confirm-Equal 'ntlike trial run' 0 $code
            if (Test-Path -LiteralPath $file) { $script:trial = @(([IO.File]::ReadAllText($file, $script:Utf8) | ConvertFrom-Json).results) | Select-Object -First 1 }
            if ($code -ne '0') { Show-Installation }
            if (-not $script:trial) { throw "L'essai n'a pas de rapport." }
            Write-Host ('Essai : {0:N0} min, {1}' -f ($script:trial.seconds / 60), (Get-JsonValue $script:trial 'reading'))
            Confirm-Trial $script:trial
        }

        Invoke-Part 'Windows installé, lu sans NTLike' -Possible ($null -ne $script:trial) {
            $machine = Get-TrialMachine | Select-Object -First 1
            if (-not $machine) { throw "La machine n'a pas été gardée." }
            Confirm-Guest $machine.Name
        }

        Invoke-Part 'Machine effacée' -Possible $script:isBuilt {
            $answer = Invoke-Program @('trial', 'clean', '--workspace', $space, '--kept', '--yes', '--json')
            Confirm-Equal 'ntlike trial clean' 0 $answer.Code
            Confirm-Equal 'Machines restantes' 0 @(Get-TrialMachine).Count
        }
    }

    Invoke-Part 'Aucun mot de passe dans les journaux' -Possible $script:isBuilt {
        $files = @(foreach ($folder in 'Logs', 'Essais', 'Constructions') { Get-ChildItem -LiteralPath (Join-Path $space $folder) -Recurse -File -ErrorAction SilentlyContinue | Where-Object Name -match '\.(log|json|html|txt|xml|ps1)$' | ForEach-Object FullName })
        Confirm-None 'Mot de passe absent' @(foreach ($file in $files) { $text = [IO.File]::ReadAllText($file); if (@($secrets | Where-Object { $text.Contains($_) }).Count) { $file } }) $files.Count 'fichiers lus'
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    if (-not $NoInstall) {
        foreach ($machine in @(try { Get-TrialMachine } catch { Write-Host "Hyper-V : $($_.Exception.Message)" })) { try { Stop-VM -Name $machine.Name -TurnOff -Force -ErrorAction SilentlyContinue; Remove-VM -Name $machine.Name -Force } catch { Write-Host "$($machine.Name) reste : $($_.Exception.Message)" } }
    }
    foreach ($disc in @($script:sourceDisc, $builtDisc)) { if ($disc -and (Test-Path -LiteralPath $disc)) { try { if ((Get-DiskImage -ImagePath $disc).Attached) { Dismount-DiskImage -ImagePath $disc | Out-Null } } catch { Write-Host "$disc : $($_.Exception.Message)" } } }
    Clear-Work @($space, $mount, $library, (Join-Path $WorkDirectory 'Pilotes'))
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'images'))
