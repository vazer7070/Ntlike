<#
.SYNOPSIS
  Essaie la vraie fenêtre de NTLike sur une vraie image Windows.
.DESCRIPTION
  L'utilisateur est un programme (Ntlike.Gui.Tests --real, voir docs/dev/ui/essai-fenetre.md) : il ouvre l'ISO, monte l'édition, compare les
  pages à l'image, cherche, modifie, enregistre le preset, construit, arrête une construction, ferme la fenêtre. Ce script fait ce qui se
  passe avant et après, sans NTLike : l'image lue par DISM et dans son registre, l'ISO construite relue, ce qui reste sur l'ordinateur.

    1. L'image d'origine est montée en lecture seule et lue.
    2. Le parcours de l'utilisateur. Avec -Quick : aucune construction.
    3. Avec -Quick : une petite image .esd faite ici est reçue et préparée par la page « Télécharger ».
    4. Sans -Quick : l'ISO construite est relue.
    5. Sans -Quick : la construction arrêtée est reprise, le programme meurt pendant qu'il travaille, puis la fenêtre suivante abandonne.

  Avec -Download, l'image vient de la page « Télécharger », une fois, des adresses que NTLike lit lui-même.
  À lancer en administrateur, dans un dossier de travail réservé à l'essai. Un quart d'heure et 15 Go avec -Quick ; une heure et 45 Go sans.
.EXAMPLE
  .\Test-Window.ps1 -Program D:\ntlike\fenetre\Ntlike.Gui.Tests.exe -Image D:\ISO\Win11_25H2_French_x64.iso -Quick
#>
[CmdletBinding()]
param(
    # Ntlike.Gui.Tests.exe : la fenêtre et son utilisateur, dans le même processus.
    [Parameter(Mandatory)] [string] $Program,
    # ISO de Windows, ou son adresse https. Inutile avec -Download.
    [string] $Image,
    # Édition modifiée.
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-fenetre',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [switch] $Quick,
    [switch] $Download
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')

$Program = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Program)
$WorkDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDirectory)
$ReportDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
if ($Image -and $Image -notmatch '^https://') { $Image = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Image) }
$mount = Join-Path $WorkDirectory 'lecture'
$window = Join-Path $WorkDirectory 'fenetre'
$factsFile = Join-Path $ReportDirectory 'faits.json'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $window | Out-Null
$script:Ready = $false
$script:IsBuilt = $false
$script:IsCut = $false
$script:Attached = ''
$script:Source = $Image

# --- La fenêtre ---

# Une fenêtre, du démarrage à la fin du processus : ce qu'elle dit va dans ce journal. Rend son code, ou rien si elle a dépassé son temps.
function Invoke-Window([string] $Part, [int] $Minutes, [string[]] $More = @()) {
    $arguments = @('--real', '--part', $Part, '--work', $window, '--report', $ReportDirectory) + $More
    Write-Host ('> {0} {1}' -f (Split-Path -Leaf $Program), ($arguments -join ' '))
    $quoted = foreach ($argument in $arguments) { if ($argument -match '\s') { '"' + $argument + '"' } else { $argument } }
    $summary = Join-Path $ReportDirectory "bilan-$Part.txt"
    if (Test-Path -LiteralPath $summary) { Remove-Item -LiteralPath $summary -Force }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Program -ArgumentList $quoted -WorkingDirectory $WorkDirectory -NoNewWindow -PassThru
    # Sans cette lecture, PowerShell perd le code de sortie.
    $null = $process.Handle
    if (-not $process.WaitForExit($Minutes * 60000)) {
        $process.Kill()
        $process.WaitForExit()
        Add-Check "Fenêtre ($Part)" 'ECHEC' "toujours en marche après $Minutes min : arrêtée"
        return
    }
    Write-Host ('code {0}, {1:N1} min' -f $process.ExitCode, $clock.Elapsed.TotalMinutes)
    # Un programme arrêté en route peut rendre 0.
    if ($process.ExitCode -eq 0 -and -not (Test-Path -LiteralPath $summary)) { return 'arrêtée avant son bilan' }
    $process.ExitCode
}

# --- Lecture sans NTLike ---

# Image d'installation de la source : une ISO, qui reste attachée jusqu'à Close-Source, ou le dossier d'un support.
function Open-Source([string] $Path) {
    $root = $Path
    if (Test-Path -LiteralPath $Path -PathType Leaf) {
        $root = Mount-Iso $Path
        $script:Attached = $Path
    }
    $file = Get-ChildItem -LiteralPath (Join-Path $root 'sources') -File -ErrorAction SilentlyContinue | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
    if (-not $file) { Close-Source; throw "Pas d'install.wim ni d'install.esd dans $Path" }
    $file
}

function Close-Source {
    if ($script:Attached) {
        $path = $script:Attached
        $script:Attached = ''
        Dismount-DiskImage -ImagePath $path | Out-Null
    }
}

# Tâches planifiées inscrites dans l'image : « \Microsoft\Windows\… ».
function Get-TaskPath([string] $Path) {
    Use-Hive $Path 'SOFTWARE' {
        param($Root)
        $tree = 'Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree'
        $pending = New-Object 'System.Collections.Generic.Stack[string]'
        $pending.Push('')
        while ($pending.Count) {
            $folder = $pending.Pop()
            foreach ($name in Get-RegistryKeyName $Root "$tree$folder") {
                $task = "$folder\$name"
                if ($null -ne (Get-RegistryValue $Root "$tree$task" 'Id')) { $task }
                $pending.Push($task)
            }
        }
    }
}

# L'image montée, avec ce que Images.ps1 ne lit pas : tâches et pilotes tiers.
function Read-Image([string] $Path) {
    $content = Read-ImageContent $Path
    foreach ($name in 'Tasks', 'Drivers') {
        $found = @()
        try { $found = @(if ($name -eq 'Tasks') { Get-TaskPath $Path } else { Get-WindowsDriver -Path $Path | ForEach-Object { Split-Path -Leaf $_.OriginalFileName } }) }
        catch { Add-Check "Lecture de l'image : $name" 'ECHEC' $_.Exception.Message }
        Write-Host "$name : $($found.Count)"
        $content | Add-Member -NotePropertyName $name -NotePropertyValue $found
    }
    $content
}

# Noms de chaque sorte, de la forme que la fenêtre montre.
function Get-NameList($Content) {
    [ordered]@{
        apps = @($Content.Apps | ForEach-Object DisplayName)
        capabilities = @($Content.Capabilities | Where-Object { "$($_.State)" -notin 'NotPresent', 'Removed', 'UninstallPending' } | ForEach-Object Name)
        features = @($Content.Features | ForEach-Object FeatureName)
        enabledFeatures = @($Content.Features | Where-Object { "$($_.State)" -eq 'Enabled' } | ForEach-Object FeatureName)
        packages = @($Content.Packages | ForEach-Object PackageName)
        services = @($Content.Services | Where-Object { -not ($_.Type -band 11) } | ForEach-Object Name)
        tasks = @($Content.Tasks)
        drivers = @($Content.Drivers)
    }
}

function Save-Facts([IO.FileInfo] $File) {
    $edition = Get-WindowsImage -ImagePath $File.FullName -Index $Index
    Write-Host ('{0} : {1}, {2}, {3}' -f $edition.ImageName, $edition.EditionId, $edition.Version, ($edition.Languages -join ' '))
    Mount-Install $File.FullName $Index $mount -ReadOnly
    try {
        $facts = Get-NameList (Read-Image $mount)
        # La fenêtre lit la liste de dism.exe : un nom qu'il ne donne pas n'est pas un défaut de la page.
        $listed = @(& "$env:SystemRoot\System32\dism.exe" /English "/Image:$mount" /Get-Features | Select-String '^Feature Name : (.+)$' | ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() })
        Write-Host "dism.exe : $($listed.Count) fonctionnalités ; absentes de sa liste : $((Get-Missing $facts.features $listed) -join ', ')"
    } finally { Dismount-Install }
    $facts.name = "$($edition.ImageName)"
    $facts.editionId = "$($edition.EditionId)"
    # « 10.0.26200.6584 » : la page montre « 26200.6584 ».
    $facts.build = "$($edition.Version)" -replace '^\d+\.\d+\.', ''
    $facts.size = [long] $edition.ImageSize
    $facts.languages = @($edition.Languages | ForEach-Object { "$_" -replace '\s.*$', '' })
    [IO.File]::WriteAllText($factsFile, ($facts | ConvertTo-Json -Depth 4), $script:Utf8)
    foreach ($name in 'apps', 'features', 'services') { if (-not $facts[$name].Count) { throw "Image mal lue : aucun élément de « $name »" } }
}

# Ce que la première liste a et que la seconde n'a pas.
function Get-Missing([object[]] $Before, [object[]] $After) { $Before | Where-Object { $After -notcontains $_ } }

# --- Entrées ---

# Un pilote tiers de cet ordinateur, et un fichier.
function New-Input {
    $folder = Join-Path $window 'pilote'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [IO.File]::WriteAllText((Join-Path $window 'essai-fenetre.txt'), 'Essai de la fenêtre', $script:Utf8)
    $sizes = foreach ($driver in Get-WindowsDriver -Online | Where-Object ClassName -in 'Net', 'SCSIAdapter', 'System', 'Extension') {
        [pscustomobject]@{ Name = $driver.Driver; File = Split-Path -Leaf $driver.OriginalFileName; Size = (Get-ChildItem -LiteralPath (Split-Path -Parent $driver.OriginalFileName) -Recurse -File | Measure-Object Length -Sum).Sum }
    }
    $chosen = $sizes | Sort-Object Size | Select-Object -First 1
    if (-not $chosen) { throw 'Aucun pilote tiers sur cet ordinateur.' }
    $code = Invoke-Logged "$env:SystemRoot\System32\pnputil.exe" @('/export-driver', $chosen.Name, $folder) -Quiet
    if ($code -ne 0) { throw "Export du pilote $($chosen.File) : code $code" }
    Write-Host ('Pilote : {0}, {1:N0} Ko' -f $chosen.File, ($chosen.Size / 1KB))
}

# Un .esd de la forme de ceux de Microsoft, en petit : 1 les fichiers du support, 2 et 3 Windows PE et l'installeur, 4 une édition.
function New-SmallEsd([string] $Boot, [string] $Path) {
    $media = Join-Path $WorkDirectory 'petit-support'
    New-Item -ItemType Directory -Force -Path (Join-Path $media 'sources'), (Join-Path $media 'boot') | Out-Null
    $root = Split-Path -Parent (Split-Path -Parent $Boot)
    foreach ($name in 'setup.exe', 'bootmgr', 'bootmgr.efi', 'boot\bcd', 'boot\boot.sdi') {
        if (Test-Path -LiteralPath (Join-Path $root $name)) { Copy-Item -LiteralPath (Join-Path $root $name) -Destination (Join-Path $media $name) }
    }
    foreach ($file in Get-ChildItem -LiteralPath $media -Recurse -File) { $file.IsReadOnly = $false }
    $dism = "$env:SystemRoot\System32\dism.exe"
    # La compression des .esd ne s'obtient qu'en exportant vers un nouveau fichier : l'édition des fichiers du support passe par un WIM.
    $first = Join-Path $WorkDirectory 'petit-support.wim'
    $steps = @(
        , @('/English', '/Capture-Image', "/ImageFile:$first", "/CaptureDir:$media", '/Name:Windows Setup Media', '/Compress:fast')
        , @('/English', '/Export-Image', "/SourceImageFile:$first", '/SourceIndex:1', "/DestinationImageFile:$Path", '/Compress:recovery')
        , @('/English', '/Export-Image', "/SourceImageFile:$Boot", '/SourceIndex:1', "/DestinationImageFile:$Path", '/Compress:recovery')
        , @('/English', '/Export-Image', "/SourceImageFile:$Boot", '/SourceIndex:2', "/DestinationImageFile:$Path", '/Compress:recovery')
        , @('/English', '/Export-Image', "/SourceImageFile:$Boot", '/SourceIndex:1', "/DestinationImageFile:$Path", '/DestinationName:Windows 11 Essai', '/Compress:recovery')
    )
    foreach ($step in $steps) {
        $code = Invoke-Logged $dism $step -Quiet
        if ($code -ne 0) { throw "DISM a renvoyé $code pour $($step[1])" }
    }
    Write-Host ('{0} : {1:N0} Mo, {2} images' -f $Path, ((Get-Item -LiteralPath $Path).Length / 1MB), @(Get-WindowsImage -ImagePath $Path).Count)
    Remove-Item -LiteralPath $first, $media -Recurse -Force
}

# Dossier du support que la page « Télécharger » a préparé.
function Get-Prepared {
    $files = @(Get-ChildItem -LiteralPath (Join-Path $window 'images') -Recurse -File -ErrorAction SilentlyContinue)
    $install = $files | Where-Object { $_.Name -match '^install\.(wim|esd)$' -and $_.Directory.Name -eq 'sources' } | Select-Object -First 1
    if ($install) { return $install.Directory.Parent.FullName }
    # Une image reçue telle quelle.
    $iso = $files | Where-Object Extension -eq '.iso' | Select-Object -First 1
    if (-not $iso) { throw "La page « Télécharger » n'a laissé ni support ni ISO." }
    $iso.FullName
}

# --- Résultat ---

function Confirm-Result {
    $wanted = [IO.File]::ReadAllText((Join-Path $ReportDirectory 'prevu-parcours.json'), $script:Utf8) | ConvertFrom-Json
    $before = [IO.File]::ReadAllText($factsFile, $script:Utf8) | ConvertFrom-Json
    $file = Open-Source $wanted.iso
    try {
        $script:Answer = ''
        $root = Split-Path -Parent (Split-Path -Parent $file.FullName)
        Write-Host ('{0} : {1:N1} Go, {2} édition(s)' -f $file.Name, ($file.Length / 1GB), @(Get-WindowsImage -ImagePath $file.FullName).Count)
        if (Test-Path -LiteralPath (Join-Path $root 'autounattend.xml')) { $script:Answer = Join-Path $root 'autounattend.xml' }
        Mount-Install $file.FullName 1 $mount -ReadOnly
        try {
            $content = Read-Image $mount
            $after = Get-NameList $content
            Confirm-None 'Applications retirées absentes' @($wanted.apps | Where-Object { $after.apps -contains $_ }) @($wanted.apps).Count 'applications'
            Confirm-None 'Les autres applications restent' (Get-Missing @($before.apps | Where-Object { $wanted.apps -notcontains $_ }) $after.apps) @($after.apps).Count 'applications'
            Confirm-That 'Capacité retirée absente' { $after.capabilities -notcontains $wanted.capability } $wanted.capability
            Confirm-None 'Les autres capacités restent' (Get-Missing @($before.capabilities | Where-Object { $_ -ne $wanted.capability }) $after.capabilities) @($after.capabilities).Count 'capacités'
            Confirm-That 'Fonctionnalité désactivée' { $after.enabledFeatures -notcontains $wanted.feature } $wanted.feature
            Confirm-None 'Les autres fonctionnalités restent activées' (Get-Missing @($before.enabledFeatures | Where-Object { $_ -ne $wanted.feature }) $after.enabledFeatures) @($after.enabledFeatures).Count 'fonctionnalités'
            Confirm-Equal "Service $($wanted.service) désactivé" 4 ($content.Services | Where-Object Name -eq $wanted.service | ForEach-Object Start)
            Confirm-None 'Les autres services restent' (Get-Missing $before.services $after.services) @($after.services).Count 'services'
            Confirm-None 'Les tâches restent' (Get-Missing $before.tasks $after.tasks) @($after.tasks).Count 'tâches'
            $policy = Use-Hive $mount 'SOFTWARE' { param($Root) Get-RegistryValue $Root 'Policies\Microsoft\Windows\AdvertisingInfo' 'DisabledByGroupPolicy' }
            Confirm-Equal 'Réglage inscrit dans le registre' 1 $policy
            $inf = @(Get-ChildItem -LiteralPath $wanted.driverFolder -Recurse -File -Filter '*.inf' | ForEach-Object Name)
            Confirm-None 'Pilote ajouté' (Get-Missing $inf $after.drivers) $inf.Count 'pilote(s)'
            $copied = Join-Path (Join-Path $mount $wanted.fileDestination) (Split-Path -Leaf $wanted.file)
            Confirm-Equal 'Fichier ajouté' ([IO.File]::ReadAllText($wanted.file)) $(if (Test-Path -LiteralPath $copied) { [IO.File]::ReadAllText($copied) } else { 'absent' })
            foreach ($place in 'Windows\Panther\unattend.xml', 'Windows\Panther\Unattend\unattend.xml') {
                if (-not $script:Answer -and (Test-Path -LiteralPath (Join-Path $mount $place))) { $script:Answer = Join-Path $mount $place }
            }
            if ($script:Answer) {
                $text = [IO.File]::ReadAllText($script:Answer)
                Write-Host "Fichier de réponses : $($script:Answer)"
                foreach ($name in 'computerName', 'account') { Confirm-That "Fichier de réponses : $($wanted.$name)" { $text.Contains(">$($wanted.$name)<") } }
                # Masqué, un mot de passe vide donne aussi une valeur : celle du mot « Password » seul.
                Confirm-That 'Fichier de réponses : mot de passe du compte' {
                    $secret = ([xml]$text).SelectNodes("//*[local-name()='LocalAccount']/*[local-name()='Password']/*[local-name()='Value']") | ForEach-Object InnerText
                    $secret -and $secret -ne [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes('Password'))
                }
            }
            else { Add-Check 'Fichier de réponses' 'ECHEC' "ni à la racine de l'ISO, ni dans l'image" }
        }
        finally { Dismount-Install }
    }
    finally { Close-Source }
}

# DISM encore en marche, hors de celui que les commandes de ce script gardent sous elles.
function Get-DismProcess {
    Get-Process -Name dism, DismHost, oscdimg -ErrorAction SilentlyContinue | Where-Object { "$($_.Parent.Id)" -ne "$PID" } | ForEach-Object { "$($_.ProcessName) $($_.Id)" }
}

function Confirm-Clean([string] $When) {
    # DismHost finit un instant après la commande qui l'a lancé.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (@(Get-DismProcess).Count -and $clock.Elapsed.TotalSeconds -lt 60) { Start-Sleep -Seconds 1 }
    Confirm-Equal "$When : aucune image montée" '' (@(Get-MountUnder $WorkDirectory | ForEach-Object Path) -join ', ')
    Confirm-Equal "$When : aucune ruche chargée" '' (@(Get-HiveUnder $WorkDirectory) -join ', ')
    Confirm-Equal "$When : aucun DISM en marche" '' (@(Get-DismProcess) -join ', ')
}

# --- Déroulement ---

try {
    if (-not (Test-Path -LiteralPath $Program)) { throw "Fichier introuvable : $Program" }
    if (-not $Download -and -not $Image) { throw 'Une image, ou -Download.' }
    $script:ServicingKeys = @(Get-ServicingKey)
    $needed = if ($Quick) { 15 } elseif ($Download) { 60 } else { 45 }
    $free = Get-FreeSpace $WorkDirectory
    if ($free -lt $needed) { throw ('{0:N0} Go libres dans {1}, {2} nécessaires' -f $free, $WorkDirectory, $needed) }

    Invoke-Part 'Pilote et fichier à ajouter' { New-Input }

    if ($Download) {
        Invoke-Part 'Image reçue par la page « Télécharger »' {
            Confirm-Equal 'Page « Télécharger » : code' 0 (Invoke-Window 'telechargement' 85)
            $script:Source = Get-Prepared
            Write-Host "Support : $($script:Source)"
            Confirm-Clean 'Après la préparation'
        }
    }
    elseif ($Image -match '^https://') {
        Invoke-Part "Téléchargement de l'ISO" {
            $script:Source = Join-Path $WorkDirectory 'windows.iso'
            Save-Download $Image $script:Source
            Write-Host ('{0:N1} Go' -f ((Get-Item -LiteralPath $script:Source).Length / 1GB))
        }
    }

    Invoke-Part "Image d'origine, lue par DISM" {
        $file = Open-Source $script:Source
        try {
            Save-Facts $file
            # Fait ici, tant que l'ISO est attachée.
            if ($Quick) {
                try { New-SmallEsd (Join-Path $file.DirectoryName 'boot.wim') (Join-Path $WorkDirectory 'petit.esd') }
                catch { Add-Check 'Petite image .esd' 'ECHEC' $_.Exception.Message }
            }
        }
        finally { Close-Source }
        $script:Ready = $true
    } ([bool] $script:Source -and (Test-Path -LiteralPath $script:Source))

    $more = @('--image', $script:Source, '--facts', $factsFile)
    if ($Quick) { $more += '--quick' }
    Invoke-Part "Parcours de l'utilisateur" {
        $code = Invoke-Window 'parcours' $(if ($Quick) { 25 } else { 80 }) $more
        Confirm-Equal 'Parcours : code' 0 $code
        foreach ($iso in Get-ChildItem -Path (Join-Path $window 'sortie\*.iso') -ErrorAction SilentlyContinue) {
            Write-Host ('{0} : {1:N1} Go' -f $iso.Name, ($iso.Length / 1GB))
            if ($iso.Name -eq 'fenetre.iso') { $script:IsBuilt = $true }
        }
        if (-not $Quick) { Confirm-That 'ISO construite' { $script:IsBuilt } }
        # Fin des journaux, et étapes de la dernière construction.
        if ("$code" -ne '0') { Show-Build (Join-Path $window 'espace') $true }
        Confirm-Clean 'Après le parcours'
    } $script:Ready

    if ($Quick) {
        Invoke-Part 'Petite image .esd reçue et préparée' {
            $clean = Join-Path $window 'images'
            if (Test-Path -LiteralPath $clean) { Remove-Item -LiteralPath $clean -Recurse -Force }
            Confirm-Equal 'Page « Télécharger » : code' 0 (Invoke-Window 'telechargement' 20 @('--esd', (Join-Path $WorkDirectory 'petit.esd')))
            $prepared = Get-Prepared
            $boot = @(Get-WindowsImage -ImagePath (Join-Path $prepared 'sources\boot.wim'))
            $install = @(Get-WindowsImage -ImagePath (Get-ChildItem -LiteralPath (Join-Path $prepared 'sources') -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1).FullName)
            Confirm-Equal 'Support préparé : images de démarrage' 2 $boot.Count
            Confirm-Equal 'Support préparé : édition' 'Windows 11 Essai' ($install.ImageName -join ', ')
            Confirm-That 'Support préparé : fichiers du support' { Test-Path -LiteralPath (Join-Path $prepared 'setup.exe') }
            Confirm-Clean 'Après la préparation'
        } (Test-Path -LiteralPath (Join-Path $WorkDirectory 'petit.esd'))
    }
    else {
        Invoke-Part 'ISO construite, relue sans NTLike' { Confirm-Result } $script:IsBuilt
        # Reprise et fin brutale : la place de la première ISO sert à la seconde.
        Remove-Item -Path (Join-Path $window 'sortie\fenetre.iso') -Force -ErrorAction SilentlyContinue
        Invoke-Part 'Construction reprise, programme arrêté brutalement' {
            Confirm-Equal "Fenêtre arrêtée pendant qu'elle travaille : code" (-1) (Invoke-Window 'coupure' 35)
            $script:IsCut = @(Get-MountUnder $WorkDirectory).Count -gt 0
            Confirm-That 'Image restée montée' { $script:IsCut }
        } $script:IsBuilt
        Invoke-Part 'Construction abandonnée depuis la fenêtre suivante' {
            Confirm-Equal 'Abandon : code' 0 (Invoke-Window 'abandon' 20)
        } $script:IsCut
    }

    Invoke-Part 'Ce qui reste sur cet ordinateur' { Confirm-Clean 'À la fin' }
}
catch {
    Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message
    Write-Host $_.ScriptStackTrace
}
finally {
    try { Close-Source } catch { Write-Host "ISO encore attachée : $($_.Exception.Message)" }
    Clear-Work @($window, $mount)
}

exit [Math]::Min(1, (Save-Checks $ReportDirectory 'fenetre'))
