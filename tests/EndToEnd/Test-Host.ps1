<#
.SYNOPSIS
  « ntlike host » sur cet ordinateur et, avec -Image, sur un Windows éteint : comparer, corriger, refaire les retraits, réparer, mettre à jour,
  langues et édition. Chaque effet est relu sans NTLike.
.DESCRIPTION
  1. Pose un dossier, un service et une tâche ; un preset les retire et écrit deux valeurs de registre. « host check » doit trouver exactement
     ces différences, « host apply » puis le script exporté les corriger.
  2. « host keep » : après une fausse mise à jour, la tâche retire ce qui est revenu, et rien d'autre ; sans mise à jour, elle ne fait rien.
  3. Vérifications, historique, édition et contenu : comparés avec l'agent Windows Update, DISM, WMI et le registre.
  4. Une fonctionnalité, une application et la langue par défaut changées ; sauf l'application, tout est ensuite remis.
  5. Vrais dégâts, puis leur réparation : services de Windows Update désactivés, son cache marqué, récupération désactivée. Ce qui dépend de
     Windows Update vient ensuite : une petite mise à jour installée, une langue ajoutée puis retirée.
  6. Avec -Image : une édition est appliquée sur un disque virtuel ; magasin de composants vérifié, comparaison, correction, démarrage réécrit,
     preset repris d'après l'image, sans la démarrer ; puis contrôle du support pour une mise à niveau (rien n'est installé).
  7. Avec -Full : un programme de Windows est remplacé ; SFC le trouve et le répare, et le magasin de composants est analysé. Les fichiers du Windows
     éteint sont vérifiés aussi.
  Trois quarts d'heure ; vingt minutes de plus et 30 Go avec -Image ; vingt-cinq de plus avec -Full. Ordinateur jetable, console administrateur. Ce que
  Windows refuse aussi sans NTLike est marqué « ignoré », comme la tâche qui attend plus de dix minutes la fin d'une maintenance de Windows et
  l'agent Windows Update qui ne répond pas dans ce délai. Code de sortie : 0, ou 1 après un échec.
.PARAMETER Program
  ntlike.exe publié.
.PARAMETER Image
  ISO de Windows : chemin, ou adresse https, téléchargée pendant les parties qui s'en passent.
.PARAMETER Index
  Édition appliquée sur le disque virtuel.
.PARAMETER Full
  Analyse aussi le magasin de composants et les fichiers système.
.EXAMPLE
  .\Test-Host.ps1 -Program D:\NTLike\ntlike.exe -WorkDirectory D:\essai -Image D:\ISO\Win11.iso -Full
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [string] $WorkDirectory = 'D:\ntlike\installe',
    [string] $ReportDirectory,
    [string] $Image,
    [int] $Index = 1,
    [switch] $Full
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
Assert-Program
$address = $download = $null
if ($Image -match '^https?://') { $address = $Image; $Image = Join-Path $WorkDirectory 'image.iso' }
elseif ($Image -and -not (Test-Path -LiteralPath $Image)) { throw "Fichier introuvable : $Image" }
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$space = Join-Path $WorkDirectory 'espace'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory, $space | Out-Null
$machine = [Microsoft.Win32.Registry]::LocalMachine
$user = [Microsoft.Win32.Registry]::CurrentUser
$version = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$services = 'SYSTEM\CurrentControlSet\Services'
$international = 'Control Panel\International'
$system32 = Join-Path $env:SystemRoot 'System32'
$disk = Join-Path $WorkDirectory 'installe.vhdx'
$computer = $preset = $offline = $app = $offCapability = $offFeature = $stopped = $media = $features = $null

# --- NTLike et Windows PowerShell ---

function Confirm-Host([string] $Title, [string[]] $Arguments, [int[]] $Expected = 0) { Confirm-Program $Title (@('host') + $Arguments + @('--workspace', $space)) $Expected }

# Comme Confirm-Program, avec Windows PowerShell 5.1, que les modules hérités de PowerShell 7 empêcheraient de trouver les siens. Sans titre,
# aucun contrôle : la réponse seule.
function Confirm-PowerShell([string] $Title, [string[]] $Arguments, [int[]] $Expected = 0) {
    $Program = Join-Path $system32 'WindowsPowerShell\v1.0\powershell.exe'
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    $all = @('-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass') + $Arguments
    try { if ($Title) { Confirm-Program $Title $all $Expected } else { Invoke-Program $all } }
    finally { $env:PSModulePath = $modules }
}

# Nombre que rend une commande de Windows PowerShell ; rien, et un contrôle ignoré, quand Windows ne le donne pas.
function Get-Count([string] $Title, [string] $Command) {
    $read = Confirm-PowerShell '' @('-Command', $Command)
    if ($read.Code -eq 0 -and $read.Text.Trim() -match '^\d+$') { return [int] $read.Text.Trim() }
    Add-Check $Title 'IGNORE' "Windows ne répond pas : code $($read.Code) $($read.Errors) $($read.Text)".Trim()
}

# Réponse JSON de ntlike, élément par élément.
function Read-Answer($Run) {
    $answer = $Run.Text | ConvertFrom-Json
    $answer | ForEach-Object { $_ }
}

function Get-Difference($Run) { Get-JsonValue (Read-Answer $Run) 'differences' | ForEach-Object { '{0}/{1} {2}' -f $_.section, $_.kind, $_.name } }

# Les mêmes éléments des deux côtés, quel que soit leur ordre : rien de moins, rien de plus.
function Confirm-Same([string] $Title, $Expected, $Actual) {
    Confirm-Equal $Title ((@($Expected) | Where-Object { $_ } | Sort-Object) -join ' ; ') ((@($Actual) | Where-Object { $_ } | Sort-Object) -join ' ; ')
}

# Ce qui n'est que d'un côté, avec les signes de Compare-Object, qui refuse une liste vide selon la version de PowerShell.
function Compare-List($Expected, $Read) {
    $only = @($Expected | Where-Object { $null -ne $_ -and $Read -notcontains $_ } | ForEach-Object { "<= $_" }) + @($Read | Where-Object { $null -ne $_ -and $Expected -notcontains $_ } | ForEach-Object { "=> $_" })
    if (-not $only -and @($Expected).Count -ne @($Read).Count) { $only = @("$(@($Expected).Count) d'un côté, $(@($Read).Count) de l'autre") }
    $only
}

# Services et tâches d'un Windows éteint, nommés comme le preset qui les retirerait.
function Get-RemovableList([string] $Root) {
    $tasks = "${Root}Windows\System32\Tasks"
    @(Get-ServiceList $Root | ForEach-Object { "services.remove $($_.Name)" }) +
        @(Get-ChildItem -LiteralPath $tasks -Recurse -File -Force | ForEach-Object { 'components.removeTasks ' + $_.FullName.Substring($tasks.Length) })
}

# Écrit un preset de l'essai et rend son fichier.
function Write-Preset([string] $PresetName, [hashtable] $Content) {
    $file = Join-Path $WorkDirectory "$PresetName.ntlike.json"
    [IO.File]::WriteAllText($file, (ConvertTo-Json -InputObject (@{ schemaVersion = 1; name = "Essai $PresetName" } + $Content) -Depth 8), $Utf8)
    $file
}

# Corrige cet ordinateur, ou le disque virtuel, et montre ce que la construction a fait.
function Confirm-Apply([string] $Title, [string[]] $Arguments, [int[]] $Expected = @(0, 11)) {
    $run = Confirm-Host $Title ($Arguments + @('--yes')) $Expected
    Show-Build $space ($Expected -notcontains $run.Code)
}

# --- Éléments d'essai : un dossier, un service et une tâche à retirer ---

$folder = Join-Path $env:SystemDrive 'ntlike-essai-a-retirer'
$key = 'SOFTWARE\NTLikeEssai'
$service = $null
$number = 0

function Add-TestItem {
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [IO.File]::WriteAllText((Join-Path $folder 'fichier.txt'), 'essai')
    # Un service supprimé garde son nom pris tant qu'un programme le tient ouvert, et le planificateur peut garder en mémoire le dossier d'une
    # tâche : d'autres noms à chaque fois.
    $script:number++
    $script:service = "NtlikeEssai$number"
    New-Service -Name $service -BinaryPathName "$system32\svchost.exe -k NtlikeEssai" -StartupType Manual | Out-Null
    Register-ScheduledTask -TaskPath "\$service\" -TaskName 'ARetirer' -Action (New-ScheduledTaskAction -Execute 'cmd.exe' -Argument '/c exit 0') -Force | Out-Null
}

# Ceux qui sont encore là. Le service est jugé sur sa clé : le gestionnaire de services peut le garder en mémoire jusqu'au redémarrage.
function Get-TestItem {
    if (Test-Path -LiteralPath $folder) { 'dossier' }
    Get-RegistryKeyName $machine $services | Where-Object { $_ -like 'NtlikeEssai*' } | Sort-Object
    Get-ScheduledTask -TaskName 'ARetirer' -ErrorAction SilentlyContinue | ForEach-Object { 'tâche' }
}

function Clear-TestItem {
    # Une tâche que Windows n'arrive pas à lire, ailleurs, n'arrête pas ce retrait.
    Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object TaskPath -like '\NtlikeEssai*' | Unregister-ScheduledTask -Confirm:$false
    foreach ($name in @(Get-RegistryKeyName $machine $services | Where-Object { $_ -like 'NtlikeEssai*' })) {
        $null = & "$system32\sc.exe" delete $name
        $machine.DeleteSubKeyTree("$services\$name", $false)
    }
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}

function Confirm-Item([string] $Title, [switch] $Gone) { Confirm-Equal $Title $(if ($Gone) { 'rien' } else { "dossier, $service, tâche" }) $(if ($items = @(Get-TestItem)) { $items -join ', ' } else { 'rien' }) }

# Comptes dont NTLike lit les réglages : session ouverte, ou profil sur le disque.
function Get-Account {
    $open = [Microsoft.Win32.Registry]::Users.GetSubKeyNames()
    foreach ($sid in @(Get-RegistryKeyName $machine "$version\ProfileList" | Where-Object { $_ -match '^S-1-(5-21|12-1)-' })) {
        $place = [Environment]::ExpandEnvironmentVariables("$(Get-RegistryValue $machine "$version\ProfileList\$sid" 'ProfileImagePath')")
        if ($open -contains $sid -or [IO.File]::Exists((Join-Path $place 'NTUSER.DAT'))) { Split-Path -Leaf $place }
    }
}

# Valeur du profil qui sert de modèle aux nouveaux comptes.
function Get-DefaultUserValue([string] $Windows, [string] $KeyPath, [string] $ValueName) {
    Use-Hive $Windows '..\..\..\Users\Default\NTUSER.DAT' { param($Root) Get-RegistryValue $Root $KeyPath $ValueName }
}

# Ce que le journal gardé sur l'ordinateur dit depuis la dernière exécution, sans les dates.
function Get-InstalledLog {
    $lines = @([IO.File]::ReadAllLines((Join-Path $env:SystemRoot 'Logs\NTLike\Installed.log')) | ForEach-Object { $_ -replace '^\S+ \S+ ', '' })
    $start = 0
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i].StartsWith('----- ')) { $start = $i } }
    $lines | Select-Object -Skip $start | ForEach-Object { Write-Host "  $_"; $_ }
}

# --- Tâche qui refait les retraits ---

# Minutes laissées à la tâche, puis à la recherche de l'agent Windows Update. Quelques secondes suffisent à la tâche, sauf pendant une
# maintenance de Windows : elle en attend elle-même la fin, par pas d'une minute et jusqu'à une heure.
$patience = 10

# Lance la tâche et rend son résultat ; « maintenance » si elle attend encore que Windows ait fini la sienne : elle est alors arrêtée.
function Start-Keep {
    $keep = @{ TaskPath = '\NTLike\'; TaskName = 'Keep' }
    $last = (Get-ScheduledTaskInfo @keep).LastRunTime
    Start-ScheduledTask @keep
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $told = 0
    $busy = $null
    while ($clock.Elapsed.TotalMinutes -lt $patience) {
        Start-Sleep -Seconds 3
        $state = Get-ScheduledTaskInfo @keep
        # 267009 : en cours ; 267011 : jamais lancée ; 267045 : en attente.
        if ($state.LastRunTime -ne $last -and $state.LastTaskResult -notin 267009, 267011, 267045) {
            Write-Host ('Tâche finie en {0:N0} s, résultat {1}' -f $clock.Elapsed.TotalSeconds, $state.LastTaskResult)
            return $state.LastTaskResult
        }
        $names = @(Get-Process -Name TiWorker, wusa, SetupHost -ErrorAction SilentlyContinue | ForEach-Object ProcessName | Sort-Object -Unique) -join ', '
        if ($names) { $busy = $clock.Elapsed }
        if ([Math]::Floor($clock.Elapsed.TotalMinutes) -gt $told) {
            $told++
            Write-Host "$told min ; maintenance de Windows : $names"
        }
    }
    Stop-ScheduledTask @keep
    # La tâche regarde chaque minute : si elle attend encore, la maintenance a été vue il y a moins d'une minute et demie.
    if ($null -ne $busy -and ($clock.Elapsed - $busy).TotalSeconds -lt 90) { 'maintenance' } else { "pas finie après $patience minutes" }
}

# Faux quand il n'y a rien d'autre à juger : contrôle ignoré si la tâche attendait la fin d'une maintenance de Windows, échec si elle n'a pas
# fini. Elle n'est alors pas lancée une seconde fois.
function Test-Keep([string] $Title, $Result) {
    if ("$Result" -eq 'maintenance') { Add-Check $Title 'IGNORE' "Windows est en maintenance : la tâche attend qu'elle finisse"; return $false }
    if ("$Result" -like 'pas finie*') { Add-Check $Title 'ECHEC' "$Result"; return $false }
    $true
}

# --- Agent Windows Update ---

function New-UpdateSearcher { (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher() }

# Lignes de l'historique, la plus récente d'abord.
function Get-AgentHistory {
    $searcher = New-UpdateSearcher
    $total = [Math]::Min(200, $searcher.GetTotalHistoryCount())
    if ($total -lt 1) { return }
    $entries = $searcher.QueryHistory(0, $total)
    for ($i = 0; $i -lt $entries.Count; $i++) { $entries.Item($i) }
}

function Confirm-History([string] $Title) {
    $states = @{ 2 = 'succeeded'; 3 = 'partial'; 4 = 'failed'; 5 = 'aborted' }
    try {
        $expected = @(Get-AgentHistory | Where-Object { $_.Title } | ForEach-Object {
                '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f $_.Date, $(if ($states.ContainsKey([int] $_.ResultCode)) { $states[[int] $_.ResultCode] } else { 'running' }), $_.Title
            })
    }
    catch { Add-Check $Title 'IGNORE' "l'agent refuse : $($_.Exception.Message)"; return }
    $read = @(Read-Answer (Confirm-Host "$Title : lecture" @('updates', '--history', '--json')) | ForEach-Object { '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f ([datetime] $_.date).ToUniversalTime(), $_.state, $_.title })
    $read | Select-Object -First 5 | ForEach-Object { Write-Host "  $_" }
    Confirm-None $Title @(Compare-List $expected $read) $expected.Count 'mises à jour' -Optional
}

# --- Disque virtuel ---

function Invoke-Diskpart([string[]] $Lines) {
    $commands = Join-Path $WorkDirectory 'disque.txt'
    [IO.File]::WriteAllLines($commands, $Lines)
    Write-Host (Invoke-Native "$system32\diskpart.exe" @('/s', $commands))
}

# Attache le disque virtuel et rend la racine de son Windows, dont la lettre peut se faire attendre ou manquer. Sans elle, le disque est détaché.
function Connect-Disk {
    $null = Mount-DiskImage -ImagePath $disk
    try {
        foreach ($attempt in 1..30) {
            Start-Sleep -Milliseconds 500
            $at = (Get-DiskImage -ImagePath $disk).Number
            if ($null -eq $at) { continue }
            $partition = Get-Partition -DiskNumber $at -ErrorAction SilentlyContinue | Sort-Object Size | Select-Object -Last 1
            if (-not $partition) { continue }
            $letter = "$($partition.DriveLetter)".Trim([char[]] @(0, 32))
            # .NET voit une lettre donnée à l'instant ; PowerShell seulement après cette lecture des lecteurs.
            if ($letter -and [IO.Directory]::Exists("${letter}:\Windows")) { $null = Get-PSDrive -PSProvider FileSystem; return "${letter}:\" }
            if (-not $letter -and $attempt -in 6, 16) {
                try { $null = $partition | Add-PartitionAccessPath -AssignDriveLetter } catch { Write-Host "Lettre refusée : $($_.Exception.Message)" }
            }
        }
        throw 'Windows du disque virtuel sans lettre de lecteur'
    }
    catch { Disconnect-Disk; throw }
}

function Disconnect-Disk {
    foreach ($attempt in 1..5) {
        [GC]::Collect(); [GC]::WaitForPendingFinalizers()
        if (-not (Test-Path -LiteralPath $disk) -or -not (Get-DiskImage -ImagePath $disk).Attached) { return }
        try { $null = Dismount-DiskImage -ImagePath $disk }
        catch { if ($attempt -eq 5) { throw }; Write-Host "Détachement, essai $attempt : $($_.Exception.Message)"; Start-Sleep -Seconds 2 }
    }
}

# Taille du fichier et identifiant des données du VHDX, que Windows renouvelle avant la première écriture dans le disque. Des deux en-têtes, à
# 64 et à 128 Ko, celui dont le numéro est le plus grand compte. L'empreinte du premier mégaoctet est affichée : Windows peut récrire un
# en-tête sans rien changer au disque ; elle ne sert de marque qu'à un fichier sans en-tête.
function Get-DiskMark {
    $stream = [IO.File]::Open($disk, 'Open', 'Read', 'ReadWrite')
    try {
        $bytes = New-Object byte[] (1MB)
        $null = $stream.Read($bytes, 0, $bytes.Length)
        $size = $stream.Length
    }
    finally { $stream.Close() }
    $print = (Get-FileHash -InputStream (New-Object IO.MemoryStream (, $bytes))).Hash.Substring(0, 16)
    Write-Host "  $disk : $size octets, premier mégaoctet $print"
    $header = 65536, 131072 | Where-Object { [Text.Encoding]::ASCII.GetString($bytes, $_, 4) -eq 'head' } | Sort-Object { [BitConverter]::ToUInt64($bytes, $_ + 8) } | Select-Object -Last 1
    if ($null -eq $header) { return "$size octets, en-tête $print" }
    '{0} octets, données {1}' -f $size, [BitConverter]::ToString($bytes, $header + 32, 16).Replace('-', '')
}

function Confirm-Detached([string] $Title, [string] $File) { Confirm-That $Title { -not (Get-DiskImage -ImagePath $File).Attached } }

try {
    # « C: » seul est le dossier courant de ce disque, pas sa racine : tout l'essai part d'un autre dossier.
    Set-Location -LiteralPath $env:SystemRoot

    # Là où PowerShell ne lance pas de tâche de fond, l'ISO est téléchargée au moment de s'en servir. La tâche ne reçoit que la fonction : elle
    # n'a ni Common.ps1 à relire, ni console à régler.
    if ($address) {
        try { $download = Start-Job ${function:Save-Download} -ArgumentList $address, $Image }
        catch { Write-Host "Téléchargement à part impossible : $($_.Exception.Message)" }
    }

    Invoke-Part 'Cet ordinateur' {
        $system = Get-CimInstance Win32_OperatingSystem
        $info = Read-Answer (Confirm-Host 'Identité' @('info', '--json'))
        Confirm-Equal 'Nom' $system.CSName $info.computer
        Confirm-Equal 'Version' "$($system.BuildNumber).$(Get-RegistryValue $machine $version 'UBR')" $info.version
        Confirm-Equal 'Langue' ([Globalization.CultureInfo]::GetCultureInfo([int] $system.OSLanguage).Name) $info.language
        $edition = @{ 4 = 'Enterprise'; 7 = 'ServerStandard'; 8 = 'ServerDatacenter'; 48 = 'Professional'; 72 = 'EnterpriseEval'; 79 = 'ServerStandardEval'; 80 = 'ServerDatacenterEval'; 101 = 'Core'; 121 = 'Education' }[[int] $system.OperatingSystemSKU]
        if ($edition) { Confirm-Equal 'Édition' $edition $info.edition } else { Add-Check 'Édition' 'IGNORE' "référence $($system.OperatingSystemSKU) : $($info.edition)" }
        Write-Host "Microprogramme : $env:firmware_type ; disque de travail : $((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($WorkDirectory))).DriveFormat)"
        Write-Host ('Services : {0}' -f ((Get-CimInstance Win32_Service | Where-Object Name -in 'wuauserv', 'bits', 'cryptsvc', 'usosvc', 'dosvc', 'msiserver', 'trustedinstaller', 'windefend', 'appxsvc' | ForEach-Object { "$($_.Name) $($_.StartMode) $($_.State)" }) -join ', '))
        $script:computer = $info
    }

    Invoke-Part 'Comparer' {
        Add-TestItem
        $file = Write-Preset 'retraits' @{
            components = @{ removePaths = @('ntlike-essai-a-retirer'); removeTasks = @('\NtlikeEssai*\ARetirer'); removeAgain = $true }
            services = @{ remove = @('NtlikeEssai*') }
            registry = @{ operations = @(
                    @{ key = "HKLM\$key"; name = 'Valeur'; type = 'dWord'; data = '7' }
                    @{ key = 'HKCU\Software\NTLikeEssai'; name = 'Valeur'; type = 'string'; data = 'essai' }
                ) }
        }
        $null = Confirm-Program 'Preset valide' @('validate', $file)
        $run = Confirm-Host 'Différences trouvées' @('check', $file, '--users', '--json') 10
        $names = @("settings/different HKLM\$key : Valeur") + @(@(Get-Account) + @('Nouveaux comptes') | ForEach-Object { "settings/different HKCU\Software\NTLikeEssai : Valeur ($_)" })
        Confirm-Same 'Ces différences, et rien d''autre' ($names + @('components/present ntlike-essai-a-retirer', "services/present $service", "tasks/present \$service\ARetirer")) (Get-Difference $run)
        $value = Get-JsonValue (Read-Answer $run) 'differences' | Where-Object name -eq "HKLM\$key : Valeur"
        Confirm-Equal 'Valeur attendue, valeur présente' 'Valeur = 7, absente' "$($value.expected), $($value.actual)"
        Confirm-Item 'Comparer ne retire rien'
        Confirm-Equal "Comparer n'écrit rien" '' "$(Get-RegistryValue $machine $key 'Valeur')$(Get-RegistryValue $user $key 'Valeur')"
        $script:preset = $file
    }

    Invoke-Part 'Corriger' {
        $null = Confirm-Host 'Simulation' @('apply', $preset, '--users', '--what-if')
        Confirm-Item 'Simuler ne retire rien'
        $null = Confirm-Host 'Sans --yes ni clavier : refus' @('apply', $preset, '--users') 2
        Confirm-Item 'Un refus ne retire rien'
        Confirm-Apply 'Correction' @('apply', $preset, '--users')
        Confirm-Item 'Dossier, service et tâche retirés' -Gone
        Confirm-Equal "Valeur de l'ordinateur" 7 (Get-RegistryValue $machine $key 'Valeur')
        Confirm-Equal 'Valeur de ce compte' 'essai' (Get-RegistryValue $user $key 'Valeur')
        Confirm-Equal 'Valeur des nouveaux comptes' 'essai' (Get-DefaultUserValue "$env:SystemDrive\" $key 'Valeur')
        $null = Confirm-Host 'Conforme' @('check', $preset, '--users')
    } -Possible ($null -ne $preset)

    Invoke-Part 'Script exporté' {
        $file = Join-Path $WorkDirectory 'retraits.ps1'
        $null = Confirm-Program 'Script écrit' @('host', 'script', $preset, '-o', $file, '--force')
        Add-TestItem
        $null = Confirm-PowerShell 'Différences trouvées' @('-File', $file, '-Action', 'Check') 10
        Confirm-Item 'Sans rien retirer'
        $null = Confirm-PowerShell 'Correction' @('-File', $file, '-Action', 'Apply') 0, 3010
        Confirm-Item 'Dossier, service et tâche retirés' -Gone
        Confirm-Same 'Retraits écrits au journal' @('ntlike-essai-a-retirer', $service, "\$service\ARetirer") @(Get-InstalledLog | Where-Object { $_ -match '^Retiré : (.+)$' } | ForEach-Object { $_ -replace '^Retiré : ', '' })
        $null = Confirm-PowerShell 'Conforme' @('-File', $file)
    } -Possible ($null -ne $preset)

    # Avant tout ce qui met Windows en maintenance : la tâche attendrait qu'elle finisse.
    Invoke-Part 'Retirer de nouveau' {
        $place = Join-Path $env:SystemRoot 'Setup\NTLike\Installed'
        Confirm-Apply 'Tâche mise en place' @('keep', $preset) 0
        $task = ([xml] (Export-ScheduledTask -TaskPath '\NTLike\' -TaskName 'Keep')).Task
        Confirm-Equal 'Tâche : compte SYSTEM' 'S-1-5-18' $task.Principals.Principal.UserId
        Confirm-Equal 'Tâche : cinq minutes après le démarrage, quinze après une mise à jour' 'PT5M, PT15M' "$($task.Triggers.BootTrigger.Delay), $($task.Triggers.EventTrigger.Delay)"
        try { $null = Get-WinEvent -FilterXml ([xml] $task.Triggers.EventTrigger.Subscription) -MaxEvents 1; Add-Check 'Tâche : filtre des événements' 'OK' }
        catch { $reason = $_; Confirm-That 'Tâche : filtre des événements' { $reason.FullyQualifiedErrorId -like 'NoMatchingEventsFound*' } $reason.Exception.Message }
        $file = Join-Path $place 'state.json'
        $state = [IO.File]::ReadAllText($file) | ConvertFrom-Json
        Confirm-Equal 'Version retenue' $computer.version $state.version

        # Fausse mise à jour : la version connue est ancienne, ce qui a été retiré est revenu, et un réglage a changé depuis.
        Add-TestItem
        Set-RegistryValue $machine $key 'Valeur' 1 'DWord'
        [IO.File]::WriteAllText($file, '{"version":"1.0","removed":0,"failed":0}', $Utf8)
        $result = Start-Keep
        if (Test-Keep 'Tâche après une mise à jour' $result) {
            Confirm-That 'Tâche après une mise à jour : résultat' { $result -in 0, 3010 } "$result"
            Confirm-Item 'Retirés de nouveau' -Gone
            Confirm-Equal 'Un réglage changé depuis reste' 1 (Get-RegistryValue $machine $key 'Valeur')
            Confirm-That 'Journal : passage à la nouvelle version' { @(Get-InstalledLog) -contains "Windows est passé de 1.0 à $($computer.version)." }
            $state = Read-Answer (Confirm-Host 'État de la tâche' @('keep', '--json'))
            Confirm-Equal 'État : retraits, échecs, version' "3, 0, $($computer.version)" "$($state.removed), $($state.failed), $($state.version)"

            Add-TestItem
            $result = Start-Keep
            if (Test-Keep 'Tâche sans mise à jour' $result) {
                Confirm-Equal 'Tâche sans mise à jour : résultat' 0 $result
                Confirm-Item 'Sans mise à jour, rien n''est retiré'
                Confirm-That 'Journal : pas de mise à jour' { @(Get-InstalledLog) -contains "Windows n'a pas été mis à jour." }
            }
        }
        Confirm-Apply 'Tâche retirée' @('keep', '--remove') 0
        Confirm-Same 'Ni tâche, ni script, ni état' @() (@(Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | ForEach-Object TaskName) + @(Get-Item -LiteralPath $place -ErrorAction SilentlyContinue | ForEach-Object FullName))
        Clear-TestItem
    } -Possible ($null -ne $preset -and $null -ne $computer)

    Invoke-Part 'Vérifier' {
        $letters = [IO.DriveInfo]::GetDrives().Name -join ' '
        $run = Confirm-Host 'Vérification' @('repair', 'update', 'apps', 'recovery', 'boot', 'wmi', '--check', '--json') 0, 10
        $found = @{}
        foreach ($entry in Read-Answer $run) {
            $found[$entry.kind] = $entry
            Write-Host ('  {0} : {1}, {2} {3}' -f $entry.kind, $entry.state, $entry.text, ($entry.details -join ' ; '))
        }
        Confirm-Same 'Étapes vérifiées' @('update', 'apps', 'recovery', 'boot', 'wmi') $found.Keys
        Confirm-Equal "Code 10 seulement s'il faut réparer" ([bool] ($found.Values | Where-Object state -in 'damaged', 'failed')) ($run.Code -eq 10)
        $wanted = foreach ($name in 'wuauserv', 'bits', 'cryptsvc', 'msiserver', 'trustedinstaller') {
            $mode = Get-RegistryValue $machine "$services\$name" 'Start'
            if ($null -eq $mode) { "Service $name absent" } elseif ($mode -eq 4) { "Service $name désactivé" }
        }
        Confirm-Same 'Windows Update : services désactivés ou absents' $wanted ($found.update.details -like 'Service *')
        $bad = Get-Count 'Applications en erreur' '@(Get-AppxPackage -AllUsers | Where-Object { [string]$_.Status -ne ''Ok'' }).Count'
        if ($null -ne $bad) { Confirm-Equal 'Applications en erreur' $(if ($bad) { "$bad application(s) en erreur" } else { 'Applications en ordre' }) $found.apps.text }
        try { Confirm-Equal 'Récupération : comme reagentc' ((Invoke-Native "$system32\reagentc.exe" @('/info')) -match 'GLOBALROOT') ($found.recovery.state -eq 'healthy') }
        catch { Add-Check 'Récupération : comme reagentc' 'IGNORE' "reagentc ne répond pas : $($_.Exception.Message)" }
        # Ce Windows a démarré : ses fichiers de démarrage sont là.
        Confirm-Equal 'Démarrage' "healthy, Fichiers de démarrage présents ($(if ($env:firmware_type -eq 'Legacy') { 'BIOS' } else { 'UEFI' }))" "$($found.boot.state), $($found.boot.text)"
        Confirm-Equal 'Aucune lettre laissée' $letters ([IO.DriveInfo]::GetDrives().Name -join ' ')
        $null = & "$system32\wbem\winmgmt.exe" /verifyrepository
        Confirm-Equal 'WMI : comme winmgmt' ($LASTEXITCODE -eq 0) ($found.wmi.state -eq 'healthy')
    }

    Invoke-Part 'Historique' {
        if ((Get-Service -Name wuauserv).StartType -eq 'Disabled') { Set-Service -Name wuauserv -StartupType Manual; Write-Host 'Service Windows Update remis en marche.' }
        Confirm-History 'Historique'
    }

    Invoke-Part 'Édition' {
        $edition = "$(Get-RegistryValue $machine $version 'EditionID')"
        $server = "$(Get-RegistryValue $machine $version 'InstallationType')" -like 'Server*'
        $wanted = if ($server) { if ($edition -like 'ServerDatacenter*') { 'ServerStandard' } else { 'ServerDatacenter' } } elseif ($edition -like 'Education*') { 'Professional' } else { 'Education' }
        $file = Write-Preset 'edition' @{ settings = @{ edition = $wanted } }
        $run = Confirm-Host 'Autre édition : trouvée' @('check', $file, '--json') 10
        $entry = Get-JsonValue (Read-Answer $run) 'differences' | Select-Object -First 1
        Confirm-Equal 'Édition demandée et édition présente' "$wanted, $edition" "$($entry.expected), $($entry.actual)"
        $run = Confirm-Host 'Simulation' @('apply', $file, '--what-if')
        if ($server) {
            $told = "$($run.Text) $($run.Errors)" -replace '\s+', ' '
            $targets = $null
            try { $targets = Invoke-Native "$system32\dism.exe" @('/English', '/Online', '/Get-TargetEditions') }
            catch { Add-Check "Commande donnée seulement si DISM l'accepte" 'IGNORE' "DISM ne donne pas les éditions possibles : $($_.Exception.Message)" }
            if ($null -ne $targets) {
                Write-Host $targets
                $possible = $targets -match "Target Edition : $wanted\b"
                Confirm-Equal "Commande donnée seulement si DISM l'accepte" $possible $told.Contains("/Set-Edition:$wanted")
                if (-not $possible) { Confirm-That 'Réinstallation annoncée' { $told -match 'réinstallation' } $told }
            }
        }
        else {
            # Comme NTLike : SYSTEM présente à Windows la clé publique de cette édition, sans la changer.
            $exported = Join-Path $WorkDirectory 'edition.ps1'
            $answer = Join-Path $WorkDirectory 'edition.json'
            $null = Confirm-Program 'Script écrit' @('host', 'script', $file, '-o', $exported, '--force')
            $action = New-ScheduledTaskAction -Execute "$system32\WindowsPowerShell\v1.0\powershell.exe" -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$exported`" -Action System -Section edition-check -Output `"$answer`""
            Register-ScheduledTask -TaskPath '\NTLikeEssai\' -TaskName 'Edition' -Action $action -User 'S-1-5-18' -RunLevel Highest -Force | Out-Null
            Start-ScheduledTask -TaskPath '\NTLikeEssai\' -TaskName 'Edition'
            foreach ($attempt in 1..60) { if ([IO.File]::Exists($answer)) { break }; Start-Sleep -Seconds 2 }
            Start-Sleep -Seconds 1
            $text = if ([IO.File]::Exists($answer)) { [IO.File]::ReadAllText($answer) } else { 'aucune réponse' }
            Confirm-That 'Clé acceptée par Windows' { (Get-JsonValue ($text | ConvertFrom-Json) 'applicable') -eq $true } $text
        }
        Confirm-Equal 'Édition inchangée' $edition "$(Get-RegistryValue $machine $version 'EditionID')"
    }

    Invoke-Part 'Contenu' {
        $items = @(Read-Answer (Confirm-Program 'Inventaire' @('image', 'inventory', "$env:SystemDrive\", '--only', 'services,features', '--json')))
        # Les services d'abord : la liste de DISM, qui a pris plus d'une minute sur un serveur, laisserait à Windows le temps d'en changer un.
        # Un service de session (« CDPUserSvc_5a3f1 ») peut apparaître ou partir entre les deux lectures ; un service de l'essai, supprimé, reste
        # connu du gestionnaire de services tant qu'un programme le tient ouvert.
        $expected = @(Get-CimInstance Win32_Service | Where-Object { $_.Name -cnotmatch '_[0-9a-f]{4,}$' -and $_.Name -notlike 'NtlikeEssai*' } | ForEach-Object { "$($_.Name) $(if ($_.StartMode -ne 'Auto') { $_.StartMode } elseif ($_.DelayedAutoStart) { 'automaticDelayed' } else { 'automatic' })" })
        $read = @($items | Where-Object kind -eq 'service' | ForEach-Object { "$($_.name) $($_.state)" })
        Confirm-None 'Services : dans le même mode' @($expected | Where-Object { $read -notcontains $_ }) $expected.Count 'services'
        # « Fonctionnalité » choisit dans cette liste, sans la redemander.
        $script:features = @(Get-WindowsOptionalFeature -Online)
        $expected = @($features | ForEach-Object { "$($_.FeatureName) $($_.State)" })
        $read = @($items | Where-Object kind -eq 'feature' | ForEach-Object { "$($_.name) $($_.state)" })
        Confirm-None 'Fonctionnalités : comme DISM' @(Compare-List $expected $read) $expected.Count 'fonctionnalités'
    }

    Invoke-Part 'Fonctionnalité' {
        if (-not $features) { $script:features = @(Get-WindowsOptionalFeature -Online) }
        $feature = $features | Where-Object { $_.FeatureName -in 'TelnetClient', 'TFTP', 'SimpleTCP' -and "$($_.State)" -eq 'Disabled' } | Select-Object -First 1 -ExpandProperty FeatureName
        if (-not $feature) { Add-Check 'Fonctionnalité' 'IGNORE' 'aucune à essayer'; return }
        foreach ($case in @(
                @{ Title = 'activer'; File = Write-Preset 'activer' @{ features = @{ enableFeatures = @($feature) } }; State = 'Enabled' }
                @{ Title = 'désactiver'; File = Write-Preset 'desactiver' @{ components = @{ disableFeatures = @($feature) } }; State = 'Disabled' }
            )) {
            Confirm-Same "$feature à $($case.Title) : une différence" "features/different $feature" (Get-Difference (Confirm-Host "$feature à $($case.Title)" @('check', $case.File, '--json') 10))
            Confirm-Apply "$feature, $($case.Title)" @('apply', $case.File)
            # Un redémarrage attendu se lit EnablePending ou DisablePending.
            $state = "$((Get-WindowsOptionalFeature -Online -FeatureName $feature).State)"
            Confirm-That "$feature, $($case.Title) : état donné par DISM" { $state -in $case.State, "$($case.State -replace 'd$')Pending" } $state
            $null = Confirm-Host "$feature, $($case.Title) : conforme" @('check', $case.File)
        }
    }

    Invoke-Part 'Application' {
        $provisioned = @(Get-AppxProvisionedPackage -Online | ForEach-Object DisplayName)
        Write-Host "Applications des nouveaux comptes : $($provisioned -join ', ')"
        $name = 'Microsoft.WindowsFeedbackHub', 'Microsoft.WindowsTerminal', 'Clipchamp.Clipchamp', 'Microsoft.HEVCVideoExtension', 'Microsoft.WebpImageExtension' | Where-Object { $provisioned -contains $_ } | Select-Object -First 1
        if (-not $name) { Add-Check 'Application' 'IGNORE' 'aucune à essayer'; return }
        $file = Write-Preset 'application' @{ components = @{ removeAppx = @($name) } }
        Confirm-Same "$name : une différence" "components/present $name" (Get-Difference (Confirm-Host "$name présente" @('check', $file, '--json') 10))
        Confirm-Apply "$name retirée" @('apply', $file)
        Confirm-That "$name : retirée des nouveaux comptes" { @(Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq $name).Count -eq 0 }
        $left = Get-Count "$name : retirée des comptes" "@(Get-AppxPackage -AllUsers -Name '$name' | ForEach-Object { `$_.PackageUserInformation } | Where-Object { [string]`$_.InstallState -eq 'Installed' }).Count"
        if ($null -ne $left) { Confirm-Equal "$name : retirée des comptes" 0 $left }
        $null = Confirm-Host "$name : conforme" @('check', $file)
    }

    Invoke-Part 'Langue par défaut' {
        # Programmes non Unicode, écran d'accueil, nouveaux comptes, puis ce compte, que rien ne doit changer.
        $read = {
            @(
                "$(Get-RegistryValue $machine 'SYSTEM\CurrentControlSet\Control\Nls\Language' 'Default')".ToUpperInvariant()
                Get-RegistryValue ([Microsoft.Win32.Registry]::Users) ".DEFAULT\$international" 'LocaleName'
                Get-DefaultUserValue "$env:SystemDrive\" $international 'LocaleName'
                Get-RegistryValue $user $international 'LocaleName'
            ) -join ', '
        }
        $first = & $read
        $original = [Globalization.CultureInfo]::GetCultureInfo([Convert]::ToInt32("$(Get-RegistryValue $machine 'SYSTEM\CurrentControlSet\Control\Nls\Language' 'Default')", 16)).Name
        $file = Write-Preset 'langue-par-defaut' @{ languages = @{ default = 'fr-BE' } }
        Confirm-Same 'Autre langue par défaut : trois différences' @('Programmes non Unicode', "Langue de l'écran d'accueil", 'Langue des nouveaux comptes' | ForEach-Object { "settings/different $_" }) (Get-Difference (Confirm-Host 'Autre langue par défaut' @('check', $file, '--json') 10))
        Confirm-Apply 'Langue par défaut changée' @('apply', $file)
        Confirm-Equal 'Langue par défaut : programmes non Unicode, accueil, nouveaux comptes, ce compte' "080C, fr-BE, fr-BE, $(Get-RegistryValue $user $international 'LocaleName')" (& $read)
        $null = Confirm-Host 'Langue par défaut : conforme' @('check', $file)
        Confirm-Same 'Ni tâche ni dossier de SYSTEM laissés' @() (@(Get-ScheduledTask -TaskName 'NTLike-*' -ErrorAction SilentlyContinue | ForEach-Object TaskName) + @(Get-ChildItem -Path "$env:SystemRoot\Setup\NTLike" -Filter 'System-*' -ErrorAction SilentlyContinue | ForEach-Object Name))
        $file = Write-Preset 'langue-d-origine' @{ languages = @{ default = $original } }
        Confirm-Apply "Langue d'origine ($original) remise" @('apply', $file)
        Confirm-Equal 'Langues : comme au départ' $first (& $read)
    }

    Invoke-Part 'Réparer' {
        $recovery = $false
        try { $recovery = (Invoke-Native "$system32\reagentc.exe" @('/info')) -match 'GLOBALROOT' } catch { Write-Host "reagentc : $($_.Exception.Message)" }
        $marks = 'SoftwareDistribution', 'System32\catroot2' | ForEach-Object { Join-Path $env:SystemRoot "$_\ntlike-essai.txt" }
        foreach ($name in 'wuauserv', 'bits') { Set-Service -Name $name -StartupType Disabled; Stop-Service -Name $name -Force -ErrorAction SilentlyContinue }
        $marks = @($marks | Where-Object { $mark = $_; try { [IO.File]::WriteAllText($mark, 'essai'); $true } catch { Write-Host "$mark : $($_.Exception.Message)"; $false } })
        if (-not $recovery) { Add-Check 'Récupération' 'IGNORE' 'déjà désactivée sur cet ordinateur, ou reagentc ne répond pas' }
        else {
            # Windows sait-il la remettre sans NTLike ?
            try { foreach ($order in '/disable', '/enable', '/disable') { $null = Invoke-Native "$system32\reagentc.exe" @($order) } }
            catch { $recovery = $false; Add-Check 'Récupération' 'IGNORE' "Windows la refuse aussi : $($_.Exception.Message)" }
        }

        $run = Confirm-Host 'Dégâts trouvés' @('repair', 'update', 'recovery', '--check', '--json') 10
        $found = Read-Answer $run
        # Un service que Windows a remis en marche de lui-même entre-temps n'est plus à nommer.
        $disabled = @('wuauserv', 'bits' | Where-Object { (Get-RegistryValue $machine "$services\$_" 'Start') -eq 4 })
        Confirm-None 'Services désactivés : nommés' @($disabled | ForEach-Object { "Service $_ désactivé" } | Where-Object { ($found | Where-Object kind -eq 'update').details -notcontains $_ }) $disabled.Count 'services' -Optional
        if ($recovery) { Confirm-Equal 'Récupération désactivée : trouvée' 'damaged' ($found | Where-Object kind -eq 'recovery').state }

        Confirm-Apply 'Réparation' (@('repair', 'update', 'wmi') + @(if ($recovery) { 'recovery' }))
        $modes = foreach ($name in 'wuauserv', 'bits') { Get-RegistryValue $machine "$services\$name" 'Start' }
        # BITS se met de lui-même en démarrage automatique dès qu'un transfert attend.
        Confirm-That 'Services remis en marche' { $modes[0] -eq 3 -and $modes[1] -in 2, 3 } "$($modes -join ', ')"
        Confirm-None 'Cache de Windows Update remis à neuf' @($marks | Where-Object { [IO.File]::Exists($_) }) $marks.Count 'dossiers' -Optional
        if ($recovery) { Confirm-That 'Récupération : reagentc la dit activée' { (Invoke-Native "$system32\reagentc.exe" @('/info')) -match 'GLOBALROOT' } }
        Confirm-Equal 'WMI répond' $env:COMPUTERNAME (Get-CimInstance Win32_ComputerSystem).Name
        # Un agent que Windows n'arrive pas à remettre en marche doit rester signalé.
        $left = 0
        try { $null = (New-UpdateSearcher).GetTotalHistoryCount() } catch { $left = 10; Write-Host "L'agent refuse encore : $($_.Exception.Message)" }
        $null = Confirm-Host 'Rien à réparer' (@('repair', 'update', 'wmi', '--check') + @(if ($recovery) { 'recovery' })) $left
    }

    Invoke-Part 'Applications enregistrées de nouveau' {
        $run = Invoke-Program @('host', 'repair', 'apps', '--yes', '--verbose', '--workspace', $space)
        Show-Build $space ($run.Code -notin 0, 11)
        $refused = @([regex]::Matches($run.Text, 'Non enregistrée : (\S+) :') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        if ($run.Code -in 0, 11) { Add-Check 'Applications enregistrées' 'OK' "code $($run.Code)" }
        elseif (-not $refused) { Add-Check 'Applications enregistrées' 'ECHEC' "code $($run.Code), sans nommer d'application" }
        # Ce que NTLike n'a pas pu enregistrer, Windows le refuse-t-il aussi ? Une application de Windows n'est pas toujours à ce compte : elle est
        # cherchée dans tous, comme le fait NTLike. La réponse, sans accent, ne dépend pas de la page de codes de la console.
        foreach ($name in $refused) {
            $manifests = "@(Get-AppxPackage -AllUsers -Name '$name' | Where-Object { `$_.InstallLocation -and -not `$_.IsResourcePackage } | ForEach-Object { Join-Path `$_.InstallLocation 'AppxManifest.xml' } | Where-Object { Test-Path -LiteralPath `$_ -PathType Leaf })"
            $read = Confirm-PowerShell '' @('-Command', "`$found = $manifests; if (-not `$found) { 'absente' } else { try { foreach (`$file in `$found) { Add-AppxPackage -DisableDevelopmentMode -Register `$file -ErrorAction Stop }; 'faite' } catch { `$_.Exception.Message } }")
            $answer = $read.Text.Trim()
            if ($answer -eq 'faite') { Add-Check "$name enregistrée" 'ECHEC' 'Windows y arrive sans NTLike' }
            elseif ($answer -eq 'absente') { Add-Check "$name enregistrée" 'IGNORE' 'Windows ne la trouve dans aucun compte' }
            else { Add-Check "$name enregistrée" 'IGNORE' "Windows la refuse aussi : $answer" }
        }
    }

    Invoke-Part 'Mises à jour' {
        # Un agent qui ne répond jamais arrêterait l'essai : il est interrogé à part, dix minutes au plus.
        $search = $null
        try {
            $search = Start-Job {
                $found = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher().Search('IsInstalled=0 and IsHidden=0').Updates
                for ($i = 0; $i -lt $found.Count; $i++) { $found.Item($i).Identity.UpdateID }
            }
            if (-not (Wait-Job $search -Timeout ($patience * 60))) { Add-Check 'Mises à jour proposées' 'IGNORE' "l'agent ne répond pas en $patience minutes"; return }
            $expected = @(Receive-Job $search -ErrorAction Stop)
        }
        catch { Add-Check 'Mises à jour proposées' 'IGNORE' "recherche impossible : $($_.Exception.Message)"; return }
        finally { if ($search) { Remove-Job $search -Force } }
        $offered = @(Read-Answer (Confirm-Host 'Recherche' @('updates', '--json')))
        foreach ($update in $offered) { Write-Host ('  {0} ({1:N0} Mo)' -f $update.title, ((Get-JsonValue $update 'size') / 1MB)) }
        Confirm-Same "Mises à jour proposées : comme l'agent" $expected @($offered | ForEach-Object id)

        # Petite et sans redémarrage : les définitions de Microsoft Defender, sinon l'outil de suppression de logiciels malveillants.
        $small = $offered | Where-Object { (Get-JsonValue $_ 'kb') -in 2267602, 890830 } | Sort-Object kb -Descending | Select-Object -First 1
        if (-not $small) { Add-Check 'Mise à jour installée' 'IGNORE' "aucune petite mise à jour proposée"; return }
        $run = Invoke-Program @('host', 'updates', "KB$($small.kb)", '--yes', '--workspace', $space)
        Show-Build $space ($run.Code -notin 0, 11)
        $last = Get-AgentHistory | Where-Object { $_.UpdateIdentity.UpdateID -eq $small.id } | Select-Object -First 1
        $code = if ($last) { [int] $last.ResultCode } else { 0 }
        if ($code -eq 4) { Add-Check "KB$($small.kb) installée" 'IGNORE' ('Windows Update a échoué : 0x{0:X8}' -f $last.HResult); Confirm-That 'Échec rendu par ntlike' { $run.Code -notin 0, 11 } "code $($run.Code)" }
        else { Confirm-Equal "KB$($small.kb) installée : code de ntlike, résultat de l'agent" $(if ($run.Code -eq 11) { '11, 2' } else { '0, 2' }) "$($run.Code), $code" }
        Confirm-History 'Historique après cette installation'
    }

    Invoke-Part 'Langue ajoutée' {
        $capability = 'Language.Basic~~~fr-BE~0.0.1.0'
        $state = { "$((Get-WindowsCapability -Online -Name $capability).State)" }
        # DISM peut refuser de donner cet état, par exemple sans Windows Update : il n'y a alors rien à essayer.
        try { $found = & $state } catch { $found = $_.Exception.Message }
        if ($found -ne 'NotPresent') { Add-Check 'Langue ajoutée' 'IGNORE' "$capability : $found"; return }
        $file = Write-Preset 'langue-ajoutee' @{ languages = @{ add = @('fr-BE'); features = @('basic') }; features = @{ limitAccess = $false } }
        $run = Invoke-Program @('host', 'check', $file, '--json', '--workspace', $space)
        # Un composant que ce Windows ne connaît pas n'est pas une différence pour NTLike, qui lit la liste de DISM sans Windows Update.
        if ($run.Code -eq 0 -and @(Get-WindowsCapability -Online -LimitAccess | Where-Object Name -eq $capability).Count -eq 0) { Add-Check 'Langue ajoutée' 'IGNORE' "ce Windows ne connaît pas $capability"; return }
        Confirm-Equal 'Langue absente' 'code 10' "code $($run.Code)"
        Confirm-Same 'Langue absente : une différence' 'features/missing Français (Belgique) : saisie et orthographe' (Get-Difference $run)
        $run = Invoke-Program @('host', 'apply', $file, '--yes', '--workspace', $space)
        if ((& $state) -notin 'Installed', 'InstallPending') {
            Show-Build $space $true
            # Sans Windows Update, la commande de Microsoft échoue aussi.
            try { $null = Add-WindowsCapability -Online -Name $capability }
            catch { Add-Check 'Langue ajoutée' 'IGNORE' "Windows la refuse aussi : $($_.Exception.Message)"; return }
            Add-Check 'Langue ajoutée' 'ECHEC' "code $($run.Code) ; Add-WindowsCapability y arrive"
        }
        else { Confirm-That 'Langue ajoutée' { $run.Code -in 0, 11 } "code $($run.Code)" }
        $null = Confirm-Host 'Langue ajoutée : conforme' @('check', $file)
        $file = Write-Preset 'langue-retiree' @{ languages = @{ remove = @('fr-BE') } }
        Confirm-Same 'Langue en trop : une différence' 'features/present Français (Belgique) (fr-BE) : composants de langue' (Get-Difference (Confirm-Host 'Langue en trop' @('check', $file, '--json') 10))
        Confirm-Apply 'Langue retirée' @('apply', $file)
        # « Staged » et « Removed » : Windows garde les fichiers, ou le nom, d'un composant retiré.
        $found = & $state
        Confirm-That 'Langue retirée : état donné par DISM' { $found -in 'NotPresent', 'UninstallPending', 'Staged', 'Removed' } $found
    }

    if ($Image) {
        Invoke-Part 'Windows éteint : disque virtuel' {
            if ($address) {
                $clock = [Diagnostics.Stopwatch]::StartNew()
                if ($download) {
                    # Sa fin d'abord : Receive-Job s'arrête à la première erreur de curl, qui recommence de lui-même.
                    $null = Wait-Job $download
                    Receive-Job $download -ErrorAction Continue 2>&1 | ForEach-Object { Write-Host "  $_" }
                }
                # Sans effet si l'ISO est là.
                Save-Download $address $Image
                Write-Host ('ISO attendue {0:N0} s' -f $clock.Elapsed.TotalSeconds)
            }
            if ((Get-FreeSpace $WorkDirectory) -lt 30) { throw '30 Go libres nécessaires' }
            $script:media = Mount-Iso $Image
            $source = Get-ChildItem -LiteralPath "${media}sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1 -ExpandProperty FullName
            $used = [IO.DriveInfo]::GetDrives().Name
            $letter = [char[]] (90..72) | Where-Object { $used -notcontains "${_}:\" } | Select-Object -First 1
            if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force }
            Invoke-Diskpart @("create vdisk file=`"$disk`" maximum=61440 type=expandable")
            $null = Mount-DiskImage -ImagePath $disk -Access ReadWrite -NoDriveLetter
            foreach ($attempt in 1..40) { if ($null -ne ($number = (Get-DiskImage -ImagePath $disk).Number)) { break }; Start-Sleep -Milliseconds 500 }
            # La partition EFI reste vide : « host repair boot » la remplira.
            Invoke-Diskpart @(
                "select disk $number", 'attributes disk clear readonly noerr', 'online disk noerr', 'convert gpt'
                'create partition efi size=260', 'format quick fs=fat32', 'create partition primary', 'format quick fs=ntfs', "assign letter=$letter"
            )
            $clock = [Diagnostics.Stopwatch]::StartNew()
            $root = "${letter}:\"
            Expand-WindowsImage -ImagePath $source -Index $Index -ApplyPath $root | Out-Null
            Write-Host ('{0}, index {1}, appliquée en {2:N0} s' -f $source, $Index, $clock.Elapsed.TotalSeconds)
            $null = Get-PSDrive -PSProvider FileSystem
            $null = [IO.Directory]::CreateDirectory("${root}ntlike-essai-a-retirer")
            $script:app = Get-AppxProvisionedPackage -Path $root | Where-Object DisplayName -notmatch 'VCLibs|UI\.Xaml|NET\.Native|WindowsAppRuntime|Store|Installer' | Select-Object -First 1 -ExpandProperty DisplayName
            # Sans rien qui en dépende.
            $script:offFeature = Get-WindowsOptionalFeature -Path $root | Where-Object { $_.FeatureName -in 'SmbDirect', 'WorkFolders-Client' -and "$($_.State)" -eq 'Enabled' } | Select-Object -First 1 -ExpandProperty FeatureName
            $script:offCapability = Get-WindowsCapability -Path $root | Where-Object { $_.Name -match '^(App\.StepsRecorder|MathRecognizer|OpenSSH\.Client)~' -and "$($_.State)" -eq 'Installed' } | Select-Object -First 1 -ExpandProperty Name
            # Un service que cette image a, et qu'elle ne désactive pas ; une édition sans bureau n'a aucune application.
            $list = @(Get-ServiceList $root)
            $script:stopped = 'MapsBroker', 'DiagTrack', 'Spooler' | Where-Object { $name = $_; $list | Where-Object { $_.Name -eq $name -and $_.Start -ne 4 } } | Select-Object -First 1
            Write-Host "À retirer : $app, $offCapability ; à désactiver : $offFeature, $stopped"
            if (-not $stopped) { throw 'aucun service à désactiver dans cette image' }
            $script:before = Get-RemovableList $root
            Disconnect-Disk
            $script:offline = Write-Preset 'eteint' @{
                components = @{
                    removePaths = @('ntlike-essai-a-retirer'); removeAppx = @($app | Where-Object { $_ })
                    removeCapabilities = @($offCapability | Where-Object { $_ }); disableFeatures = @($offFeature | Where-Object { $_ })
                }
                services = @{ changes = @(@{ name = $stopped; startMode = 'disabled' }) }
                registry = @{ tweaks = @('system.enable-long-paths', 'shell.taskbar-clock-seconds') }
            }
        }

        # Avant toute correction : DISM peut refuser cette analyse à une image dont des opérations attendent.
        Invoke-Part 'Windows éteint : magasin de composants' {
            $kinds = @('store') + @(if ($Full) { 'files' })
            $found = @{}
            foreach ($entry in Read-Answer (Confirm-Host 'Vérification' (@('repair') + $kinds + @('--check', '--json', '--target', $disk)) 0, 10)) {
                $found[$entry.kind] = $entry
                Write-Host ('  {0} : {1}, {2} {3}' -f $entry.kind, $entry.state, $entry.text, ($entry.details -join ' ; '))
            }
            Confirm-Detached 'Disque détaché après la vérification' $disk
            $root = Connect-Disk
            try { $state = "$((Repair-WindowsImage -Path $root -CheckHealth).ImageHealthState)" } finally { Disconnect-Disk }
            Confirm-Equal 'Magasin de composants : comme DISM' ($state -eq 'Healthy') ($found.store.state -eq 'healthy')
            if ($Full) { Confirm-Equal 'Fichiers système : intacts' 'healthy' $found.files.state }
        } -Possible ($null -ne $offline)

        Invoke-Part 'Windows éteint : comparer et corriger' {
            $mark = Get-DiskMark
            $run = Confirm-Host 'Différences trouvées' @('check', $offline, '--json', '--target', $disk) 10
            $wanted = @('components/present ntlike-essai-a-retirer', "services/different $stopped", 'settings/different Activer les chemins longs', "settings/different Afficher les secondes dans l'horloge (Nouveaux comptes)")
            $wanted += @(if ($app) { "components/present $app" }) + @(if ($offCapability) { "components/present $offCapability" }) + @(if ($offFeature) { "features/different $offFeature" })
            Confirm-Same 'Ces différences, et rien d''autre' $wanted (Get-Difference $run)
            Confirm-Equal "Comparer n'écrit rien dans le disque virtuel" $mark (Get-DiskMark)
            Confirm-Detached 'Disque détaché après la comparaison' $disk
            Confirm-Apply 'Correction' @('apply', $offline, '--target', $disk) 0
            Confirm-Detached 'Disque détaché après la correction' $disk
            $root = Connect-Disk
            try {
                Confirm-Equal 'Dossier retiré' $false ([IO.Directory]::Exists("${root}ntlike-essai-a-retirer"))
                if ($app) { Confirm-Equal "$app : retirée, d'après DISM" 0 @(Get-AppxProvisionedPackage -Path $root | Where-Object DisplayName -eq $app).Count }
                # « Staged » et « Removed » : Windows garde les fichiers, ou le nom, d'un composant retiré.
                if ($offCapability) { $state = "$((Get-WindowsCapability -Path $root -Name $offCapability).State)"; Confirm-That "$offCapability : retiré, d'après DISM" { $state -in 'NotPresent', 'UninstallPending', 'Staged', 'Removed' } $state }
                if ($offFeature) { $state = "$((Get-WindowsOptionalFeature -Path $root -FeatureName $offFeature).State)"; Confirm-That "$offFeature : désactivée, d'après DISM" { $state -in 'Disabled', 'DisablePending' } $state }
                Confirm-Equal "$stopped désactivé" 4 (Get-ServiceList $root | Where-Object Name -eq $stopped).Start
                Confirm-Equal 'Chemins longs' 1 (Use-Hive $root 'SYSTEM' { param($Root) Get-RegistryValue $Root ('ControlSet{0:000}\Control\FileSystem' -f (Get-RegistryValue $Root 'Select' 'Current')) 'LongPathsEnabled' })
                Confirm-Equal "Secondes dans l'horloge des nouveaux comptes" 1 (Get-DefaultUserValue $root 'Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' 'ShowSecondsInSystemClock')

                # Une fonctionnalité désactivée emporte ses services et ses tâches.
                $after = Get-RemovableList $root
                $script:gone = @($before | Where-Object { $after -notcontains $_ })
                Write-Host "Partis avec eux : $($gone -join ' ; ')"
            }
            finally { Disconnect-Disk }
            $null = Confirm-Host 'Conforme' @('check', $offline, '--target', $disk)
        } -Possible ($null -ne $offline)

        Invoke-Part 'Windows éteint : démarrage' {
            $files = 'EFI\Microsoft\Boot\bootmgfw.efi', 'EFI\Microsoft\Boot\BCD'
            $found = Read-Answer (Confirm-Host 'Démarrage absent : trouvé' @('repair', 'boot', '--check', '--json', '--target', $disk) 10)
            Confirm-Same 'Fichiers absents : nommés' @($files | ForEach-Object { "Absent : $_" }) (Get-JsonValue $found 'details')
            Confirm-Apply 'Démarrage réécrit' @('repair', 'boot', '--target', $disk) 0
            $null = Connect-Disk
            try {
                $efi = (Get-Partition -DiskNumber (Get-DiskImage -ImagePath $disk).Number | Where-Object GptType -eq '{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}' | Get-Volume).Path
                $written = @($files | Where-Object { [IO.File]::Exists("$efi$_") })
                Confirm-Same 'Fichiers de démarrage écrits' $files $written
                if ($written.Count -lt 2) { return }
                $store = Join-Path $WorkDirectory 'BCD'
                [IO.File]::Copy("$efi$($files[1])", $store, $true)
                $text = Invoke-Native "$system32\bcdedit.exe" @('/store', $store, '/enum', 'all')
                Confirm-That 'Magasin de démarrage : chargeur de Windows' { $text -match '\\Windows\\system32\\winload\.efi' } $text
            }
            finally { Disconnect-Disk }
            $null = Confirm-Host 'Démarrage présent' @('repair', 'boot', '--check', '--target', $disk)
        } -Possible ($null -ne $offline)

        Invoke-Part "Windows éteint : preset repris d'après l'image" {
            if (-not (Test-Path -LiteralPath "${media}sources\install.wim")) { Add-Check 'Preset repris' 'IGNORE' "install.esd : l'image ne se monte pas"; return }
            $file = Join-Path $WorkDirectory 'repris.ntlike.json'
            if ((Confirm-Host 'Preset repris' @('draft', $media, '-o', $file, '--force', '--target', $disk)).Code) { return }
            $taken = [IO.File]::ReadAllText($file) | ConvertFrom-Json
            $lists = 'components.removeAppx', 'components.removeSystemApps', 'components.removeCapabilities', 'components.disableFeatures', 'components.removeTasks', 'components.disableTasks', 'features.enableFeatures', 'features.addCapabilities', 'services.remove', 'registry.tweaks'
            $read = @(foreach ($list in $lists) { Get-JsonValue $taken $list | Where-Object { $_ } | ForEach-Object { "$list $_" } }) + @(Get-JsonValue $taken 'services.changes' | Where-Object { $_ } | ForEach-Object { "services.changes $($_.name) $($_.startMode)" })
            Confirm-Same "Ce que l'essai a changé, et rien d'autre" (@($(if ($app) { "components.removeAppx $app" }), $(if ($offCapability) { "components.removeCapabilities $offCapability" }), $(if ($offFeature) { "components.disableFeatures $offFeature" }), "services.changes $stopped disabled", 'registry.tweaks shell.taskbar-clock-seconds', 'registry.tweaks system.enable-long-paths') + $gone) $read
            $null = Confirm-Program 'Preset repris : valide' @('validate', $file)
            Remove-Item -LiteralPath $disk -Force
        } -Possible ($null -ne $offline)

        Invoke-Part "Contrôle d'une mise à niveau" {
            $source = Get-ChildItem -LiteralPath "${media}sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1 -ExpandProperty FullName
            $images = @(Get-WindowsImage -ImagePath $source | ForEach-Object { Get-WindowsImage -ImagePath $source -Index $_.ImageIndex })
            $null = Dismount-DiskImage -ImagePath $Image
            $run = Confirm-Host 'Support contrôlé' @('upgrade', $Image, '--check', '--json') 0, 10
            $found = Read-Answer $run
            foreach ($finding in $found.findings) { Write-Host ('  {0} : {1} ({2})' -f $finding.severity, $finding.text, (Get-JsonValue $finding 'detail')) }
            $chosen = $images | Where-Object EditionId -eq $found.edition | Select-Object -First 1
            Confirm-Equal 'Édition et version du support' "$($chosen.EditionId) $($chosen.Version -replace '^10\.0\.')" "$($found.edition) $($found.version)"
            Confirm-Equal 'Version de départ' $computer.version $found.from
            Confirm-Equal "Blocage : code 10, seulement avec une erreur" "$($run.Code -eq 10)" "$([bool] ($found.findings | Where-Object severity -eq 'error'))"
            Confirm-Equal 'Autre édition : signalée' ($chosen.EditionId -ne $computer.edition) ([bool] ($found.findings | Where-Object text -eq "Support $($chosen.EditionId), Windows $($computer.edition)"))
            $languages = @($chosen.Languages | ForEach-Object { ("$_" -split '[ (]')[0] })
            Confirm-Equal 'Autre langue : refusée' ($languages -notcontains $computer.language) ([bool] ($found.findings | Where-Object { $_.severity -eq 'error' -and $_.text -eq "Support $($languages -join ', '), Windows $($computer.language)" }))
            Confirm-Detached 'ISO refermée' $Image
        } -Possible ("$media" -and $null -ne $computer)
    }

    if ($Full) {
        Invoke-Part 'Fichiers système' {
            $file = Join-Path $system32 'winver.exe'
            $sum = (Get-FileHash -LiteralPath $file).Hash
            # Le magasin de composants garde le bon fichier : un autre prend sa place, sans toucher à celui auquel il était lié.
            $null = Invoke-Native "$system32\takeown.exe" @('/f', $file)
            $null = Invoke-Native "$system32\icacls.exe" @($file, '/grant', '*S-1-5-32-544:F')
            [IO.File]::Delete($file)
            [IO.File]::WriteAllText($file, 'essai')
            $run = Confirm-Host 'Dégât trouvé' @('repair', 'store', 'files', '--check', '--json') 10
            $found = @{}
            foreach ($entry in Read-Answer $run) {
                $found[$entry.kind] = $entry
                Write-Host ('  {0} : {1}, {2} {3}' -f $entry.kind, $entry.state, $entry.text, ($entry.details -join ' ; '))
            }
            Confirm-That 'SFC : fichier nommé' { $found.files.state -eq 'damaged' -and "$($found.files.details)" -match 'winver\.exe' } "$($found.files.text) : $($found.files.details -join ' ; ')"
            Confirm-Equal 'Magasin de composants : comme DISM' ("$((Repair-WindowsImage -Online -CheckHealth).ImageHealthState)" -eq 'Healthy') ($found.store.state -eq 'healthy')
            Confirm-Apply 'Réparation' @('repair', 'files')
            Confirm-Equal "Fichier d'origine retrouvé" $sum (Get-FileHash -LiteralPath $file).Hash
        }
    }
}
finally {
    Write-Section 'Nettoyage'
    $steps = [ordered]@{
        'Téléchargement' = { if ($download) { Remove-Job $download -Force } }
        "Éléments d'essai" = { Clear-TestItem }
        'Tâche des retraits' = { Get-ScheduledTask -TaskPath '\NTLike\' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false }
        'Valeurs de registre' = { foreach ($hive in $machine, $user) { $hive.DeleteSubKeyTree($key, $false) } }
        'Image' = { if ($Image -and (Get-DiskImage -ImagePath $Image).Attached) { $null = Dismount-DiskImage -ImagePath $Image } }
        'Disque virtuel' = { Disconnect-Disk; if (Test-Path -LiteralPath $disk) { Remove-Item -LiteralPath $disk -Force } }
    }
    foreach ($name in $steps.Keys) { try { & $steps[$name] } catch { Write-Host "$name : $($_.Exception.Message)" } }
    Clear-Work @($space)
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'installe'))
