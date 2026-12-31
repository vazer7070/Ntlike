# Image Windows copiée, montée et relue sans NTLike, constructions et leurs journaux (à charger après Common.ps1).

$script:Utf8 = New-Object System.Text.UTF8Encoding $false
$script:Started = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
$script:Mounts = New-Object 'System.Collections.Generic.Stack[string]'
$script:ServicingKeys = @()

# --- Parties et contrôles ---

function Get-FreeSpace([string] $Path) { ([IO.DriveInfo] [IO.Path]::GetPathRoot([IO.Path]::GetFullPath($Path))).AvailableFreeSpace / 1GB }

# Une partie de l'essai : une erreur y met fin sans empêcher les suivantes, qui en lisent les variables « $script: ».
function Invoke-Part([string] $Title, [scriptblock] $Part, [bool] $Possible = $true) {
    Write-Section ('{0} ({1:N0} Go libres)' -f $Title, (Get-FreeSpace $WorkDirectory))
    if (-not $Possible) { Add-Check $Title 'IGNORE' "une partie précédente n'a pas abouti"; return }
    try { & $Part }
    catch {
        Add-Check "$Title : jusqu'au bout" 'ECHEC' $_.Exception.Message
        Write-Host $_.ScriptStackTrace
        Show-DismError (Join-Path $env:SystemRoot 'Logs\DISM\dism.log')
    }
}

# Contrôle réussi si aucun des éléments comparés n'est en défaut. Sans rien à comparer, il échoue, ou est ignoré avec -Optional.
function Confirm-None([string] $Name, [object[]] $Wrong, [int] $Among, [string] $Unit, [switch] $Optional) {
    $Wrong = @($Wrong | Where-Object { $_ })
    if ($Wrong.Count) { Add-Check $Name 'ECHEC' ('{0} : {1}' -f $Wrong.Count, (($Wrong | Select-Object -First 15) -join ' ; ')) }
    elseif ($Among -lt 1) { Add-Check $Name $(if ($Optional) { 'IGNORE' } else { 'ECHEC' }) "rien à comparer ($Unit)" }
    else { Add-Check $Name 'OK' "$Among $Unit" }
}

# --- NTLike ---

# Lance ntlike et rend son code, sa sortie et ses messages, séparés. Une fonction qui donne sa propre variable $Program lance un autre programme.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> {0} {1}' -f [IO.Path]::GetFileNameWithoutExtension($Program), ($Arguments -join ' '))
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $errors = @($lines | Where-Object { $_ -is [Management.Automation.ErrorRecord] }) -join [Environment]::NewLine
    Write-Host ('code {0}, {1:N0} s' -f $code, $clock.Elapsed.TotalSeconds)
    if ($errors) { Write-Host $errors }
    [pscustomobject]@{ Code = $code; Errors = $errors; Text = @($lines | Where-Object { $_ -isnot [Management.Automation.ErrorRecord] }) -join [Environment]::NewLine }
}

# Lance ntlike et contrôle son code ; ce qu'il a dit n'est affiché que si ce code n'est pas l'un de ceux attendus.
function Confirm-Program([string] $Title, [string[]] $Arguments, [int[]] $Expected = 0) {
    $answer = Invoke-Program $Arguments
    if ($Expected -contains $answer.Code) { Add-Check $Title 'OK' "code $($answer.Code)" }
    else {
        Add-Check $Title 'ECHEC' "code $($answer.Code) au lieu de $($Expected -join ' ou ')"
        ($answer.Text -split '\r?\n' | Select-Object -Last 60) -join [Environment]::NewLine | Write-Host
    }
    $answer
}

# Lance un programme de Windows et rend ce qu'il écrit ; un code autre que 0 est une erreur.
function Invoke-Native([string] $File, [string[]] $Arguments) {
    $ErrorActionPreference = 'Continue'
    $text = (& $File @Arguments 2>&1) -join [Environment]::NewLine
    if ($LASTEXITCODE -ne 0) { throw "$File, code $LASTEXITCODE : $text" }
    $text
}

# Valeur lue dans du JSON (« unattend.timeZone ») ; rien si elle manque : NTLike n'écrit pas ce qui est vide.
function Get-JsonValue($Object, [string] $Path) {
    foreach ($part in $Path.Split('.')) {
        if ($null -eq $Object -or -not $Object.PSObject.Properties[$part]) { return }
        $Object = $Object.$part
    }
    $Object
}

# Sans programme qui démarre, sans image ou sans place, le reste coûterait du temps pour rien.
function Assert-Program {
    if (-not (Test-Path -LiteralPath $Program)) { throw "Fichier introuvable : $Program" }
    $answer = Invoke-Program @('version')
    if ($answer.Code -ne 0) { throw "ntlike ne démarre pas : code $($answer.Code)" }
    Write-Host $answer.Text
}

function Assert-Input {
    $script:ServicingKeys = @(Get-ServicingKey)
    Assert-Program
    if (-not (Test-Path -LiteralPath $Image)) { throw "Fichier introuvable : $Image" }
    $free = Get-FreeSpace $WorkDirectory
    $needed = 2.5 * (Get-Item -LiteralPath $Image).Length / 1GB
    if ($free -lt $needed) { throw ('{0:N0} Go libres dans {1}, {2:N0} nécessaires' -f $free, $WorkDirectory, $needed) }
}

# Dernier journal d'un espace de travail.
function Get-JournalFile([string] $Workspace) {
    Get-ChildItem -Path (Join-Path $Workspace 'Constructions\*\journal.json') -ErrorAction SilentlyContinue | Sort-Object LastWriteTimeUtc | Select-Object -Last 1
}

# Son contenu. NTLike le remplace pendant la construction : la lecture ne doit pas l'en empêcher.
function Get-Journal([string] $Workspace) {
    $file = Get-JournalFile $Workspace
    if (-not $file) { return }
    $reader = New-Object IO.StreamReader ([IO.File]::Open($file.FullName, 'Open', 'Read', 'ReadWrite, Delete')), $script:Utf8
    try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Close() }
}

# Durée et état de chaque étape, puis le rapport ; après un échec, la fin des journaux. Tout ce qui sert à comprendre est affiché : les
# fichiers du rapport ne se téléchargent pas toujours.
function Show-Build([string] $Workspace, [bool] $Failed) {
    $journal = Get-Journal $Workspace
    if ($journal) {
        foreach ($step in $journal.steps) {
            Write-Host ('  {0,5:N0} s  {1} : {2}' -f $step.seconds, $step.state, $step.title)
            foreach ($warning in $step.warnings) { Write-Host "           $warning" }
        }
        $folder = Join-Path $Workspace "Constructions\$($journal.id)"
        foreach ($file in Get-ChildItem -LiteralPath $folder -File | Where-Object Name -match '^(journal\.json|rapport\.)') { Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory "$($journal.id).$($file.Name)") -Force }
        $report = Join-Path $folder 'rapport.json'
        if (Test-Path -LiteralPath $report) {
            foreach ($section in ([IO.File]::ReadAllText($report, $script:Utf8) | ConvertFrom-Json).sections) {
                foreach ($entry in $section.entries) { Write-Host ('  {0} : {1} {2} {3}' -f $section.title, $entry.status, $entry.name, $(if ($entry.PSObject.Properties['detail']) { "($($entry.detail))" })) }
            }
        }
    }
    if (-not $Failed) { return }
    foreach ($file in Get-ChildItem -Path (Join-Path $Workspace 'Logs\ntlike-*.log') -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1) {
        Write-Host "--- $($file.FullName)"
        Get-Content -LiteralPath $file.FullName -Tail 60 -Encoding UTF8 | Write-Host
    }
    Show-DismError (Join-Path $Workspace 'Logs\dism.log')
    Show-DismError (Join-Path $env:SystemRoot 'Logs\CBS\CBS.log')
}

# Dernières erreurs écrites par DISM depuis le début de l'essai.
function Show-DismError([string] $File) {
    if (-not (Test-Path -LiteralPath $File)) { return }
    Write-Host "--- $File (erreurs et avertissements)"
    Get-Content -LiteralPath $File -Tail 20000 | Where-Object { $_ -match '^(\S+ \S+), (Error|Warning)\s' -and $Matches[1] -ge $script:Started } | Select-Object -Last 60 | Write-Host
}

# Supprime un espace de travail, où une construction a pu laisser son image montée.
function Remove-Workspace([string] $Workspace) {
    if (-not (Test-Path -LiteralPath $Workspace)) { return }
    if (Test-Path -LiteralPath $Workspace -PathType Container) { foreach ($image in Get-MountUnder $Workspace) { Remove-Mount $image.Path } }
    Remove-Item -LiteralPath $Workspace -Recurse -Force
}

# Démonte les images ouvertes, puis supprime des fichiers et des dossiers de l'essai.
function Clear-Work([string[]] $Paths) {
    while ($script:Mounts.Count) { try { Dismount-Install } catch { Add-Check "Démontage de l'image" 'ECHEC' $_.Exception.Message } }
    foreach ($item in $Paths) { try { Remove-Workspace $item } catch { Write-Host "$item reste : $($_.Exception.Message)" } }
}

# --- Image ---

# Attache une ISO et rend la racine de son lecteur, dont la lettre peut se faire attendre.
function Mount-Iso([string] $Iso) {
    $disk = Mount-DiskImage -ImagePath $Iso -PassThru
    foreach ($attempt in 1..20) {
        $letter = "$($disk | Get-Volume -ErrorAction SilentlyContinue | ForEach-Object DriveLetter)".Trim([char[]] @(0, 32))
        if ($letter) { return "${letter}:\" }
        Start-Sleep -Milliseconds 500
    }
    Dismount-DiskImage -ImagePath $Iso | Out-Null
    throw "Aucune lettre de lecteur pour $Iso"
}

# Copie l'image d'installation d'une ISO et rend l'index à y monter. Une ESD ne se monte pas : son édition est exportée.
function Copy-InstallImage([string] $Iso, [int] $ImageIndex, [string] $Destination) {
    $media = Mount-Iso $Iso
    try {
        $source = Get-ChildItem -LiteralPath "${media}sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        if (-not $source) { throw "Pas d'install.wim ni d'install.esd dans $Iso" }
        Write-Host ('{0} : {1:N1} Go' -f $source.FullName, ($source.Length / 1GB))
        if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Force }
        if ($source.Extension -eq '.esd') {
            Export-WindowsImage -SourceImagePath $source.FullName -SourceIndex $ImageIndex -DestinationImagePath $Destination -CompressionType fast | Out-Null
            $ImageIndex = 1
        }
        else {
            Copy-Item -LiteralPath $source.FullName -Destination $Destination
            [IO.File]::SetAttributes($Destination, 'Normal')
        }
    }
    finally { Dismount-DiskImage -ImagePath $Iso | Out-Null }
    $ImageIndex
}

# Fichier d'installation qu'une construction a laissé dans son espace de travail.
function Get-BuiltImage([string] $Workspace) {
    $file = Get-ChildItem -LiteralPath (Join-Path $Workspace 'Media\sources') -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
    if (-not $file) { throw "Pas d'image construite dans $Workspace" }
    $file.FullName
}

function Mount-Install([string] $File, [int] $ImageIndex, [string] $Path, [switch] $ReadOnly) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $Path -ReadOnly:$ReadOnly | Out-Null
    $script:Mounts.Push($Path)
    Write-Host ('{0}, index {1}, montée en {2:N0} s' -f $File, $ImageIndex, $clock.Elapsed.TotalSeconds)
}

# Abandonne une image montée. Un fichier encore ouvert un instant peut faire échouer un premier essai ; une image que plus aucun programme ne
# sert doit d'abord être remontée.
function Remove-Mount([string] $Path) {
    foreach ($attempt in 1..3) {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        try {
            if ($attempt -gt 1 -or "$(Get-MountUnder $Path | ForEach-Object MountStatus)" -match 'Remount') {
                try { Mount-WindowsImage -Path $Path -Remount | Out-Null } catch { Write-Host "Remontage de $Path : $($_.Exception.Message)" }
            }
            Dismount-WindowsImage -Path $Path -Discard | Out-Null
            return
        }
        catch {
            if ($attempt -eq 3) { throw }
            Write-Host "Démontage de $Path, essai $attempt : $($_.Exception.Message)"
            Start-Sleep -Seconds 5
        }
    }
}

# Démonte la dernière image ouverte.
function Dismount-Install { if ($script:Mounts.Count) { Remove-Mount $script:Mounts.Pop() } }

# Images que Windows croit montées sous un dossier.
function Get-MountUnder([string] $Folder) {
    $root = [IO.Path]::GetFullPath($Folder).TrimEnd('\') + '\'
    Get-WindowsImage -Mounted | Where-Object { "$($_.Path)\".StartsWith($root, [StringComparison]::OrdinalIgnoreCase) }
}

# Clés du registre sous lesquelles NTLike et DISM chargent les ruches d'une image.
function Get-ServicingKey { [Microsoft.Win32.Registry]::LocalMachine.GetSubKeyNames() | Where-Object { $_ -match '^(\{[0-9a-f-]{36}\}|NTLIKE)' } }

# Ruches chargées sur cet ordinateur dont le fichier est sous un dossier, puis clés de NTLike et de DISM apparues depuis le début de l'essai.
function Get-HiveUnder([string] $Folder) {
    $root = [IO.Path]::GetFullPath($Folder).Substring(2).TrimEnd('\') + '\'
    $list = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SYSTEM\CurrentControlSet\Control\hivelist')
    if ($null -eq $list) { throw 'Liste des ruches chargées introuvable.' }
    $found = try {
        foreach ($name in $list.GetValueNames()) {
            $file = "$($list.GetValue($name))" -replace '^(\\Device\\[^\\]+|\\\?\?\\[A-Za-z]:)', ''
            if ($file.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { $name -replace '^\\REGISTRY\\MACHINE\\', '' }
        }
    }
    finally { $list.Close() }
    @($found) + @(Get-ServicingKey | Where-Object { $script:ServicingKeys -notcontains $_ }) | Where-Object { $_ } | Sort-Object -Unique
}

# --- Registre, lu sans PowerShell : le nom d'une clé peut contenir « / », qu'il prend pour un séparateur ---

function Get-RegistryValue([Microsoft.Win32.RegistryKey] $Hive, [string] $Path, [string] $ValueName) {
    $key = $Hive.OpenSubKey($Path)
    if ($null -eq $key) { return }
    try { $key.GetValue($ValueName, $null, 'DoNotExpandEnvironmentNames') } finally { $key.Close() }
}

function Get-RegistryKeyName([Microsoft.Win32.RegistryKey] $Hive, [string] $Path) {
    $key = $Hive.OpenSubKey($Path)
    if ($null -eq $key) { return }
    try { $key.GetSubKeyNames() } finally { $key.Close() }
}

# Écrit une valeur, ou la retire si elle est nulle.
function Set-RegistryValue([Microsoft.Win32.RegistryKey] $Hive, [string] $Path, [string] $ValueName, $Data, [string] $Kind) {
    $key = $Hive.CreateSubKey($Path)
    try { if ($null -eq $Data) { $key.DeleteValue($ValueName, $false) } else { $key.SetValue($ValueName, $Data, $Kind) } }
    finally { $key.Close() }
}

# --- Registre d'une image montée ---

function Invoke-Reg([string[]] $Arguments) {
    $ErrorActionPreference = 'Continue'
    "$(& reg.exe @Arguments 2>&1)"
}

# Charge une ruche sous HKLM\ESSAI_IMAGE et rend le fichier chargé : une copie, sauf pour écrire.
function Mount-Hive([string] $File, [bool] $Write) {
    $loaded = if ($Write) { $File } else { Join-Path $WorkDirectory ('{0}-{1}.hiv' -f (Split-Path -Leaf $File), [Guid]::NewGuid().ToString('N').Substring(0, 8)) }
    # DISM peut garder une ruche ouverte un instant après sa dernière commande : ni copiée, ni chargée avant.
    foreach ($attempt in 1..10) {
        if ($attempt -gt 1) { Start-Sleep -Seconds 2 }
        try {
            if (-not $Write) {
                Copy-Item -LiteralPath $File -Destination $loaded -Force
                [IO.File]::SetAttributes($loaded, 'Normal')
            }
            $answer = Invoke-Reg @('load', 'HKLM\ESSAI_IMAGE', $loaded)
            if ($LASTEXITCODE -eq 0) { return $loaded }
        }
        catch { $answer = $_.Exception.Message }
    }
    if (-not $Write) { Remove-Item -Path "$loaded*" -Force -ErrorAction SilentlyContinue }
    throw "Chargement de la ruche $File impossible : $answer"
}

# Exécute un bloc avec une ruche de l'image chargée ; il reçoit sa clé, en lecture.
function Use-Hive([string] $Path, [string] $Name, [scriptblock] $Action, [switch] $Write) {
    $file = Mount-Hive (Join-Path $Path "Windows\System32\config\$Name") $Write
    try {
        $key = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('ESSAI_IMAGE')
        try { & $Action $key } finally { $key.Close() }
    }
    finally {
        foreach ($attempt in 1..20) {
            [GC]::Collect(); [GC]::WaitForPendingFinalizers()
            $answer = Invoke-Reg @('unload', 'HKLM\ESSAI_IMAGE')
            if ($LASTEXITCODE -eq 0) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($LASTEXITCODE -ne 0) { throw "Ruche $Name encore chargée : $answer" }
        if (-not $Write) { Remove-Item -Path "$file*" -Force -ErrorAction SilentlyContinue }
    }
}

# Services et pilotes : type, démarrage, programme et dépendances directes.
function Get-ServiceList([string] $Path) {
    Use-Hive $Path 'SYSTEM' {
        param($Root)
        $select = $Root.OpenSubKey('Select')
        $set = 'ControlSet{0:000}' -f $select.GetValue('Current')
        $select.Close()
        $services = $Root.OpenSubKey("$set\Services")
        foreach ($name in $services.GetSubKeyNames()) {
            $service = $services.OpenSubKey($name)
            if ($null -ne $service.GetValue('Type')) {
                [pscustomobject]@{
                    Name = $name; Type = $service.GetValue('Type'); Start = $service.GetValue('Start')
                    File = $service.GetValue('ImagePath', '', 'DoNotExpandEnvironmentNames'); Needs = @($service.GetValue('DependOnService') | Where-Object { $_ })
                }
            }
            $service.Close()
        }
        $services.Close()
    }
}

# Applications inscrites pour tous les utilisateurs (Applications), et celles qui en ont été retirées (Deprovisioned).
function Get-AppRegistration([string] $Path) {
    Use-Hive $Path 'SOFTWARE' {
        param($Root)
        foreach ($list in 'Applications', 'Deprovisioned') {
            $key = $Root.OpenSubKey("Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\$list")
            if ($null -eq $key) { continue }
            foreach ($name in $key.GetSubKeyNames()) { [pscustomobject]@{ List = $list; Name = $name } }
            $key.Close()
        }
    }
}

# Identifiant de la construction que NTLike a inscrit dans l'image.
function Get-BuildIdentity([string] $Path) {
    Use-Hive $Path 'SOFTWARE' {
        param($Root)
        $key = $Root.OpenSubKey('NTLike\Build')
        if ($null -eq $key) { return }
        "$($key.GetValue('Id'))"
        $key.Close()
    }
}

# --- Contenu d'une image, à comparer à celui d'une autre ---

# Ce que DISM et le registre disent d'une image montée. Une liste illisible n'empêche pas de lire les autres : c'est un échec, sauf si l'appelant
# donne -Refused, où il la trouve avec sa raison.
function Read-ImageContent([string] $Path, [hashtable] $Refused) {
    $content = [ordered]@{}
    $lists = [ordered]@{
        Apps = { Get-AppxProvisionedPackage -Path $Path | Select-Object DisplayName, PackageName }
        Capabilities = { Get-WindowsCapability -Path $Path | Select-Object Name, State }
        Features = { Get-WindowsOptionalFeature -Path $Path | Select-Object FeatureName, State }
        Packages = { Get-WindowsPackage -Path $Path | Select-Object PackageName, PackageState }
        Services = { Get-ServiceList $Path }
        Registered = { Get-AppRegistration $Path }
    }
    foreach ($name in $lists.Keys) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $content[$name] = @()
        try { $content[$name] = @(& $lists[$name]) } catch { if ($null -ne $Refused) { $Refused[$name] = $_.Exception.Message } else { Add-Check "Lecture de l'image : $name" 'ECHEC' $_.Exception.Message } }
        Write-Host ('{0} : {1}, {2:N0} s' -f $name, $content[$name].Count, $clock.Elapsed.TotalSeconds)
    }
    [pscustomobject] $content
}

# Ce que Windows et DISM écrivent à leur façon à chaque passage : journaux, ruches, sessions, caches, fichiers à supprimer plus tard.
$script:Volatile = '^(Windows\\(Logs|Temp|CbsTemp|Panther|SoftwareDistribution|assembly\\te?mp|servicing\\Sessions|WinSxS\\(Temp|InstallTemp|Backup|ManifestCache)|' +
    'System32\\(config|LogFiles|catroot2|SMI\\Store|DriverStore\\(infpub|infstor|infstrng|drvindex)\.dat))|' +
    'ProgramData\\Microsoft\\Windows\\(AppRepository|WER)|Program Files\\WindowsApps\\(Deleted\w*|MovedPackages))(\\|$)|\.(log|etl|blf|regtrans-ms|LOG1|LOG2)$|NTUSER\.DAT'

# Fichiers : « chemin|taille ». Un lien n'est pas suivi : dans une image, il mène à l'ordinateur qui la lit.
function Get-FileList([string] $Path) {
    $root = $Path.TrimEnd('\') + '\'
    $pending = New-Object 'System.Collections.Generic.Stack[string]'
    $pending.Push('')
    while ($pending.Count) {
        $folder = $pending.Pop()
        try { $entries = (New-Object IO.DirectoryInfo ($root + $folder)).GetFileSystemInfos() }
        catch { "$folder|illisible"; continue }
        foreach ($entry in $entries) {
            $relative = if ($folder) { $folder + '\' + $entry.Name } else { $entry.Name }
            if ($relative -match $script:Volatile) { continue }
            $attributes = [int] $entry.Attributes
            if (-not ($attributes -band 16)) { "$relative|$($entry.Length)"; continue }
            # Dossier marqué comme un lien : c'en est un, ou un dossier que DISM n'a pas encore ouvert.
            if ($attributes -band 1024) {
                $link = Get-Item -LiteralPath $entry.FullName -Force
                if ($link.LinkType) { "$relative|-> $($link.Target)"; continue }
            }
            $pending.Push($relative)
        }
    }
}

# Écrit dans un dossier ce qui a été lu dans une image montée, avec la liste de ses fichiers.
function Save-ImageContent($Content, [string] $Path, [string] $Folder) {
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $lists = @{
        fichiers = @(Get-FileList $Path)
        services = @($Content.Services | ForEach-Object { '{0}|{1}|{2}|{3}|{4}' -f $_.Name, $_.Type, $_.Start, $_.File, ($_.Needs -join ',') })
        applications = @($Content.Registered | ForEach-Object { "$($_.List)|$($_.Name)" })
        dism = @($Content.Packages | ForEach-Object { "paquet|$($_.PackageName)|$($_.PackageState)" }) + @($Content.Apps | ForEach-Object { "application|$($_.PackageName)" }) +
            @($Content.Capabilities | ForEach-Object { "capacité|$($_.Name)|$($_.State)" }) + @($Content.Features | ForEach-Object { "fonctionnalité|$($_.FeatureName)|$($_.State)" })
    }
    foreach ($name in $lists.Keys) { [IO.File]::WriteAllLines((Join-Path $Folder "$name.txt"), [string[]] $lists[$name], $script:Utf8) }
    Write-Host ('{0} fichiers relevés en {1:N0} s' -f $lists.fichiers.Count, $clock.Elapsed.TotalSeconds)
}

# Différences entre deux listes : « - » pour ce qui n'est que dans la première. Un identifiant tiré au hasard en vaut un autre.
function Compare-ContentList([string] $Name, [string] $Expected, [string] $Actual) {
    $sets = foreach ($folder in $Expected, $Actual) {
        $set = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
        foreach ($line in [IO.File]::ReadAllLines((Join-Path $folder "$Name.txt"), $script:Utf8)) { $null = $set.Add(($line -replace '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}', '{guid}')) }
        , $set
    }
    foreach ($line in $sets[0]) { if (-not $sets[1].Contains($line)) { "- $line" } }
    foreach ($line in $sets[1]) { if (-not $sets[0].Contains($line)) { "+ $line" } }
}

# Compare deux contenus. Un programme, un manifeste ou un catalogue doit être le même ; les autres fichiers différents sont seulement montrés.
function Compare-ImageContent([string] $Expected, [string] $Actual) {
    $count = @{}
    foreach ($name in 'fichiers', 'services', 'applications', 'dism') { $count[$name] = [IO.File]::ReadAllLines((Join-Path $Expected "$name.txt")).Count }
    $program = '\.(exe|dll|sys|mui|inf|cat|mum|manifest|cpl|ocx|drv|efi|msc|winmd|pri|xaml|ps1|psm1|psd1|ttf|ttc|nls)\|'
    $files = @(Compare-ContentList 'fichiers' $Expected $Actual)
    Confirm-None 'Mêmes programmes, bibliothèques et manifestes' @($files | Where-Object { $_ -match $program }) $count.fichiers 'fichiers'
    $others = @($files | Where-Object { $_ -notmatch $program })
    Write-Host "Autres fichiers différents : $($others.Count)"
    $others | Select-Object -First 40 | ForEach-Object { Write-Host "  $_" }
    Confirm-None 'Mêmes services et pilotes' (Compare-ContentList 'services' $Expected $Actual) $count.services 'services'
    Confirm-None 'Mêmes applications inscrites et retirées' (Compare-ContentList 'applications' $Expected $Actual) $count.applications 'applications'
    Confirm-None 'Mêmes paquets, applications, capacités et fonctionnalités' (Compare-ContentList 'dism' $Expected $Actual) $count.dism 'lignes de DISM'
}

# Garde le contenu d'une image construite d'une traite, son preset et son rapport, pour Test-Resume.ps1.
function Save-Reference($Content, [string] $Path, [string] $Preset, [string] $Workspace, [string] $Folder) {
    Save-ImageContent $Content $Path $Folder
    Copy-Item -LiteralPath $Preset -Destination (Join-Path $Folder 'preset.ntlike.json') -Force
    Copy-Item -LiteralPath (Join-Path $Workspace "Constructions\$((Get-Journal $Workspace).id)\rapport.json") -Destination $Folder -Force
}
