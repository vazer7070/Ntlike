<#
.SYNOPSIS
  Essaie les mises à jour sur une vraie image : catalogue, paquets déjà présents, intégration, second passage, nettoyage laissé au poste.
  Une ligne par contrôle.
.DESCRIPTION
  Du plus court au plus long ; une partie qui échoue n'empêche pas les suivantes.
  1. Enregistre sur cet ordinateur la tâche qui nettoie le magasin de composants du poste, puis relit sa commande, son compte et ses déclencheurs.
  2. « ntlike updates list --mount » : réponses du catalogue Microsoft Update ; paquets de l'édition, de WinRE et de boot.wim comparés à ceux de DISM.
  3. Intègre les mises à jour, puis compare l'image à DISM, au kit de Microsoft Defender et au contenu de la mise à jour du programme d'installation.
  4. Intègre les mêmes une seconde fois dans l'image montée : tout doit y être déjà. NTLike relit ensuite le support construit.
  Sur deux processeurs : 30 min avec dotNet seul, 2 h avec les quatre types (estimation). 70 Go libres. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows, avec un install.wim.
.PARAMETER Updates
  Dossier de mises à jour (.msu, .cab). Vide sans -Download : seuls l'antivirus et la tâche de nettoyage sont intégrés.
.PARAMETER Download
  Types à télécharger dans ce dossier : dotNet (100 Mo), setupDynamicUpdate (20 Mo), safeOS (200 Mo), cumulative (5 Go).
.PARAMETER Defender
  Met aussi à jour Microsoft Defender dans l'image, avec le kit de Microsoft (téléchargé par NTLike).
.PARAMETER DefenderKit
  Ce kit, déjà téléchargé.
.PARAMETER Quick
  Ne fait pas relire le support construit.
.PARAMETER RunResetBase
  Exécute la tâche sur cet ordinateur : ses mises à jour ne pourront plus être désinstallées. Machine jetable seulement.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike\mises-a-jour',
    [string] $ReportDirectory,
    [string] $Updates = (Join-Path $WorkDirectory 'paquets'),
    [ValidateSet('dotNet', 'setupDynamicUpdate', 'safeOS', 'cumulative')] [string[]] $Download = @(),
    [switch] $Defender,
    [string] $DefenderKit,
    [switch] $Quick,
    [switch] $RunResetBase
)
. (Join-Path $PSScriptRoot 'Common.ps1')
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$utf8 = New-Object System.Text.UTF8Encoding $false
$mount = Join-Path $WorkDirectory 'montage'
$inner = Join-Path $WorkDirectory 'winre'
$scratch = Join-Path $WorkDirectory 'temporaire'
$workspace = Join-Path $WorkDirectory 'espace'
$secondWorkspace = Join-Path $WorkDirectory 'espace2'
$media = Join-Path $workspace 'Media'
$built = Join-Path $media 'sources\install.wim'
$edition = "install.wim #$Index"
$taskPath = '\NTLike\'
$taskName = 'ResetBase'
$taskLog = Join-Path $ReportDirectory 'ResetBase.log'
$dismLog = Join-Path $env:SystemRoot 'Logs\DISM\dism.log'
$started = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'

# État d'un paquet : nombre du magasin de composants, mot de DISM, texte du rapport de NTLike.
$stateNames = @{ 112 = 'Installed'; 101 = 'PartiallyInstalled'; 96 = 'InstallPending'; 80 = 'Superseded'; 64 = 'Staged'; 5 = 'UninstallPending' }
$stateTexts = @{ Installed = 'installé'; PartiallyInstalled = 'installé en partie'; InstallPending = 'installation en attente'; Superseded = 'remplacé'; Staged = 'présent, non installé'; UninstallPending = 'retrait en attente' }

# Ce qu'une partie laisse aux suivantes.
$script:revision = 0
$script:mounts = New-Object 'System.Collections.Generic.Stack[string]'
$script:hook = ''
$script:found = @()
$script:images = @()
$script:before = @{}
$script:ready = @()
$script:entries = @()
$script:after = @()
$script:isBuilt = $false

function Get-FreeSpace { ([IO.DriveInfo][IO.Path]::GetPathRoot([IO.Path]::GetFullPath($WorkDirectory))).AvailableFreeSpace / 1GB }

# Une partie de l'essai : une erreur y met fin, sans empêcher les suivantes.
function Invoke-Part([string] $Title, [scriptblock] $Part) {
    Write-Section ('{0} ({1:N0} Go libres)' -f $Title, (Get-FreeSpace))
    try { & $Part }
    catch {
        Add-Check "$Title : jusqu'au bout" 'ECHEC' $_.Exception.Message
        Write-Host $_.ScriptStackTrace
        Show-ErrorLine $dismLog
    }
}

# Contrôle réussi quand la liste est vide ; sinon, ses premiers éléments disent pourquoi.
function Confirm-None([string] $Name, [object[]] $Wrong, [string] $Detail) {
    $Wrong = @($Wrong | Where-Object { $_ })
    if ($Wrong.Count) { Add-Check $Name 'ECHEC' ('{0} : {1}' -f $Wrong.Count, (($Wrong | Select-Object -First 10) -join ' ; ')) }
    else { Add-Check $Name 'OK' $Detail }
}

function Compare-List([object[]] $Expected, [object[]] $Actual) {
    $Expected | Where-Object { $_ -and $Actual -notcontains $_ } | ForEach-Object { "manque $_" }
    $Actual | Where-Object { $_ -and $Expected -notcontains $_ } | ForEach-Object { "en trop $_" }
}

# Lance ntlike et rend son code, sa sortie, ses messages et sa durée, séparés.
function Invoke-Program([string[]] $Arguments) {
    Write-Host ('> ntlike {0}' -f ($Arguments -join ' '))
    $errorFile = Join-Path $scratch 'erreurs.txt'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = @(& $Program @Arguments 2> $errorFile)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $errors = "$(Get-Content -LiteralPath $errorFile -Raw -ErrorAction SilentlyContinue)".Trim()
    Write-Host ('code {0}, {1:N0} s' -f $code, $clock.Elapsed.TotalSeconds)
    if ($errors) { Write-Host $errors }
    [pscustomobject]@{ Code = $code; Text = $lines -join [Environment]::NewLine; Errors = $errors; Seconds = $clock.Elapsed.TotalSeconds }
}

function Open-Image([string] $File, [int] $ImageIndex, [string] $Path, [switch] $ReadOnly) {
    New-Item -ItemType Directory -Force -Path $Path | Out-Null
    Mount-WindowsImage -ImagePath $File -Index $ImageIndex -Path $Path -ReadOnly:$ReadOnly | Out-Null
    $script:mounts.Push($Path)
}

# Démonte la dernière image ouverte, sans rien enregistrer. Un fichier encore ouvert un instant fait échouer un premier essai.
function Close-Image {
    $path = $script:mounts.Pop()
    for ($try = 1; ; $try++) {
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        try { Dismount-WindowsImage -Path $path -Discard | Out-Null; return }
        catch {
            if ($try -eq 3) { throw }
            Write-Host "Démontage de $path, essai $try : $($_.Exception.Message)"
            Start-Sleep -Seconds 5
        }
    }
}

function Use-Image([string] $File, [int] $ImageIndex, [string] $Path, [scriptblock] $Reading) {
    Open-Image $File $ImageIndex $Path -ReadOnly
    try { & $Reading } finally { Close-Image }
}

# Copie de WinRE, prise dans l'édition montée.
function Use-Recovery([scriptblock] $RecoveryReading) {
    $copy = Join-Path $scratch 'Winre.wim'
    [IO.File]::Copy((Join-Path $mount 'Windows\System32\Recovery\Winre.wim'), $copy, $true)
    [IO.File]::SetAttributes($copy, 'Normal')
    Write-Host ('Winre.wim : {0:N0} Mo' -f ((Get-Item -LiteralPath $copy).Length / 1MB))
    try { Use-Image $copy 1 $inner $RecoveryReading } finally { Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue }
}

# Mises à jour d'une image montée, selon DISM. Un paquet ajouté hors ligne y est installé, ou à finir au premier démarrage.
function Read-Package([string] $Path) {
    Get-WindowsPackage -Path $Path | Where-Object { $_.PackageName -like 'Package_for_*' -and "$($_.PackageState)" -ne 'NotPresent' } | Sort-Object PackageName | ForEach-Object {
        [pscustomobject]@{ Name = $_.PackageName; State = "$($_.PackageState)"; Version = ($_.PackageName -split '~')[-1]; IsPresent = "$($_.PackageState)" -in 'Installed', 'InstallPending' }
    }
}

# Articles que DISM donne pour un paquet.
function Read-Article([string] $Path, [string] $Name) {
    $package = Get-WindowsPackage -Path $Path -PackageName $Name
    [regex]::Matches("$($package.SupportInformation) $($package.Description) $($package.DisplayName)", '(?i)(?:KB|help/|kbid=)(\d{6,8})') | ForEach-Object { $_.Groups[1].Value } | Select-Object -Unique
}

function Show-NewPackage([string] $Name, [string] $Path, [object[]] $Packages) {
    foreach ($package in $Packages) { Write-Host ('  nouveau dans {0} : {1} | {2} | {3}' -f $Name, $package.Name, $package.State, (@(Read-Article $Path $package.Name) -join ', ')) }
}

# La mise à jour est là si l'image a un paquet de ce nom qu'elle n'avait pas.
function Confirm-New([string] $Name, $Update, [string] $ImageName, [object[]] $Packages, [string] $Pattern) {
    if (-not $script:before.ContainsKey($ImageName)) { Add-Check $Name 'IGNORE' "paquets d'origine de $ImageName non lus"; return }
    $Update.IsThere = @($Packages | Where-Object Name -like $Pattern).Count -gt 0
    Confirm-That $Name { $Update.IsThere } "KB$($Update.Kb)"
}

# Compare les mises à jour que NTLike a lues dans une image à celles que DISM y voit, une fois montée.
function Compare-Presence([string] $Name, [string] $Path) {
    $expected = @(Read-Package $Path)
    $script:before[$Name] = @($expected | Where-Object IsPresent | ForEach-Object Name)
    if (-not @($script:images | Where-Object { $_.image -eq $Name -and -not $_.error }).Count) { Add-Check "Paquets de $Name" 'IGNORE' 'non lus par NTLike'; return }
    $read = @($script:images | Where-Object image -eq $Name | ForEach-Object { $_.updates } | Select-Object identity, kb, state | Where-Object { $_.identity -and [int]$_.state -ne 0 })
    Confirm-None "Paquets de $Name, comme DISM les donne" (Compare-List @($expected | ForEach-Object { "$($_.Name) $($_.State)" }) @($read | ForEach-Object { "$($_.identity) $($stateNames[[int]$_.state])" })) "$($expected.Count)"
    $compared = 0
    $wrong = foreach ($package in $expected) {
        $same = $read | Where-Object identity -eq $package.Name | Select-Object -First 1
        if (-not $same) { continue }
        $articles = @(Read-Article $Path $package.Name)
        $kb = "$($same.kb)"
        Write-Host ('  {0} | {1} | DISM : {2} | NTLike : {3}' -f $package.Name, $package.State, ($articles -join ', '), $kb)
        if (-not $articles.Count) { continue }
        $compared++
        if ($articles -notcontains $kb) { "$($package.Name) : KB$($articles -join ' ou KB'), et non « $kb »" }
    }
    if ($compared) { Confirm-None "Articles de $Name, comme DISM les donne" $wrong "$compared paquet(s)" } else { Add-Check "Articles de $Name" 'IGNORE' 'DISM n''en donne aucun' }
}

# Version d'un programme ; $null pour un fichier absent, ou qui n'en porte pas.
function Read-Version([string] $File) {
    if (-not (Test-Path -LiteralPath $File)) { return }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($File)
    if ($info.FileMajorPart + $info.FileMinorPart + $info.FileBuildPart + $info.FilePrivatePart) { New-Object Version $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart }
}

function Test-SameFile([string] $First, [string] $Second) { (Test-Path -LiteralPath $Second) -and (Get-FileHash -LiteralPath $First).Hash -eq (Get-FileHash -LiteralPath $Second).Hash }

function Expand-Cabinet([string] $File, [string] $Folder, [string] $Filter = '*') {
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    & (Join-Path $env:SystemRoot 'System32\expand.exe') $File "-F:$Filter" $Folder | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "expand.exe $File : code $LASTEXITCODE" }
}

# Nom et version du paquet qu'un .cab contient, d'après son manifeste ; un .msu récent ne s'ouvre pas ainsi.
function Read-Identity([string] $Cabinet) {
    $folder = Join-Path $scratch 'manifeste'
    Expand-Cabinet $Cabinet $folder 'update.mum'
    $manifest = New-Object Xml.XmlDocument
    $manifest.Load((Get-ChildItem -LiteralPath $folder -File | Select-Object -First 1).FullName)
    $identity = $manifest.DocumentElement.ChildNodes | Where-Object LocalName -eq 'assemblyIdentity' | Select-Object -First 1
    '{0}~{1}~{2}~{3}~{4}' -f $identity.name, $identity.publicKeyToken, $identity.processorArchitecture, ($identity.language -replace '^neutral$'), $identity.version
}

# Programme d'installation : le support doit avoir chaque fichier du paquet, ou une version plus récente.
function Compare-SetupFile([string] $File) {
    $folder = Join-Path $scratch 'installation'
    Expand-Cabinet $File $folder
    $given = @(Get-ChildItem -LiteralPath $folder -Recurse -File)
    $same = 0
    $wrong = @(foreach ($item in $given) {
        $name = $item.FullName.Substring($folder.Length + 1)
        $target = Join-Path $media (Join-Path 'sources' $name)
        if (Test-SameFile $item.FullName $target) { $same++; continue }
        $offered = Read-Version $item.FullName
        $present = Read-Version $target
        if ($offered -and $present -and $present -ge $offered) { continue }
        "$name : $(if (-not (Test-Path -LiteralPath $target)) { 'absent' } elseif ($present) { "$present au lieu de $offered" } else { 'autre contenu' })"
    })
    if (-not $same) { $wrong += 'aucun fichier du paquet dans le support' }
    Confirm-None 'Programme d''installation du support à jour' $wrong "$same fichier(s) du paquet sur $($given.Count), le reste plus récent"
}

# Antivirus : les fichiers du kit doivent être dans l'image, et la nouvelle plateforme avoir aussi ceux que le kit ne contient pas.
function Compare-Defender {
    $kit = $DefenderKit
    if (-not $kit) { $kit = (Get-ChildItem -LiteralPath (Join-Path $workspace 'Updates\Defender') -File -Filter '*.zip' | Select-Object -First 1).FullName }
    if ([IO.Path]::GetExtension($kit) -eq '.zip') {
        $unzipped = Join-Path $scratch 'kit-zip'
        Expand-Archive -LiteralPath $kit -DestinationPath $unzipped -Force
        $kit = (Get-ChildItem -LiteralPath $unzipped -Recurse -File -Filter 'defender-dism*.cab' | Select-Object -First 1).FullName
    }
    $folder = Join-Path $scratch 'kit'
    Expand-Cabinet $kit $folder
    Get-ChildItem -LiteralPath $folder -Recurse -File | Group-Object DirectoryName | ForEach-Object { '  kit : {0}, {1} fichier(s)' -f $_.Name.Substring($folder.Length), $_.Count } | Write-Host
    $data = Join-Path $mount 'ProgramData\Microsoft\Windows Defender'
    $inbox = Join-Path $mount 'Program Files\Windows Defender'
    $definitions = Join-Path $folder 'Definition Updates\Updates'
    $given = @(Get-ChildItem -LiteralPath $definitions -Recurse -File | Where-Object Name -ne 'MpSigStub.exe')
    foreach ($platform in Get-ChildItem -LiteralPath (Join-Path $folder 'Platform') -Directory) {
        $offered = Read-Version (Join-Path $platform.FullName 'MsMpEng.exe')
        $current = Read-Version (Join-Path $inbox 'MsMpEng.exe')
        if ($offered -le $current) { Add-Check 'Microsoft Defender : plateforme' 'IGNORE' "$current dans l'image, $offered dans le kit"; continue }
        $given += @(Get-ChildItem -LiteralPath $platform.FullName -Recurse -File)
        $missing = Get-ChildItem -LiteralPath $inbox -Recurse -File -Force | Where-Object Extension -in '.exe', '.dll', '.mui' | ForEach-Object { $_.FullName.Substring($inbox.Length + 1) } |
            Where-Object { -not (Test-Path -LiteralPath (Join-Path $data (Join-Path "Platform\$($platform.Name)" $_))) }
        Confirm-None 'Microsoft Defender : plateforme entière' $missing "$offered, après $current"
    }
    $wrong = $given | Where-Object { -not (Test-SameFile $_.FullName (Join-Path $data $_.FullName.Substring($folder.Length + 1))) } | ForEach-Object Name
    Confirm-None 'Microsoft Defender : fichiers du kit dans l''image' $wrong ('{0} fichiers ; moteur {1}, définitions {2}' -f $given.Count, (Read-Version (Join-Path $definitions 'mpengine.dll')), (Read-Version (Join-Path $definitions 'mpavdlta.vdm')))
}

# Fichier qu'un script exporté porte en base64.
function Read-Embedded([string] $Script, [string] $Name) {
    $match = [regex]::Match($Script, [regex]::Escape($Name) + "' -Base64 @'\s+([A-Za-z0-9+/=\s]+?)\s+'@")
    if (-not $match.Success) { throw "$Name absent du script exporté" }
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($match.Groups[1].Value))
}

# Extrait de PostSetup.ps1 qui enregistre la tâche de nettoyage.
function Read-Hook([string] $Script) {
    foreach ($match in [regex]::Matches($Script, "FromBase64String\('([A-Za-z0-9+/=]{200,})'\)")) {
        $text = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($match.Groups[1].Value))
        if ($text.Contains("-TaskName '$taskName'")) { return $text }
    }
}

# Ce que le catalogue répond aux recherches restées sans suite. Une page que NTLike n'a pas comprise est affichée en base64 : « base64 -d | gunzip ».
function Show-Catalog([string[]] $Kinds, [string] $System, [string] $Errors) {
    $titles = @{ cumulative = 'Cumulative Update'; dotNet = 'Cumulative Update for .NET Framework'; safeOS = 'Safe OS Dynamic Update'; setupDynamicUpdate = 'Setup Dynamic Update' }
    foreach ($kind in $Kinds) { $null = Invoke-Logged $Program @('updates', 'search', "$($titles[$kind]) for $($System -replace '(\S+) (\S+)$', 'version $1 for $2')") }
    $address = [regex]::Match($Errors, 'https://\S+').Value
    if (-not $address) { return }
    $page = Join-Path $scratch 'catalogue.html'
    Write-Host "$address : $(& curl.exe --silent --location --max-time 60 --output $page --write-out '%{http_code}' $address)"
    if (-not (Test-Path -LiteralPath $page)) { return }
    $bytes = [IO.File]::ReadAllBytes($page)
    $stream = New-Object IO.MemoryStream
    $zip = New-Object IO.Compression.GZipStream $stream, ([IO.Compression.CompressionMode]::Compress)
    $zip.Write($bytes, 0, $bytes.Length)
    $zip.Dispose()
    Write-Host "##CATALOGUE`n$([Convert]::ToBase64String($stream.ToArray(), 'InsertLineBreaks'))`n##FIN"
}

# Dernières erreurs que DISM ou le magasin de composants ont écrites depuis le début de l'essai.
function Show-ErrorLine([string] $File) {
    if (-not (Test-Path -LiteralPath $File)) { return }
    Write-Host "--- $File (erreurs et avertissements)"
    Get-Content -LiteralPath $File -Tail 20000 | Where-Object { $_ -match '^(\S+ \S+), (Error|Warning)\s' -and $Matches[1] -ge $started } | Select-Object -Last 60 | Write-Host
}

# Fin des journaux d'une construction, après un échec.
function Show-Log([string] $Directory) {
    foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $Directory 'Logs') -File -Filter 'ntlike-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1)) {
        Write-Host "--- $($file.FullName)"
        Get-Content -LiteralPath $file.FullName -Tail 60 -Encoding UTF8 | Write-Host
    }
    foreach ($log in (Join-Path $Directory 'Logs\dism.log'), (Join-Path $env:SystemRoot 'Logs\CBS\CBS.log')) { Show-ErrorLine $log }
}

function Save-Preset([string] $Name, $PresetUpdates, [bool] $WithRecovery) {
    $content = [ordered]@{
        schemaVersion = 1; name = $Name; updates = $PresetUpdates
        bootImage = [ordered]@{ serviceWinRE = $WithRecovery }
        output = [ordered]@{ rebuildImage = $false; createIso = $false }
    }
    $path = Join-Path $ReportDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($path, ($content | ConvertTo-Json -Depth 8), $utf8)
    $path
}

# Construit, montre les étapes longues ou en échec, et rend les lignes « mises à jour » du rapport.
function Invoke-Build([string] $Name, $PresetUpdates, [bool] $WithRecovery, [string[]] $Source, [string] $Workspace) {
    $preset = Save-Preset $Name $PresetUpdates $WithRecovery
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $code = Invoke-Logged $Program (@('build', $preset) + $Source + @('--index', "$Index", '--workspace', $Workspace, '--yes', '--verbose', '--continue-on-error')) -LogFile (Join-Path $ReportDirectory 'mises-a-jour-construction.txt')
    Add-Check $Name $(if ($code -eq 0) { 'OK' } else { 'ECHEC' }) ('code {0}, {1:N0} min' -f $code, $clock.Elapsed.TotalMinutes)
    if ($code -ne 0) { Show-Log $Workspace }
    $script:isBuilt = $code -in 0, 7
    $file = Get-ChildItem -LiteralPath (Join-Path $Workspace 'Constructions') -Recurse -File -Filter 'rapport.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $file) { throw "pas de rapport dans $Workspace\Constructions" }
    Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $ReportDirectory "$Name.rapport.json") -Force
    $report = [IO.File]::ReadAllText($file.FullName, $utf8) | ConvertFrom-Json
    foreach ($step in $report.steps | Select-Object number, title, image, state, seconds, error, warnings) {
        if ($step.seconds -ge 20 -or $step.state -ne 'succeeded') { Write-Host ('  étape {0} | {1} | {2:N0} s | {3} | {4} {5} {6}' -f $step.number, $step.state, $step.seconds, $step.image, $step.title, $step.error, ($step.warnings -join ' ; ')) }
    }
    $lines = @($report.sections | Where-Object id -eq 'updates' | ForEach-Object { $_.entries } | Select-Object image, status, name, detail)
    foreach ($line in $lines) { Write-Host ('  {0} | {1} | {2} | {3}' -f $line.image, $line.status, $line.name, ("$($line.detail)" -replace '\s*\n\s*', ' ; ')) }
    $lines
}

New-Item -ItemType Directory -Force -Path $ReportDirectory, $Updates, $scratch | Out-Null
foreach ($item in $workspace, $secondWorkspace) { if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item -Recurse -Force } }
$temporary = $env:TEMP, $env:TMP
try {
    if (-not (Test-Path -LiteralPath $Image)) { throw "Image introuvable : $Image" }

    Invoke-Part 'Tâche de nettoyage du poste' {
        $export = Join-Path $scratch 'nettoyage.ps1'
        $answer = Invoke-Program @('export-script', (Save-Preset 'Nettoyage' ([ordered]@{ resetBaseAtFirstStart = $true }) $false), '--source', $Image, '--index', "$Index", '--no-source-info', '--workspace', $workspace, '--output', $export)
        if ($answer.Code -ne 0) { throw "export-script : code $($answer.Code)" }
        $script:hook = Read-Hook (Read-Embedded ([IO.File]::ReadAllText($export)) 'PostSetup.ps1')
        if (-not $script:hook) { throw 'tâche absente de PostSetup.ps1' }
        $file = Join-Path $scratch 'tache.ps1'
        [IO.File]::WriteAllText($file, "`$NtlikeLogDir = '$ReportDirectory'`r`n" + $script:hook, (New-Object System.Text.UTF8Encoding $true))
        Confirm-Equal 'Enregistrement par Windows PowerShell 5.1' 0 (Invoke-Logged (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $file))
        $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName
        $action = @($task.Actions)[0]
        $command = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String(($action.Arguments -split '-EncodedCommand ')[-1]))
        $tokens = $null
        $problems = $null
        $null = [Management.Automation.Language.Parser]::ParseInput($command, [ref] $tokens, [ref] $problems)
        Confirm-That 'Programme de la tâche' { $action.Execute -like '*\WindowsPowerShell\v1.0\powershell.exe' -and (Test-Path -LiteralPath $action.Execute) } $action.Execute
        Confirm-That 'Commande de la tâche' { $problems.Count -eq 0 -and $command.Contains('/StartComponentCleanup /ResetBase') -and $command.Contains($taskLog) } "$($action.Arguments.Length) caractères"
        $account = "$($task.Principal.UserId)"
        if ($account -notlike 'S-1-*') { $account = (New-Object Security.Principal.NTAccount $account).Translate([Security.Principal.SecurityIdentifier]).Value }
        Confirm-Equal 'Compte de la tâche' 'S-1-5-18' $account
        Confirm-Equal 'Déclencheurs de la tâche' 'MSFT_TaskBootTrigger PT15M, MSFT_TaskLogonTrigger PT10M' (@($task.Triggers | ForEach-Object { '{0} {1}' -f $_.CimClass.CimClassName, $_.Delay } | Sort-Object) -join ', ')
    }

    Invoke-Part 'Catalogue, et mises à jour déjà dans l''image' {
        $arguments = @('updates', 'list', $Image, '--index', "$Index", '--json')
        $answer = Invoke-Program ($arguments + '--mount')
        Add-Check 'Lecture de l''image et du catalogue' $(if ($answer.Code -eq 0) { 'OK' } else { 'ECHEC' }) "code $($answer.Code)"
        if ($answer.Code -notin 0, 8) {
            Show-ErrorLine $dismLog

            # Les images se montent dans le dossier temporaire, dont le chemin est court sur certains ordinateurs (RUNNER~1) : dit si c'est lui.
            $env:TEMP = $env:TMP = $scratch
            $answer = Invoke-Program ($arguments + '--mount')
            if ($answer.Code -in 0, 8) { Write-Host "La lecture réussit avec TEMP=$scratch." }
            else { $answer = Invoke-Program $arguments }
            if ($answer.Code -notin 0, 8) { throw "aucune réponse : code $($answer.Code)" }
        }
        [IO.File]::WriteAllText((Join-Path $ReportDirectory 'mises-a-jour-lues.json'), $answer.Text, $utf8)
        $list = $answer.Text | ConvertFrom-Json | Select-Object windows, updates, installed
        $script:found = @($list.updates | Select-Object kind, state, id, kb, title, date, size, error)
        $script:images = @($list.installed | Where-Object { $_ } | Select-Object image, updates, error, revision)
        $unread = @(foreach ($kind in 'cumulative', 'dotNet', 'safeOS', 'setupDynamicUpdate') {
            $update = $script:found | Where-Object kind -eq $kind
            if ($update -and $update.id -and $update.kb -and $update.state -in 'missing', 'included') { Add-Check "Catalogue : $kind" 'OK' ('{0}, {1}, {2:N0} Mo, {3}' -f $update.title, $update.date, ($update.size / 1MB), $update.state) }
            else { Add-Check "Catalogue : $kind" 'ECHEC' $(if ($update) { "$($update.state) $($update.title) $($update.error)" } else { 'pas de réponse' }); $kind }
        })
        if ($unread.Count) { Show-Catalog $unread $list.windows $answer.Errors }
        Confirm-Equal 'Images lues' "$edition, WinRE, boot.wim #2" (@($script:images | ForEach-Object image) -join ', ')
        Confirm-None 'Magasins de composants lus' @($script:images | Where-Object error | ForEach-Object { '{0} : {1}' -f $_.image, $_.error })
        Confirm-None 'NTLike a démonté ses images' @(Get-WindowsImage -Mounted | ForEach-Object { "$($_.Path) $($_.MountStatus)" })
    }

    Invoke-Part 'Les mêmes images selon DISM' {
        $letter = (Mount-DiskImage -ImagePath $Image -PassThru | Get-Volume).DriveLetter
        try {
            $source = "${letter}:\sources\install.wim"
            $script:revision = [int](Get-WindowsImage -ImagePath $source -Index $Index).SPBuild
            if ($script:images.Count) { Confirm-Equal 'Révision de l''image' $script:revision ($script:images | Where-Object image -eq $edition | ForEach-Object revision) }
            Use-Image $source $Index $mount {
                Compare-Presence $edition $mount
                Use-Recovery { Compare-Presence 'WinRE' $inner }
            }
            Use-Image "${letter}:\sources\boot.wim" 2 $mount { Compare-Presence 'boot.wim #2' $mount }
        }
        finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
    }

    foreach ($kind in $Download) {
        Invoke-Part "Téléchargement : $kind" {
            $update = $script:found | Where-Object { $_.kind -eq $kind -and $_.id }
            if (-not $update) { Add-Check "Téléchargement : $kind" 'IGNORE' 'introuvable dans le catalogue'; return }
            if ($update.state -eq 'included') { Add-Check "Téléchargement : $kind" 'IGNORE' "KB$($update.kb) déjà dans l'image"; return }
            $answer = Invoke-Program @('updates', 'get', $update.id, '--output', (Join-Path $Updates $kind), '--json')
            if ($answer.Code -ne 0) { throw "code $($answer.Code)" }
            $got = ($answer.Text | ConvertFrom-Json).updates | Select-Object kind, kb, files -First 1
            $downloaded = @($got.files | Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-Item -LiteralPath $_ })
            foreach ($file in $downloaded) { Write-Host ('  {0:N1} Mo {1}' -f ($file.Length / 1MB), $file.FullName) }

            # Un point de contrôle accompagne la mise à jour cumulative : ni la demande, ni le rapport ne donnent son numéro.
            $main = $downloaded | Where-Object Name -match "kb$($update.kb)" | Select-Object -First 1
            $isRight = $main -and $got.kind -eq $kind -and $got.kb -eq $update.kb
            Add-Check "Téléchargement : $kind" $(if ($isRight) { 'OK' } else { 'ECHEC' }) ('{0} KB{1}, {2} fichier(s), {3:N0} s' -f $got.kind, $got.kb, $downloaded.Count, $answer.Seconds)
            if ($isRight) { $script:ready += [pscustomobject]@{ Kind = $kind; Kb = "$($update.kb)"; Title = $update.title; File = $main.FullName; IsThere = $false } }
        }
    }

    # .NET Framework et le programme d'installation ne concernent pas WinRE : il n'est ouvert que pour les autres.
    $files = @(Get-ChildItem -LiteralPath $Updates -Recurse -File | Where-Object Extension -in '.msu', '.cab')
    $withRecovery = @($files | Where-Object FullName -notmatch '[\\/](dotNet|setupDynamicUpdate)[\\/]').Count -gt 0
    Invoke-Part 'Intégration' {
        $wanted = [ordered]@{ resetBaseAtFirstStart = $true }
        if ($files.Count) { $wanted.packages = @([ordered]@{ path = $Updates; recurse = $true; targets = $(if ($withRecovery) { 'install, winRE' } else { 'install' }) }) }
        if ($Defender -or $DefenderKit) { $wanted.defender = [ordered]@{ inImage = $true } }
        if ($DefenderKit) { $wanted.defender.kit = $DefenderKit }
        $script:entries = @(Invoke-Build 'Construction' $wanted $withRecovery @('--source', $Image) $workspace)
        Confirm-None 'Aucune mise à jour refusée ni manquante' @($script:entries | Where-Object status -in 'refused', 'notFound', 'failed', 'notRun' | ForEach-Object { '{0}, {1} : {2}' -f $_.image, $_.name, $_.detail })
        if ($script:ready.Count) { Confirm-None 'Le rapport donne chaque mise à jour comme ajoutée' @($script:ready | Where-Object { $kb = $_.Kb; -not @($script:entries | Where-Object { $_.status -eq 'added' -and $_.name -like "KB$kb*" }).Count } | ForEach-Object { "KB$($_.Kb)" }) }
    }

    if ($script:isBuilt) {
        Invoke-Part 'Image construite, selon DISM' {
            Open-Image $built $Index $mount
            $script:after = @(Read-Package $mount)
            $new = @($script:after | Where-Object { $_.IsPresent -and @($script:before[$edition]) -notcontains $_.Name })
            Show-NewPackage $edition $mount $new
            $script:newInRecovery = @()
            if ($withRecovery) {
                Use-Recovery {
                    $script:newInRecovery = @(Read-Package $inner | Where-Object { $_.IsPresent -and @($script:before['WinRE']) -notcontains $_.Name })
                    Show-NewPackage 'WinRE' $inner $script:newInRecovery
                }
            }
            foreach ($update in $script:ready) {
                try {
                    switch ($update.Kind) {
                        'dotNet' { Confirm-New '.NET Framework à jour' $update $edition $new 'Package_for_DotNetRollup*' }
                        'safeOS' { Confirm-New 'WinRE : mise à jour Safe OS' $update 'WinRE' $script:newInRecovery (Read-Identity $update.File) }
                        'setupDynamicUpdate' { Compare-SetupFile $update.File }
                        'cumulative' {
                            $revision = if ($update.Title -match '\(\d+\.(\d+)\)') { $Matches[1] } else { '*' }
                            Confirm-New "Mise à jour cumulative dans l'image, révision $revision" $update $edition $new "Package_for_RollupFix~*.$revision.*"
                            $kernel = Read-Version (Join-Path $mount 'Windows\System32\ntoskrnl.exe')
                            if ($script:revision) { Confirm-That 'Noyau remplacé' { $kernel.Revision -gt $script:revision } "$kernel ; DISM : $($script:revision), puis $((Get-WindowsImage -ImagePath $built -Index $Index).SPBuild)" }

                            # Le plan annonce que la partie cumulative ne va pas dans WinRE, qui doit tenir dans sa partition.
                            if ($script:before.ContainsKey('WinRE')) { Confirm-That 'WinRE : pile de maintenance seule' { @($script:newInRecovery | Where-Object Name -like 'Package_for_ServicingStack*').Count -gt 0 -and -not @($script:newInRecovery | Where-Object Name -like 'Package_for_RollupFix*').Count } }
                        }
                    }
                }
                catch { Add-Check "Contrôle de KB$($update.Kb)" 'ECHEC' $_.Exception.Message }
            }
            Confirm-Equal 'État du magasin de composants' 'Healthy' (Repair-WindowsImage -Path $mount -CheckHealth).ImageHealthState
            if ($files.Count) {
                $content = $script:entries | Where-Object { $_.name -eq "Contenu de l'image" -and $_.image -like 'install.wim*' } | Select-Object -Last 1
                $shown = @("$($content | ForEach-Object detail)" -split '\r?\n' | ForEach-Object { if ($_ -match '(\d+(?:\.\d+){3}), (.+)$') { "$($Matches[1]) $($Matches[2])" } })
                Confirm-None 'Le rapport donne le contenu de l''image' (Compare-List @($script:after | ForEach-Object { "$($_.Version) $($stateTexts[$_.State])" }) $shown) "$($shown.Count) paquet(s)"
            }
            Confirm-That 'Tâche de nettoyage dans l''image' { [bool]$script:hook -and (Read-Hook ([IO.File]::ReadAllText((Join-Path $mount 'Windows\Setup\NTLike\Scripts\PostSetup.ps1')))) -eq $script:hook } 'celle essayée sur cet ordinateur'
            if (@($script:entries | Where-Object { $_.name -eq 'Microsoft Defender' -and $_.status -eq 'added' }).Count) { Compare-Defender }
        }

        Invoke-Part 'Second passage' {
            try {
                # La cumulative de Windows 11 24H2 ne s'ouvre pas sans DISM : NTLike ajoute de nouveau sa pile de maintenance à WinRE. L'édition seule est jugée.
                $there = @($script:ready | Where-Object IsThere)
                $again = @($there | ForEach-Object { [ordered]@{ path = Join-Path $Updates $_.Kind; recurse = $true; targets = $(if ($_.Kind -eq 'safeOS') { 'winRE' } else { 'install' }) } })
                if (-not $again.Count) { Add-Check 'Second passage' 'IGNORE' 'aucune mise à jour intégrée'; return }
                if (-not $script:mounts.Count) { throw 'l''image construite n''est pas montée' }
                $lines = @(Invoke-Build 'Second passage' ([ordered]@{ packages = $again }) (@($again | Where-Object { $_.targets -eq 'winRE' }).Count -gt 0) @('--source', $built, '--mounted', $mount) $secondWorkspace)
                Confirm-None 'Rien n''est ajouté une seconde fois' @($lines | Where-Object status -ne 'info' | ForEach-Object { '{0} ({1})' -f $_.name, $_.status })
                Confirm-None 'Chaque mise à jour est « déjà présente »' @($there | Where-Object { $kb = $_.Kb; -not @($lines | Where-Object { $_.name -like "KB$kb*" -and $_.detail -like 'Déjà présent*' }).Count } | ForEach-Object { "KB$($_.Kb)" })
                Confirm-None 'Paquets inchangés selon DISM' (Compare-List @($script:after | ForEach-Object { "$($_.Name) $($_.State)" }) @(Read-Package $mount | ForEach-Object { "$($_.Name) $($_.State)" }))
            }
            finally {
                while ($script:mounts.Count) { Close-Image }
                Remove-Item -LiteralPath $secondWorkspace -Recurse -Force -ErrorAction SilentlyContinue
            }
        }

        if (-not $Quick -and @($script:ready | Where-Object IsThere).Count) {
            Invoke-Part 'Support construit, relu par NTLike' {
                $answer = Invoke-Program @('updates', 'list', $media, '--index', "$Index", '--mount', '--json')
                if ($answer.Code -notin 0, 8) { throw "code $($answer.Code)" }
                $list = @(($answer.Text | ConvertFrom-Json).updates | Select-Object kind, state)

                # Rien, dans un support, ne nomme la mise à jour de son programme d'installation : elle reste proposée.
                foreach ($update in $script:ready | Where-Object IsThere) { Confirm-Equal "Déjà dans le support : $($update.Kind)" 'included' ($list | Where-Object kind -eq $update.Kind | ForEach-Object state) }
            }
        }
    }

    if ($RunResetBase) {
        Invoke-Part 'Nettoyage lancé par la tâche' {
            # Avec un redémarrage en attente, la tâche l'écrit et reste enregistrée.
            $isPending = Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending'
            Start-ScheduledTask -TaskPath $taskPath -TaskName $taskName
            $clock = [Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Seconds 5
                $task = Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue
                $isRunning = "$($task | ForEach-Object State)" -in 'Queued', 'Running'
                $minutes = $clock.Elapsed.TotalMinutes

                # Le journal est lu une fois la commande finie : ouvert ici, il pourrait lui être refusé en écriture.
                $text = if ($isRunning -and $minutes -lt 20) { '' } else { "$(Get-Content -LiteralPath $taskLog -Raw -Encoding UTF8 -ErrorAction SilentlyContinue)".Trim() }
            } while (($isRunning -and $minutes -lt 20) -or ($task -and -not $text -and $minutes -lt 2))
            Write-Host $text
            $detail = '{0:N0} min, tâche : {1}' -f $clock.Elapsed.TotalMinutes, $(if ($task) { "$($task.State)" } else { 'supprimée' })
            if ($isPending) { Confirm-That 'Nettoyage remis au prochain démarrage' { [bool]$task -and $text -like '*Redémarrage en attente*' } $detail }
            else { Confirm-That 'Nettoyage mené au bout, tâche supprimée' { $text -like '*Terminé.*' -and -not $task } $detail }
        }
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    $env:TEMP, $env:TMP = $temporary
    while ($script:mounts.Count) { try { Close-Image } catch { Add-Check 'Démontage' 'ECHEC' $_.Exception.Message } }
    if (Get-ScheduledTask -TaskPath $taskPath -TaskName $taskName -ErrorAction SilentlyContinue) { Unregister-ScheduledTask -TaskPath $taskPath -TaskName $taskName -Confirm:$false }
    Remove-Item -LiteralPath $scratch -Recurse -Force -ErrorAction SilentlyContinue
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'mises-a-jour'))
