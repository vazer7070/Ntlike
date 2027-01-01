<#
.SYNOPSIS
  Compose deux images Windows en une demande chacune, tue une mise à jour au milieu et la reprend, puis les redemande. Une ligne par contrôle.
.DESCRIPTION
  Du plus court au plus long ; une partie en échec n'arrête que celles qui en dépendent. DISM relit chaque image.
  1. Sans image : une composition gardée, relue, refusée faute d'image de départ, puis supprimée.
  2. Catalogue Microsoft Update : ce qui serait ajouté à l'ISO, la mise à jour cumulative demandée par son numéro KB, un numéro inconnu.
  3. L'install.wim de l'ISO, seul, composé en WIM tel que publié.
  4. Un preset et le numéro KB du niveau de l'image ajoutés à cette composition, dont la mise à jour est tuée au milieu : l'image précédente
     reste, une autre construction est refusée, la même demande reprend et remplace l'image.
  5. L'ISO à jour en une demande : install.wim, WinRE, boot.wim et programme d'installation.
  6. Les deux redemandées avec --all --if-newer : rien à faire, images intactes.
  Sur deux processeurs : une heure et quart avec -Quick, deux heures avec -DiscOnly, deux à trois heures sans (estimations). 80 Go libres, 60
  avec -Quick. Console administrateur.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows, ou son adresse https.
.PARAMETER Quick
  L'ISO reçoit les mises à jour de .NET, de WinRE et du programme d'installation, sans la cumulative : 4 à 5 Go, et plus d'une heure de DISM.
.PARAMETER DiscOnly
  Sans les parties 3 et 4, qu'un essai avec -Quick a déjà réussies : il reste l'ISO, avec la cumulative.
.PARAMETER TimeLimit
  Minutes données à l'essai. Une partie qui ne peut plus y finir n'est pas commencée, une composition qui les dépasse est arrêtée : l'essai
  dit ce qu'il a vu avant que son ordinateur soit repris.
.EXAMPLE
  .\Test-Compose.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_French_x64.iso -WorkDirectory D:\composition
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [int] $Index = 1,
    [string] $WorkDirectory = 'D:\ntlike-composition',
    [string] $ReportDirectory = 'D:\ntlike\rapport',
    [switch] $Quick,
    [switch] $DiscOnly,
    [int] $TimeLimit = 220
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
$workspace = Join-Path $WorkDirectory 'espace'
$mount = Join-Path $WorkDirectory 'montage'
$departure = Join-Path $WorkDirectory 'depart\install.wim'
$smaller = Join-Path $WorkDirectory 'petites.ntlike.json'
$lighter = Join-Path $WorkDirectory 'allege.ntlike.json'
$temporary = $workspace, $mount, (Split-Path -Parent $departure), $smaller, $lighter
$apps = 'Microsoft.WindowsCalculator', 'Microsoft.MicrosoftSolitaireCollection', 'Microsoft.BingWeather', 'Microsoft.WindowsAlarms', 'Microsoft.GetHelp'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null

# Ce que les parties se laissent.
$script:published = $null                    # image de départ, lue par DISM : édition, version, langue, date, état du fichier
$script:level = ''                           # numéro KB de son niveau
$script:titles = @()                         # titres des mises à jour annoncées, tels que le catalogue les donne
$script:first = $script:second = $null       # WIM tel que publié, puis repris : ce qu'en dit NTLike, ce qu'en lit DISM
$script:stopped = $null                      # journal de la construction tuée
$script:disc = $null                         # ISO à jour
$script:onDisc = $script:onFile = @()        # image de départ et édition demandées à NTLike : l'ISO, ou l'install.wim seul

# --- Temps, fichiers ---

# Une partie que la limite empêche de finir est un échec : sans elle, l'essai ne prouve pas ce qu'il annonce.
function Test-Time([string] $Title, [int] $Needed) {
    $passed = $script:Clock.Elapsed.TotalMinutes
    if ($passed + $Needed -le $TimeLimit) { return $true }
    Add-Check $Title 'ECHEC' ('{0:N0} min passées, {1} nécessaires, {2} au plus' -f $passed, $Needed, $TimeLimit)
    $false
}

# Taille, date, et empreinte des deux bouts : un fichier de 6 Go se lit en entier en une minute, et ce qui le remplace n'a ni la même date ni
# le même en-tête.
function Get-FileState([string] $File) {
    $item = Get-Item -LiteralPath $File -Force
    $stream = [IO.File]::Open($item.FullName, 'Open', 'Read', 'ReadWrite, Delete')
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $ends = foreach ($start in 0, [Math]::Max([long]0, $stream.Length - 1MB)) {
            $bytes = New-Object byte[] ([int] [Math]::Min([long]1MB, $stream.Length))
            $null = $stream.Seek($start, 'Begin')
            $read = 0
            while ($read -lt $bytes.Length -and ($count = $stream.Read($bytes, $read, $bytes.Length - $read)) -gt 0) { $read += $count }
            [BitConverter]::ToString($hash.ComputeHash($bytes), 0, 8) -replace '-'
        }
    }
    finally { $stream.Close(); $hash.Dispose() }
    '{0} {1:o} {2}' -f $item.Length, $item.LastWriteTimeUtc, ($ends -join ' ')
}

# --- NTLike ---

# Réponse JSON d'une commande courte. Code 8 : une source de Microsoft ne répond pas, ce qui lui arrive ; la même demande, un peu plus tard.
function Read-Answer([string[]] $Arguments, [switch] $Again) {
    $answer = Invoke-Program ($Arguments + @('--workspace', $workspace, '--json'))
    if ($answer.Code -eq 8 -and -not $Again) { Start-Sleep -Seconds 60; return Read-Answer $Arguments -Again }
    ConvertTo-Answer $answer.Code $answer.Text
}

function ConvertTo-Answer($Code, [string] $Text) {
    $result = $null
    try { $result = $Text | ConvertFrom-Json } catch { Write-Host $Text }
    if ($result -and $Code -ne 0) { Write-Host "  $(Get-JsonValue $result 'error') $(Get-JsonValue $result 'detail')" }
    [pscustomobject]@{ Code = $Code; Result = $result }
}

# Code de sortie, état, première erreur : « 0 built », « 3 refused NTL-CMP-009 ».
function Get-State($Answer) {
    $problem = Get-JsonValue $Answer.Result 'issues' | Where-Object severity -eq 'error' | Select-Object -First 1 | ForEach-Object code
    "$($Answer.Code) $(Get-JsonValue $Answer.Result 'state') $problem".Trim()
}

# Ce qu'une réponse annonce : mises à jour et taille, puis remarques.
function Show-Answer($Answer) {
    foreach ($item in Get-JsonValue $Answer.Result 'items') { Write-Host ('  {0} : {1}{2}' -f $item.kind, $item.name, $(if (Get-JsonValue $item 'size') { ', {0:N2} Go' -f ($item.size / 1GB) })) }
    foreach ($issue in Get-JsonValue $Answer.Result 'issues') { Write-Host "  $($issue.code) : $($issue.message)" }
}

# Numéro KB de la mise à jour cumulative qu'une réponse annonce ; vide si l'image l'a déjà.
function Get-Cumulative($Answer) {
    "$(Get-JsonValue $Answer.Result 'items' | Where-Object kind -eq 'update' | ForEach-Object { [regex]::Match($_.name, '^KB\d+(?= \(mise à jour cumulative\))').Value })".Trim()
}

# Numéro KB de celle que l'image a déjà, d'après une réponse.
function Get-Present($Answer) {
    Get-JsonValue $Answer.Result 'issues' | Where-Object code -eq 'NTL-UPD-030' | ForEach-Object { [regex]::Match($_.message, 'KB\d+(?= \(mise à jour cumulative\))').Value } |
        Where-Object { $_ } | Select-Object -First 1
}

# Titres que le catalogue donne à ce qui sera téléchargé : « 2026-12 Cumulative Update for Windows 11, version 25H2 … (KB5143899) (26200.10253) ».
function Get-Title($Answer) {
    Get-JsonValue $Answer.Result 'issues' | Where-Object code -eq 'NTL-UPD-023' | ForEach-Object { "$(Get-JsonValue $_ 'detail')" -split '\r?\n' } | Where-Object { $_ }
}

# Celui d'une mise à jour nommée par NTLike : « KB5143899 (mise à jour cumulative) » ; vide s'il n'a pas été vu.
function Find-Title([string] $Name) { "$($script:titles | Where-Object { $_ -match "\($($Name.Split(' ')[0])\)" } | Select-Object -First 1)" }

# Compose une image, en montrant ce que NTLike dit au fur et à mesure. Avec une étape, tue NTLike, lui seul, quelques secondes après qu'elle a
# commencé ; passé le temps donné à l'essai, l'arrête de même.
function Invoke-Compose([string] $Label, [string[]] $Arguments, [string] $CutStep, [double] $CutAfter = 3, [switch] $Again) {
    $all = @('compose', 'build') + $Arguments + @('--workspace', $workspace, '--json')
    Write-Host ('> ntlike {0}' -f ($all -join ' '))
    $start = New-Object Diagnostics.ProcessStartInfo (Convert-Path -LiteralPath $Program), (@($all | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = $script:Utf8
    $free = $least = Get-FreeSpace $WorkDirectory
    $since = $null; $cut = ''
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $begun = $process.StartTime
    # Sa réponse va sur une sortie, ce qu'il fait sur l'autre.
    $reply = $process.StandardOutput.ReadToEndAsync()
    $line = $process.StandardError.ReadLineAsync()
    try {
        while (-not $cut -and -not $process.WaitForExit(300)) {
            while ($line.IsCompleted -and $null -ne $line.Result) { Write-Host "  $($line.Result)"; $line = $process.StandardError.ReadLineAsync() }
            $least = [Math]::Min($least, (Get-FreeSpace $WorkDirectory))
            if ($script:Clock.Elapsed.TotalMinutes -gt $TimeLimit) { $cut = "limite de $TimeLimit min" }
            if ($cut -or -not $CutStep) { continue }
            # NTLike remplace son journal pendant qu'il est lu : la lecture suivante sera la bonne.
            try { $journal = Get-Journal $workspace } catch { continue }
            if ((Get-JsonValue $journal 'processId') -ne $process.Id) { continue }
            $running = "$($journal.steps | Where-Object state -eq 'running' | Select-Object -First 1 | ForEach-Object id)"
            if ($running -notmatch $CutStep) { continue }
            if ($null -eq $since) { $since = $watch.Elapsed.TotalSeconds }
            if ($watch.Elapsed.TotalSeconds - $since -ge $CutAfter) { $cut = $running }
        }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill() }
        $null = $process.WaitForExit(30000)
        # Un programme que NTLike avait lancé peut tenir ses sorties : elles ne sont pas attendues sans fin.
        while ($line.Wait(2000) -and $null -ne $line.Result) { Write-Host "  $($line.Result)"; $line = $process.StandardError.ReadLineAsync() }
    }
    $text = if ($reply.Wait($(if ($cut) { 2000 } else { 30000 }))) { $reply.Result } else { '' }
    [IO.File]::WriteAllText((Join-Path $ReportDirectory "composition-$Label.json"), $text, $script:Utf8)
    $code = if ($cut) { 'arrêtée' } else { $process.ExitCode }
    Write-Host ('code {0}, {1:N1} min, {2:N0} Go pris au plus' -f $code, $watch.Elapsed.TotalMinutes, ($free - $least))
    if ($code -eq 8 -and -not $Again) { Start-Sleep -Seconds 60; return Invoke-Compose $Label $Arguments $CutStep $CutAfter -Again }
    $answer = ConvertTo-Answer $code $text
    Add-Member -InputObject $answer -NotePropertyMembers @{ Cut = $cut; Begun = $begun; Minutes = $watch.Elapsed.TotalMinutes }
    $answer
}

# Après une composition, Windows ne doit plus rien tenir d'elle.
function Confirm-Released([string] $When) {
    Confirm-Equal "$When : aucune image montée" '' (@(Get-MountUnder $workspace | ForEach-Object Path) -join ', ')
    Confirm-Equal "$When : aucune ruche chargée" '' (@(Get-HiveUnder $workspace) -join ', ')
}

# --- Images, lues par DISM ---

# Paquets de mise à jour d'une image montée, installés ou à finir au premier démarrage, chacun avec son état.
function Get-UpdatePackage([string] $Path) {
    Get-WindowsPackage -Path $Path | Where-Object { $_.PackageName -like 'Package_for_*' -and "$($_.PackageState)" -in 'Installed', 'InstallPending' } | Sort-Object PackageName
}

# Version la plus haute d'une famille de paquets : « Package_for_RollupFix~31bf3856ad364e35~amd64~~26100.6584.1.20 ».
function Get-PackageVersion([string[]] $Packages, [string] $Family) {
    $Packages | Where-Object { $_ -like "Package_for_$Family*" } | ForEach-Object { [Version] $_.Split('~')[-1] } | Sort-Object | Select-Object -Last 1
}

# Ce qu'une liste n'a plus (-) et ce qu'elle a en plus (+).
function Compare-List([string[]] $Before, [string[]] $After) {
    $Before | Where-Object { $After -notcontains $_ } | ForEach-Object { "- $_" }
    $After | Where-Object { $Before -notcontains $_ } | ForEach-Object { "+ $_" }
}

# Paquets changés depuis l'image de départ, celui de .NET Framework mis à part.
function Compare-Package($Content) { Compare-List @($script:published.Packages -notlike '*DotNetRollup*') @($Content.Packages -notlike '*DotNetRollup*') }

# Mise à jour dont DISM doit voir l'effet. Une image du même mois, ou plus récente, peut déjà l'avoir et rester la même : NTLike ne l'apprend
# qu'en l'ajoutant.
function Confirm-Added([string] $Name, [string] $Place, [bool] $IsNew, [bool] $IsSame, [string] $Detail) {
    $month = [regex]::Match((Find-Title $Name), '^\d{4}-\d\d').Value
    $isOld = $month -and [DateTime]::ParseExact($month, 'yyyy-MM', [Globalization.CultureInfo]::InvariantCulture) -le $script:published.Date
    if ($IsSame -and $isOld) { Add-Check "$Name : $Place" 'IGNORE' "déjà dans l'image de départ : $Detail" } else { Confirm-That "$Name : $Place" { $IsNew } $Detail }
}

# Une lecture impossible est un échec, et n'empêche pas les autres.
function Read-Safely([string] $What, [scriptblock] $Read) { try { & $Read } catch { Add-Check "Lecture de l'image : $What" 'ECHEC' $_.Exception.Message } }

# Lit une image sans rien y écrire : en-tête, noyau, paquets, applications, construction que NTLike y a inscrite, puis paquets de WinRE, copié
# hors de l'image pour être monté.
function Read-Composed([string] $File, [int] $ImageIndex, [string] $Name) {
    $header = Get-WindowsImage -ImagePath $File -Index $ImageIndex
    $folder = Join-Path $mount $Name
    $recovery = "$folder-winre.wim"
    Mount-Install $File $ImageIndex $folder -ReadOnly
    try {
        $held = @(Get-UpdatePackage $folder)
        $content = [pscustomobject]@{
            Edition = "$($header.EditionId)"
            Language = "$(@($header.Languages) | Select-Object -First 1)" -replace '\s.*$'
            Version = '{0}.{1}' -f ([Version] $header.Version).Build, $header.SPBuild
            Date = $header.CreatedTime, $header.ModifiedTime | Sort-Object | Select-Object -Last 1
            Kernel = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $folder 'Windows\System32\ntoskrnl.exe')).FilePrivatePart
            Packages = @($held | ForEach-Object PackageName)
            Pending = @($held | Where-Object { "$($_.PackageState)" -eq 'InstallPending' } | ForEach-Object PackageName)
            Apps = @(Get-AppxProvisionedPackage -Path $folder | ForEach-Object DisplayName | Sort-Object)
            Build = "$(Read-Safely "construction inscrite ($Name)" { Get-BuildIdentity $folder })"
            HasRecovery = $false
            Recovery = @()
        }
        $repair = @(Read-Safely "WinRE ($Name)" {
            [IO.File]::Copy((Join-Path $folder 'Windows\System32\Recovery\Winre.wim'), $recovery, $true)
            [IO.File]::SetAttributes($recovery, 'Normal')
            Mount-Install $recovery 1 "$folder-winre" -ReadOnly
            try { Get-UpdatePackage "$folder-winre"; $content.HasRecovery = $true } finally { Dismount-Install }
            Write-Host "  révision de WinRE : $((Get-WindowsImage -ImagePath $recovery -Index 1).SPBuild)"
            Remove-Item -LiteralPath $recovery -Force
        })
        $content.Recovery = @($repair | ForEach-Object PackageName)
    }
    finally { Dismount-Install }
    Write-Host ('  {0} {1} {2} du {3:yyyy-MM-dd}, noyau {4}, {5} applications, construction « {6} »' -f $content.Edition, $content.Language, $content.Version, $content.Date, $content.Kernel, $content.Apps.Count, $content.Build)
    foreach ($package in $held) { Write-Host "  install.wim : $($package.PackageName), $($package.PackageState)" }
    foreach ($package in $repair) { Write-Host "  WinRE : $($package.PackageName), $($package.PackageState)" }
    $content
}

# Fichiers d'un support : leur chemin, et la version des programmes de « sources ».
function Get-MediaFile([string] $Root) {
    $files = @{}
    foreach ($path in [IO.Directory]::GetFiles($Root, '*', 'AllDirectories')) {
        $relative = $path.Substring($Root.Length)
        $files[$relative] = if ($relative -match '^sources\\[^\\]+\.(dll|exe)$') {
            $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
            New-Object Version $version.FileMajorPart, $version.FileMinorPart, $version.FileBuildPart, $version.FilePrivatePart
        }
    }
    $files
}

try {
    Clear-Work $temporary
    Assert-Program

    Invoke-Part 'Compositions, sans image' {
        [IO.File]::WriteAllText($smaller, ([ordered]@{ schemaVersion = 1; name = 'Petites'; updates = [ordered]@{ online = [ordered]@{ kinds = @('dotNet', 'safeOS', 'setupDynamicUpdate') } } } | ConvertTo-Json -Depth 5), $script:Utf8)
        [IO.File]::WriteAllText($lighter, ([ordered]@{ schemaVersion = 1; name = 'Allégé'; components = [ordered]@{ removeAppx = $apps } } | ConvertTo-Json -Depth 5), $script:Utf8)
        foreach ($file in $smaller, $lighter) { $null = Confirm-Program "ntlike validate $(Split-Path -Leaf $file)" @('validate', $file) }
        $absent = Join-Path $WorkDirectory 'absente.iso'
        $kept = Read-Answer @('compose', 'set', 'Réglages', '--source', $absent, '--edition', '1', '--language', 'fr-FR', '--updates', 'none', '--format', 'wim')
        Confirm-Equal 'Composition gardée' '0 Réglages' "$($kept.Code) $(Get-JsonValue $kept.Result 'name')"
        $shown = (Read-Answer @('compose', 'show', 'Réglages')).Result
        Confirm-Equal 'Choix relus' "$absent, 1, fr-FR, asPublished, wim" (@('source', 'editions', 'languages', 'updates', 'result' | ForEach-Object { Get-JsonValue $shown "definition.$_" }) -join ', ')
        Confirm-Equal "Refusée sans son image de départ" '3 refused NTL-CMP-009' (Get-State (Read-Answer @('compose', 'build', 'Réglages', '--what-if')))
        Confirm-Equal 'Seule dans la liste' 'Réglages' (@((Read-Answer @('compose', 'list')).Result | ForEach-Object { Get-JsonValue $_ 'name' }) -join ', ')
        $null = Confirm-Program 'Composition supprimée' @('compose', 'delete', 'Réglages', '--yes', '--workspace', $workspace)
        Confirm-Equal 'Puis inconnue' 2 (Read-Answer @('compose', 'show', 'Réglages')).Code
    }

    if ($Image -match '^https://') {
        $local = Join-Path $WorkDirectory 'source.iso'
        Save-Download $Image $local
        $Image = $local
    }
    Assert-Input
    $origin = Get-FileState $Image

    Invoke-Part 'Image de départ' {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $departure) | Out-Null
        $number = Copy-InstallImage $Image $Index $departure
        # Un fichier copié d'une ISO est souvent en lecture seule.
        [IO.File]::SetAttributes($departure, 'ReadOnly')
        $script:published = Read-Composed $departure $number 'depart'
        Add-Member -InputObject $script:published -NotePropertyName Stamp -NotePropertyValue (Get-FileState $departure)
        Confirm-None 'Applications que le preset retire, dans cette image' @($apps | Where-Object { $script:published.Apps -notcontains $_ }) $apps.Count 'applications'
        $script:onDisc = @('--source', $Image, '--edition', "$Index", '--language', $script:published.Language)
        $script:onFile = @('--source', $departure, '--edition', "$number", '--language', $script:published.Language, '--format', 'wim')
    }

    Invoke-Part 'Catalogue Microsoft Update' -Possible ($null -ne $script:published) {
        $ask = @('compose', 'build', 'À jour') + $script:onDisc + '--what-if'
        $latest = Read-Answer $ask
        Show-Answer $latest
        Confirm-Equal 'Dernières mises à jour' '0 planned' (Get-State $latest)
        if ($latest.Code -ne 0) { return }
        $script:titles = @(Get-Title $latest)
        $number = Get-Cumulative $latest
        if ($number) {
            $same = Read-Answer ($ask + @('--updates', $number))
            Confirm-Equal 'La mise à jour cumulative demandée par son numéro' "0 planned $number" "$(Get-State $same) $(Get-Cumulative $same)"
        }
        # Sans elle, une recherche qui ne trouve rien passerait pour une image à jour.
        elseif ($there = Get-Present $latest) { Add-Check 'La mise à jour cumulative demandée par son numéro' 'IGNORE' "l'ISO a déjà la dernière, $there" }
        else { Add-Check 'La mise à jour cumulative demandée par son numéro' 'ECHEC' "ni annoncée, ni déjà dans l'ISO" }
        Confirm-Equal 'Numéro absent du catalogue refusé' '3 refused NTL-CMP-006' (Get-State (Read-Answer ($ask + @('--updates', 'KB1234567'))))
        # Le numéro du niveau de l'image, demandé par son build : sa composition ne reçoit pas de mise à jour cumulative, mais les autres mises à
        # jour de cette date. Microsoft retire du catalogue les plus anciennes.
        $own = Read-Answer (@('compose', 'build', 'Postes') + $script:onFile + @('--updates', $script:published.Version, '--what-if'))
        Show-Answer $own
        Confirm-Equal 'Simulations : rien de téléchargé' '' (@(Get-ChildItem -LiteralPath (Join-Path $workspace 'Updates') -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', ')
        if ((Get-State $own) -eq '3 refused NTL-CMP-006') { Add-Check "Build de l'image, demandé par son numéro" 'IGNORE' "$($script:published.Version) n'est pas au catalogue"; return }
        $script:level = "$(Get-Present $own)"
        Confirm-That "Build de l'image, demandé par son numéro : déjà là" { (Get-State $own) -eq '0 planned' -and $script:level -and -not (Get-Cumulative $own) } "$(Get-State $own), $($script:published.Version) = $($script:level)"
    }

    if (-not $DiscOnly) {
        Invoke-Part "WIM composé d'un WIM" -Possible ($null -ne $script:published) {
            if (-not (Test-Time "WIM composé d'un WIM" 8)) { return }
            $ask = @('Postes') + $script:onFile
            Confirm-Equal "D'un install.wim seul, pas d'ISO" '3 refused NTL-CMP-012' (Get-State (Read-Answer (@('compose', 'build') + $ask + @('--format', 'iso', '--updates', 'none', '--what-if'))))
            $answer = Invoke-Compose 'postes' ($ask + @('--updates', 'none', '--yes'))
            Show-Build $workspace ($answer.Code -ne 0)
            Confirm-Equal 'WIM construit' '0 built' (Get-State $answer)
            if ($answer.Code -ne 0) { return }
            $script:first = $answer.Result
            Confirm-Equal 'Image de départ intacte' $script:published.Stamp (Get-FileState $departure)
            $content = Read-Composed $answer.Result.image 1 'postes'
            Confirm-Equal "Construction inscrite dans l'image" (Get-Journal $workspace).id $content.Build
            Confirm-Equal 'Même édition, même langue, même version' "$($script:published.Edition) $($script:published.Language) $($script:published.Version)" "$($content.Edition) $($content.Language) $($content.Version)"
            Confirm-None "Mêmes paquets que l'image de départ, WinRE compris" (@(Compare-List $script:published.Packages $content.Packages) + @(Compare-List $script:published.Recovery $content.Recovery)) $script:published.Packages.Count 'paquets'
            Confirm-None 'Mêmes applications' (Compare-List $script:published.Apps $content.Apps) $script:published.Apps.Count 'applications'
        }

        Invoke-Part 'Mise à jour coupée' -Possible ($null -ne $script:first) {
            if (-not (Test-Time 'Mise à jour coupée, puis reprise' 15)) { return }
            $chosen = if ($script:level) { $script:level } else { 'none' }
            $kept = Read-Answer @('compose', 'set', 'Postes', '--preset', $lighter, '--updates', $chosen)
            Confirm-Equal "Preset ajouté, mises à jour : $chosen" 0 $kept.Code
            $before = Get-FileState $script:first.image
            $answer = Invoke-Compose 'coupee' @('Postes', '--if-newer', '--yes') ':appx-remove:'
            $left = @(foreach ($attempt in 1..20) {
                $alive = @(Get-Process -Name 'dism', 'dismhost' -ErrorAction SilentlyContinue | Where-Object { try { $_.StartTime -ge $answer.Begun } catch { $false } })
                if (-not $alive) { break }
                if ($attempt -eq 20) { $alive } else { Start-Sleep -Milliseconds 500 }
            })
            $journal = Get-Journal $workspace
            $isCut = $answer.Cut -match ':appx-remove:'
            Confirm-Equal 'Coupée au milieu' 'running' $(if ($isCut) { $journal.state } elseif ($answer.Cut) { $answer.Cut } else { "finie avant : $(Get-State $answer)" })
            if (-not $isCut) { Show-Build $workspace $true; return }
            # Gardée aussitôt : un contrôle impossible ici n'empêche pas de la reprendre.
            Add-Member -InputObject $script:first -NotePropertyName Stamp -NotePropertyValue $before
            $script:stopped = $journal
            Confirm-Equal 'DISM arrêté avec NTLike' '' (@($left | ForEach-Object { "$($_.ProcessName) $($_.Id)" }) -join ', ')
            Write-Host "Images restées montées : $(@(Get-MountUnder $workspace | ForEach-Object { "$($_.Path) $($_.MountStatus)" }) -join ', ')"
            Write-Host "Ruches restées chargées : $(@(Get-HiveUnder $workspace) -join ', ')"
            Confirm-Equal 'Image précédente intacte' $before (Get-FileState $script:first.image)
            $other = Read-Answer (@('compose', 'build', 'Autre') + $script:onFile + @('--updates', 'none', '--yes'))
            Confirm-Equal 'Autre composition refusée' '3 refused NTL-EXEC-009' (Get-State $other)
            Confirm-Equal 'Construction coupée laissée telle quelle' "$($journal.id) running" "$((Get-Journal $workspace).id) $((Get-Journal $workspace).state)"
            # Si elle a été gardée avant d'être refusée, elle serait construite avec les autres à la fin.
            $null = Confirm-Program 'Autre composition oubliée' @('compose', 'delete', 'Autre', '--yes', '--workspace', $workspace) 0, 2
        }

        Invoke-Part 'Mise à jour reprise' -Possible ($null -ne $script:stopped) {
            if (-not (Test-Time 'Mise à jour reprise' 10)) { return }
            $answer = Invoke-Compose 'reprise' @('Postes', '--if-newer', '--yes')
            Show-Build $workspace ($answer.Code -ne 0)
            Confirm-Equal 'Mise à jour finie' '0 built' (Get-State $answer)
            $journal = Get-Journal $workspace
            Confirm-Equal 'Même construction, reprise une fois' "$($script:stopped.id) succeeded 1" "$($journal.id) $($journal.state) $(@(Get-JsonValue $journal 'resumed').Count)"
            if (-not $answer.Cut) { Confirm-Released 'Après la reprise' }
            if ($answer.Code -ne 0) { return }
            Confirm-That 'Image remplacée à la même place' { $answer.Result.image -eq $script:first.image -and (Get-FileState $answer.Result.image) -ne $script:first.Stamp } $answer.Result.image
            Confirm-Equal "Rien d'autre à côté que son rapport" 'Postes.rapport.html Postes.rapport.json Postes.wim' (@(Get-ChildItem -LiteralPath (Split-Path -Parent $answer.Result.image) -Force | ForEach-Object Name | Sort-Object) -join ' ')
            $content = Read-Composed $answer.Result.image 1 'reprise'
            Confirm-Equal "Construction inscrite dans l'image" $journal.id $content.Build
            Confirm-None 'Applications du preset retirées, et elles seules' (Compare-List @($script:published.Apps | Where-Object { $apps -notcontains $_ }) $content.Apps) $apps.Count 'applications'
            Confirm-Equal "Build de l'image" $script:published.Version $content.Version
            Confirm-None 'Mêmes paquets, .NET mis à part' (Compare-Package $content) $content.Packages.Count 'paquets'
            $names = @(Get-JsonValue (Read-Answer @('compose', 'show', 'Postes')).Result 'updates' | ForEach-Object name)
            Add-Member -InputObject $answer.Result -NotePropertyMembers @{ Stamp = Get-FileState $answer.Result.image; Content = $content; Updates = $names }
            $script:second = $answer.Result
        }
    }

    Invoke-Part 'ISO à jour en une demande' -Possible ($null -ne $script:published) {
        if (-not (Test-Time 'ISO à jour en une demande' $(if ($Quick) { 20 } else { 75 }))) { return }
        # Une construction coupée ou en échec refuserait celle-ci.
        if ("$(Get-JsonValue (Get-Journal $workspace) 'state')" -notin '', 'succeeded', 'abandoned') { $null = Confirm-Program 'Construction inachevée abandonnée' @('image', 'cleanup', '--workspace', $workspace) }
        $ask = @('À jour') + $script:onDisc + $(if ($Quick) { @('--preset', $smaller) } else { @() })
        $planned = Read-Answer (@('compose', 'build') + $ask + '--what-if')
        Show-Answer $planned
        Confirm-Equal 'Simulation' '0 planned' (Get-State $planned)
        if ($planned.Code -ne 0) { return }
        $script:titles += @(Get-Title $planned)
        $free = Get-FreeSpace $WorkDirectory
        Write-Host ('Annoncés : {0:N1} Go à recevoir, {1:N0} Go de place, {2:N0} min' -f ((Get-JsonValue $planned.Result 'downloadBytes') / 1GB), ((Get-JsonValue $planned.Result 'diskBytes') / 1GB), ((Get-JsonValue $planned.Result 'durationSeconds') / 60))
        $answer = Invoke-Compose 'iso' ($ask + '--yes')
        Confirm-Equal 'ISO construite' '0 built' (Get-State $answer)
        # Gardée aussitôt : un contrôle impossible ici n'empêche pas de la relire.
        if ($answer.Code -eq 0) {
            Write-Host ('Mesurés : {0:N0} min, {1:N0} Go gardés' -f $answer.Minutes, ($free - (Get-FreeSpace $WorkDirectory)))
            Add-Member -InputObject $answer.Result -NotePropertyMembers @{ Stamp = Get-FileState $answer.Result.image; Planned = $planned.Result; Id = (Get-Journal $workspace).id }
            $script:disc = $answer.Result
        }
        Show-Build $workspace ($answer.Code -ne 0)
        if (-not $answer.Cut) {
            Confirm-Released "Après l'ISO"
            Confirm-Equal 'ISO de départ encore attachée' 'False' (Get-DiskImage -ImagePath $Image).Attached
        }
    }

    Invoke-Part 'ISO relue par DISM' -Possible ($null -ne $script:disc) {
        if (-not (Test-Time 'ISO relue par DISM' 4)) { return }
        $added = @(Get-JsonValue (Read-Answer @('compose', 'show', 'À jour')).Result 'updates')
        $announced = @(Get-JsonValue $script:disc.Planned 'items' | Where-Object kind -eq 'update' | ForEach-Object name)
        Confirm-None 'Mises à jour annoncées, celles que NTLike dit avoir ajoutées' (Compare-List $announced @($added | ForEach-Object name)) $announced.Count 'mises à jour'
        $drive = Mount-Iso $Image
        try { $before = Get-MediaFile $drive } finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
        $drive = Mount-Iso $script:disc.image
        try {
            $after = Get-MediaFile $drive
            Confirm-None "Fichiers de l'ISO de départ, tous là" @($before.Keys | Where-Object { -not $after.ContainsKey($_) -and $_ -notlike 'sources\install.*' }) $before.Count 'fichiers'
            Confirm-Equal "Nombre d'éditions" 1 @(Get-WindowsImage -ImagePath "${drive}sources\install.wim").Count
            $content = Read-Composed "${drive}sources\install.wim" 1 'iso'
            Confirm-Equal "Construction inscrite dans l'image" $script:disc.Id $content.Build
            Confirm-Equal 'Version annoncée' $script:disc.version $content.Version
            Confirm-None 'Applications gardées' @($script:published.Apps | Where-Object { $content.Apps -notcontains $_ }) $script:published.Apps.Count 'applications'
            if ($Quick) { Confirm-None 'Cumulative laissée de côté, comme le preset le demande : mêmes paquets, .NET mis à part' (Compare-Package $content) $content.Packages.Count 'paquets' }
            $revision = ''
            foreach ($kind in @(if (-not $Quick) { 'cumulative' }) + @('dotNet', 'safeOS', 'setupDynamicUpdate')) {
                $update = $added | Where-Object kind -eq $kind | Select-Object -First 1
                if (-not $update) { Add-Check "Mise à jour $kind" 'IGNORE' "rien au catalogue, ou déjà dans l'image"; continue }
                # Un contrôle impossible n'empêche pas les suivants.
                try {
                    switch ($kind) {
                        'cumulative' {
                            # Sa révision est dans son titre ; à défaut, celle que NTLike annonce.
                            $revision = [regex]::Match((Find-Title $update.name), '\(\d+\.(\d+)\)\s*$').Groups[1].Value
                            if (-not $revision) { $revision = "$($script:disc.version)".Split('.')[-1] }
                            $version = "$(Get-PackageVersion $content.Packages 'RollupFix')"
                            Confirm-That "$($update.name) : install.wim" { $version -match "^\d+\.$revision\." } "révision $revision, paquet $version"
                            # Une mise à jour que DISM laisse à finir peut ne changer les fichiers qu'au premier démarrage.
                            $kernels = "$($script:published.Kernel), puis $($content.Kernel)"
                            if ($content.Kernel -eq $script:published.Kernel -and $content.Pending -like 'Package_for_RollupFix*') { Add-Check 'Noyau plus récent' 'IGNORE' "à finir au premier démarrage : $kernels" }
                            else { Confirm-That 'Noyau plus récent' { $content.Kernel -gt $script:published.Kernel } $kernels }
                            # Quand un numéro KB est demandé, NTLike juge l'image à cette révision : si DISM laissait l'ancienne, il refuserait l'image.
                            Confirm-That "Révision de l'image" { $content.Version -like "*.$revision" -and [Version] $content.Version -gt [Version] $script:published.Version } "$($script:published.Version), puis $($content.Version)"
                        }
                        'dotNet' {
                            $old = Get-PackageVersion $script:published.Packages 'DotNetRollup'
                            $new = Get-PackageVersion $content.Packages 'DotNetRollup'
                            Confirm-Added $update.name 'install.wim' ($new -gt $old) ("$new" -eq "$old") "$old, puis $new"
                            # Avec un numéro KB, les autres mises à jour s'arrêtent à la date de celui-ci.
                            if ($new -gt $old -and $script:level -and $script:second -and $script:second.Updates -notcontains $update.name) {
                                $dated = Get-PackageVersion $script:second.Content.Packages 'DotNetRollup'
                                Confirm-That "« Postes », arrêtée à $($script:level), ne l'a pas" { $dated -ge $old -and $dated -lt $new } "$dated"
                            }
                        }
                        'safeOS' {
                            # De la cumulative, WinRE ne reçoit que la pile de maintenance.
                            $changes = @(Compare-List $script:published.Recovery $content.Recovery | Where-Object { $_ -notmatch "ServicingStack|RollupFix.*\.$revision\." })
                            Confirm-Added $update.name 'WinRE' ([bool] ($script:published.HasRecovery -and $changes -like '+ *')) (-not $changes) ($changes -join ', ')
                        }
                        'setupDynamicUpdate' {
                            $cabinet = Get-ChildItem -LiteralPath (Join-Path $workspace 'Updates') -Recurse -File -Filter "*$($update.name.Split(' ')[0])*.cab" | Select-Object -First 1
                            $folder = Join-Path $mount 'setup\sources'
                            New-Item -ItemType Directory -Force -Path $folder | Out-Null
                            $null = Invoke-Native (Join-Path $env:SystemRoot 'System32\expand.exe') @($cabinet.FullName, '-F:*', $folder)
                            $given = Get-MediaFile (Join-Path $mount 'setup\')
                            # setup.exe et setuphost.exe viennent de boot.wim, comparé plus bas.
                            Confirm-None "$($update.name) : « sources » a chaque fichier, ou un plus récent" @($given.Keys | Where-Object { $_ -notmatch '\\setup(host)?\.exe$' -and (-not $after.ContainsKey($_) -or $after[$_] -lt $given[$_]) }) $given.Count 'fichiers'
                            Confirm-None 'Aucun fichier de « sources » plus ancien' @($before.Keys | Where-Object { $_ -notmatch '\\setup(host)?\.exe$' -and $after[$_] -lt $before[$_] }) $before.Count 'fichiers'
                            Write-Host "  plus récents : $(@($before.Keys | Where-Object { $after[$_] -gt $before[$_] } | Sort-Object) -join ', ')"
                        }
                    }
                }
                catch { Add-Check "$($update.name) : contrôlée jusqu'au bout" 'ECHEC' $_.Exception.Message }
            }
            # Le programme d'installation du support doit être celui de boot.wim dès que l'un des deux a changé ; sinon, il est tel que Microsoft
            # le donne.
            $isSetup = $revision -or ($added | Where-Object kind -eq 'setupDynamicUpdate')
            if (-not $isSetup) { Add-Check 'setup.exe et setuphost.exe : ceux de boot.wim' 'IGNORE' 'aucune mise à jour ne les concerne' }
            foreach ($number in @(if ($revision) { 1 }) + @(if ($isSetup) { 2 })) {
                try {
                    $folder = Join-Path $mount "boot-$number"
                    Mount-Install "${drive}sources\boot.wim" $number $folder -ReadOnly
                    try {
                        if ($revision) {
                            $version = "$(Get-PackageVersion @(Get-UpdatePackage $folder | ForEach-Object PackageName) 'RollupFix')"
                            Confirm-That "Mise à jour cumulative : boot.wim, image $number" { $version -match "^\d+\.$revision\." } $version
                        }
                        if ($number -eq 2) {
                            $own = @('setup.exe', 'setuphost.exe' | Where-Object { [IO.File]::Exists((Join-Path $folder "sources\$_")) })
                            Confirm-None 'setup.exe et setuphost.exe : ceux de boot.wim' @($own | Where-Object {
                                (Get-FileHash -LiteralPath (Join-Path $folder "sources\$_")).Hash -ne (Get-FileHash -LiteralPath "${drive}sources\$_").Hash
                            }) $own.Count 'fichiers'
                        }
                    }
                    finally { Dismount-Install }
                }
                catch { Add-Check "boot.wim, image $number : contrôlée jusqu'au bout" 'ECHEC' $_.Exception.Message }
            }
        }
        finally { Dismount-DiskImage -ImagePath $script:disc.image | Out-Null }
    }

    Invoke-Part 'Rien de nouveau' -Possible ($null -ne $script:second -or $null -ne $script:disc) {
        if (-not (Test-Time 'Rien de nouveau' 2)) { return }
        $built = @($script:disc, $script:second | Where-Object { $_ })
        $needed = @(foreach ($one in $built) {
            $seen = Read-Answer @('compose', 'check', $one.name)
            Show-Answer $seen
            Confirm-Equal "« compose check » : $($one.name)" '0 nothingToDo' (Get-State $seen)
            # Sans relire l'image, NTLike s'en tient à ce qu'il a noté en la construisant.
            Confirm-None "Image relue par « compose check » : $($one.name)" @(Get-JsonValue $seen.Result 'issues' | Where-Object code -eq 'NTL-CMP-102' | ForEach-Object { "$($_.message) $(Get-JsonValue $_ 'detail')" }) 1 'image'
            if ((Get-State $seen) -ne '0 nothingToDo') { "$($one.name) : $(@(Get-JsonValue $seen.Result 'reasons') -join ' ; ') $(Get-JsonValue $seen.Result 'error')" }
        })
        # Redemandée, l'image serait alors refaite, sans rien apprendre de plus.
        if ($needed) { Write-Host ($needed -join [Environment]::NewLine); return }
        $answer = Invoke-Compose 'rien' @($(if ($built.Count -eq 2) { '--all' } else { $built[0].name }), '--if-newer')
        Confirm-Equal 'Redemandées : rien à faire' "0 $(@($built | ForEach-Object { "$($_.name) nothingToDo" } | Sort-Object) -join ', ')" "$($answer.Code) $(@($answer.Result | ForEach-Object { "$(Get-JsonValue $_ 'name') $(Get-JsonValue $_ 'state')" } | Sort-Object) -join ', ')"
        Confirm-None 'Images intactes' @($built | Where-Object { (Get-FileState $_.image) -ne $_.Stamp } | ForEach-Object name) $built.Count 'images'
    }

    if ($script:published) { Confirm-Equal 'Images de départ intactes' "$origin ; $($script:published.Stamp)" "$(Get-FileState $Image) ; $(Get-FileState $departure)" }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally { Clear-Work $temporary }
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'composition'))
