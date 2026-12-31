<#
.SYNOPSIS
  Essaie « ntlike trial » sur un vrai Hyper-V, avec une image que NTLike vient de construire.
.DESCRIPTION
  Deux machines étrangères, dont une au nom trompeur, ne doivent changer à aucun moment. Une partie qui échoue n'arrête pas les autres.
  1. Répétition de dix minutes, pendant le téléchargement et la construction : un disque optique sans Windows, un second disque, les
     réponses du preset sur un autre lecteur. Rien ne s'installe : l'essai doit s'arrêter seul, le dire et tout effacer. La machine est
     lue dans Hyper-V.
  2. En même temps, un autre essai est tué : « trial clean » efface ses restes et laisse la répétition en marche.
  3. Une ISO construite pour l'occasion s'installe sans réseau, avec les exigences de Windows 11 si l'ordinateur peut les donner. Sinon,
     un second et dernier essai s'en passe et donne un réseau. La machine, gardée, est relue sans NTLike.
  4. Son disque est essayé avec un preset qui demande autre chose : code 10, deux échecs exactement ; puis compare, show, list, delete.
  5. Coupure de courant pendant la post-installation, puis réinstallation (pas avec -Quick).
  À lancer en administrateur sur une machine jetable, avec Hyper-V et 50 Go libres. Une petite heure avec -Quick ; deux heures sinon.
  Code de sortie : 0, ou 1 après un échec.
.PARAMETER Image
  ISO de Windows : fichier, ou adresse https.
.PARAMETER TimeLimit
  Minutes. Au-delà, rien de long ne commence, et l'essai en cours est arrêté : ce sont des échecs.
.EXAMPLE
  .\Test-Trial.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\essai
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [string] $WorkDirectory = 'D:\essai',
    [string] $ReportDirectory = (Join-Path $WorkDirectory 'rapport'),
    [int] $Index = 1,
    [int] $MemoryMegabytes = 4096,
    [int] $TimeLimit = 190,
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')
# Les dossiers des machines d'essai sont comparés à ceux-ci : écrits comme Windows les écrit.
$WorkDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkDirectory)
$ReportDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportDirectory)
$small = Join-Path $WorkDirectory 'petit'
$work = Join-Path $WorkDirectory 'travail'
$emptyDisc = Join-Path $WorkDirectory 'vide.iso'
$answeredDisc = Join-Path $WorkDirectory 'repondu.iso'
$source = Join-Path $WorkDirectory 'source.iso'
$builtDisc = Join-Path $WorkDirectory 'poste.iso'
$networkDisc = Join-Path $WorkDirectory 'poste-reseau.iso'
$media = Join-Path $work 'Media'
$others = 'autre-machine', 'NTLike-Essai-leurre'
$witness = 'ntlike-essai-temoin'
$keyboards = @{ 'fr-FR' = '040c:0000040c'; 'en-US' = '0409:00000409'; 'de-DE' = '0407:00000407'; 'es-ES' = '0c0a:0000040a'; 'it-IT' = '0410:00000410' }
$windowsPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

# Ce qu'une partie laisse aux suivantes.
$script:language = 'fr-FR'
$script:memory = $MemoryMegabytes
$script:hasTpm = $true
$script:before = ''
$script:runs = New-Object 'System.Collections.Generic.List[object]'
$script:smallPreset = ''
$script:discHash = ''
$script:rehearsal = $null
$script:rehearsalMachine = $null
$script:toldNoTpm = $false
$script:hostReady = $false
# Vrai ou faux dès qu'une machine a été lancée ; rien tant qu'aucune ne l'a été.
$script:canStart = $null
$script:edition = $null
$script:preset = ''
$script:build = ''
$script:hadGame = $false
$script:iso = ''
$script:isoState = ''
$script:finished = $false
$script:good = $null
$script:bad = $null

New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
# En clair, et tel qu'un fichier de réponses le porte.
$secrets = @($env:NTLIKE_ESSAI_MOTDEPASSE) + @('Password', 'AdministratorPassword' | ForEach-Object { [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($env:NTLIKE_ESSAI_MOTDEPASSE + $_)) })
if ($env:GITHUB_ACTIONS) { foreach ($secret in $secrets) { Write-Host "::add-mask::$secret" } }

# --- Presets et disques optiques ---

# Écrit un preset d'essai ; les tables remplacent des valeurs de ses rubriques, ou en ajoutent.
function New-TrialPreset([string] $Name, [hashtable] $Answers = @{}, [hashtable] $Machine = @{}, [Collections.IDictionary] $Parts = @{}) {
    $unattend = [ordered]@{
        enabled = $true; writeToMedia = $true; editionIndex = $Index; diskLayout = 'uefiGptWithRecovery'; wipeDisk = $true
        bypassHardwareRequirements = -not ($script:hasTpm -and $script:memory -ge 4096)
        uiLanguage = $script:language; inputLocale = $(if ($keyboards[$script:language]) { $keyboards[$script:language] } else { '0409:00000409' })
        systemLocale = $script:language; userLocale = $script:language; timeZone = 'Romance Standard Time'
        computerNameMode = 'fixed'; computerName = 'ESSAI-VM'
        localAccounts = @(@{ name = 'Testeur'; password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }; isAdministrator = $true })
    }
    # Une installation prend de sept à douze minutes sur ces ordinateurs ; celle qui attend quelqu'un doit laisser le temps d'un second essai.
    $trial = [ordered]@{ memoryMb = $script:memory; tpm = $script:hasTpm; timeoutMinutes = 30 }
    foreach ($key in $Answers.Keys) { $unattend[$key] = $Answers[$key] }
    foreach ($key in $Machine.Keys) { $trial[$key] = $Machine[$key] }
    $content = [ordered]@{ schemaVersion = 1; name = 'Essai en machine virtuelle' }
    foreach ($key in $Parts.Keys) { $content[$key] = $Parts[$key] }
    $content.unattend = $unattend
    $content.trial = $trial
    $path = Join-Path $WorkDirectory "$Name.ntlike.json"
    [IO.File]::WriteAllText($path, ($content | ConvertTo-Json -Depth 10), $script:Utf8)
    Write-Host "Preset $Name : $($content | ConvertTo-Json -Depth 10 -Compress)"
    $path
}

# Ce que l'image reçoit en plus de ses réponses. La commande dure le temps qu'une coupure de courant la surprenne.
function New-ImagePart([string[]] $Disabled) {
    $seconds = if ($Quick) { 6 } else { 120 }
    [ordered]@{
        components = @{ removeAppx = @('Microsoft.MicrosoftSolitaireCollection*') }
        services = @{ changes = @($Disabled | ForEach-Object { @{ name = $_; startMode = 'disabled' } }) }
        postSetup = @{ software = @(@{ name = 'Commande'; kind = 'command'; arguments = "ping -n $seconds 127.0.0.1 >nul & echo fait> C:\fait.txt"; phase = 'setupComplete' }) }
        output = @{ rebuildImage = $false }
    }
}

# Le preset se charge sans erreur ni propriété inconnue, et son plan sur cette image tient les étapes que la suite contrôle.
function Confirm-Preset([string] $Preset, [string] $Disc) {
    $answer = Invoke-Program @('validate', $Preset, '--source', $Image, '--index', "$Index", '--workspace', $work, '--json')
    $issues = @((Get-Field ($answer.Text | ConvertFrom-Json) 'issues') | Where-Object { $_ })
    $wrong = @($issues | Where-Object { $_.severity -eq 'error' -or $_.code -eq 'NTL-PRESET-010' } | ForEach-Object { "$($_.code) $($_.message)" })
    Confirm-Equal 'ntlike validate' 0 $answer.Code
    Confirm-That 'Preset sans erreur ni propriété inconnue' { if ($wrong.Count) { $wrong -join ' ; ' } else { $true } } "$($issues.Count) remarques"
    foreach ($issue in $issues) { Write-Host "  $($issue.severity) $($issue.code) : $($issue.message)" }
    $answer = Invoke-Program @('plan', $Preset, '--source', $Image, '--index', "$Index", '--iso', $Disc, '--workspace', $work, '--json')
    Confirm-Equal 'ntlike plan' 0 $answer.Code
    $plan = $answer.Text | ConvertFrom-Json
    $steps = @((Get-Field $plan 'steps') | Where-Object { $_ } | ForEach-Object { ("$($_.id)" -split ':')[1] })
    $awaitedSteps = 'appx-remove', 'registry', 'postsetup.setupcomplete', 'identity', 'unattend.media', 'iso.create'
    Confirm-None 'Étapes du plan : retrait, services, commande, identité, réponses, ISO' @($awaitedSteps | Where-Object { $steps -notcontains $_ }) $steps.Count 'étapes'
}

# Disque optique d'un seul fichier, écrit par Windows (IMAPI) : une machine n'y trouve rien à démarrer.
function New-SmallDisc([string] $Path, [string] $FileName) {
    if (-not ('NtlikeIso' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices.ComTypes;
public static class NtlikeIso
{
    public static void Save(object source, string path, int blockSize, int blocks)
    {
        var stream = (IStream)source;
        var buffer = new byte[blockSize];
        using (var output = File.Create(path))
        {
            for (var i = 0; i < blocks; i++) { stream.Read(buffer, blockSize, IntPtr.Zero); output.Write(buffer, 0, blockSize); }
        }
    }
}
'@
    }
    $folder = Join-Path $WorkDirectory ([IO.Path]::GetFileNameWithoutExtension($Path))
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    [IO.File]::WriteAllText((Join-Path $folder $FileName), '<essai/>', $script:Utf8)
    $disc = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
    $disc.FileSystemsToCreate = 3
    $disc.VolumeName = 'ESSAI'
    $disc.Root.AddTree($folder, $false)
    $result = $disc.CreateResultImage()
    [NtlikeIso]::Save($result.ImageStream, $Path, $result.BlockSize, $result.TotalBlocks)
    Remove-Item -LiteralPath $folder -Recurse -Force
}

# Noms d'une édition dans la description de son image : celui qu'elle porte (NAME) et celui qu'elle montre (DISPLAYNAME), parfois traduit.
function Read-WimName([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 208
        if ($stream.Read($header, 0, 208) -ne 208 -or [Text.Encoding]::ASCII.GetString($header, 0, 5) -ne 'MSWIM') { throw "ce n'est pas une image WIM" }
        $size = [BitConverter]::ToInt64($header, 72) -band 0x00FFFFFFFFFFFFFF
        if ($size -lt 2 -or $size -gt 64MB) { throw "description de $size octets" }
        $buffer = New-Object byte[] ([int] $size)
        $null = $stream.Seek([BitConverter]::ToInt64($header, 80), [IO.SeekOrigin]::Begin)
        $read = 0
        while ($read -lt $buffer.Length) {
            $count = $stream.Read($buffer, $read, $buffer.Length - $read)
            if ($count -le 0) { throw 'description tronquée' }
            $read += $count
        }
    }
    finally { $stream.Close() }
    $description = [xml] ([Text.Encoding]::Unicode.GetString($buffer).TrimStart([char] 0xFEFF))
    foreach ($node in $description.SelectNodes("/WIM/IMAGE[@INDEX='$Index']/*[self::NAME or self::DISPLAYNAME]")) { $node.InnerText }
}

# Noms, identifiant et langue de l'édition à installer. DISM en dit le nom montré ; l'image, lue telle quelle, celui qu'elle porte aussi.
function Read-Edition {
    $disk = Mount-DiskImage -ImagePath $Image -PassThru
    try {
        $letter = ''
        foreach ($attempt in 1..30) {
            $letter = "$($disk | Get-Volume -ErrorAction SilentlyContinue | ForEach-Object DriveLetter)".Trim([char[]] @(0, 32))
            if ($letter) { break }
            Start-Sleep -Seconds 1
        }
        if (-not $letter) { throw "Aucune lettre de lecteur pour $Image" }
        $file = Get-ChildItem -LiteralPath "${letter}:\sources" -File | Where-Object Name -match '^install\.(wim|esd)$' | Select-Object -First 1
        if (-not $file) { throw "Pas d'install.wim ni d'install.esd dans $Image" }
        $info = Get-WindowsImage -ImagePath $file.FullName -Index $Index
        # « fr-FR », ou « fr-FR (Default) » selon la version du module.
        $tag = "$(@($info.Languages) | Select-Object -First 1)" -replace '\s.*$', ''
        if ($tag -notmatch '^[a-z]{2,3}-\w+$' -and "$(Get-Content -LiteralPath "${letter}:\sources\lang.ini" -Raw -ErrorAction SilentlyContinue)" -match '(?m)^\s*([a-z]{2,3}-\w+)\s*=') { $tag = $Matches[1] }
        if ($tag -notmatch '^[a-z]{2,3}-\w+$') { throw "Langue de $($file.FullName) inconnue : « $tag »" }
        $names = @("$($info.ImageName)") + @(try { Read-WimName $file.FullName } catch { Write-Host "Noms de l'édition dans $($file.FullName) : $($_.Exception.Message)" }) | Where-Object { $_ } | Select-Object -Unique
        [pscustomobject]@{ Names = @($names); Id = "$($info.EditionId)"; Language = [Globalization.CultureInfo]::GetCultureInfo($tag).Name }
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
}

# --- Hyper-V, sans NTLike ---

# Hyper-V refuse parfois une demande pendant qu'une machine change d'état : elle est refaite.
function Read-HyperV([scriptblock] $Reading) {
    foreach ($attempt in 1..5) {
        try { return & $Reading }
        catch {
            if ($attempt -eq 5) { throw }
            Write-Host "Hyper-V : $($_.Exception.Message)"
            Start-Sleep -Seconds 3
        }
    }
}

# Machines de cet essai : marquées par NTLike dans un des deux espaces de travail, ou celles d'un seul de ses programmes. Le leurre n'a
# que le nom ; les machines d'essai d'un autre espace de travail ne sont pas à cet essai.
function Get-TrialMachine([int] $ProcessId) {
    foreach ($machine in @(Read-HyperV { Get-VM -ErrorAction Stop })) {
        if ("$($machine.Notes)" -match '(?m)^##ntlike-trial (\{.*\})') {
            $mark = $Matches[1] | ConvertFrom-Json
            $folder = "$($mark.folder)"
            $isOwn = @($small, $work | Where-Object { $folder.StartsWith("$_\", [StringComparison]::OrdinalIgnoreCase) -or $folder.StartsWith("$_/", [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0
            if ($isOwn -and (-not $ProcessId -or $mark.processId -eq $ProcessId)) { [pscustomobject]@{ Name = $machine.Name; State = "$($machine.State)"; Folder = $folder; Kept = $mark.kept } }
        }
    }
}

function New-OtherMachine {
    New-VMSwitch -Name $witness -SwitchType Private | Out-Null
    foreach ($name in $others) {
        $disk = Join-Path $WorkDirectory "$name.vhdx"
        New-VHD -Path $disk -SizeBytes 1GB -Dynamic | Out-Null
        New-VM -Name $name -Generation 2 -MemoryStartupBytes 512MB -VHDPath $disk -Path $WorkDirectory | Out-Null
        Set-VM -Name $name -Notes 'Pas à NTLike' -CheckpointType Disabled
    }
}

# Les deux machines étrangères et le commutateur témoin, d'un essai précédent ou de celui-ci.
function Remove-OtherMachine {
    if (Get-VMSwitch | Where-Object Name -eq $witness) { Remove-VMSwitch -Name $witness -Force }
    foreach ($name in $others) {
        foreach ($machine in @(Read-HyperV { Get-VM -ErrorAction Stop } | Where-Object Name -eq $name)) {
            if ("$($machine.State)" -ne 'Off') { Stop-VM -Name $name -TurnOff -Force }
            Remove-VM -Name $name -Force
        }
        foreach ($item in (Join-Path $WorkDirectory "$name.vhdx"), (Join-Path $WorkDirectory $name)) { if (Test-Path -LiteralPath $item) { Remove-Item -LiteralPath $item -Recurse -Force } }
    }
}

# Ce qu'un nettoyage trop large changerait : les machines étrangères, leurs disques, les commutateurs, dont le témoin.
function Get-OthersState {
    $lines = @(foreach ($machine in @(Read-HyperV { Get-VM -ErrorAction Stop } | Where-Object { $others -contains $_.Name } | Sort-Object Name)) {
            $disks = foreach ($drive in @(Read-HyperV { Get-VMHardDiskDrive -VMName $machine.Name -ErrorAction Stop })) { $file = Get-Item -LiteralPath $drive.Path; '{0} {1} {2}' -f $file.Name, $file.Length, $file.LastWriteTimeUtc.Ticks }
            '{0} {1} {2} {3} | {4}' -f $machine.Name, $machine.Id, $machine.State, $machine.Notes, ($disks -join ', ')
        })
    $lines += @(Read-HyperV { Get-VMSwitch -ErrorAction Stop } | Sort-Object Name | ForEach-Object { "commutateur $($_.Name) $($_.Id)" })
    $lines -join "`n"
}

# Éteint une machine : par Windows, puis en coupant le courant.
function Stop-Machine([string] $Name, [switch] $Cut) {
    if ("$(Read-HyperV { Get-VM -Name $Name -ErrorAction Stop } | ForEach-Object State)" -eq 'Off') { return }
    if (-not $Cut) { try { Stop-VM -Name $Name -Force -ErrorAction Stop } catch { Write-Host "Arrêt de $Name : $($_.Exception.Message)" } }
    foreach ($attempt in 1..45) {
        if ("$(Read-HyperV { Get-VM -Name $Name -ErrorAction Stop } | ForEach-Object State)" -eq 'Off') { return }
        if ($Cut -or $attempt -gt 40) { try { Stop-VM -Name $Name -TurnOff -Force -ErrorAction Stop } catch { Write-Host "Coupure de $Name : $($_.Exception.Message)" } }
        Start-Sleep -Seconds 3
    }
    throw "La machine $Name ne s'éteint pas."
}

# Attache à Windows un disque virtuel que plus aucune machine ne tient ; rend son numéro, qui vient un instant après.
function Mount-Disk([string] $Path, [string] $Access) {
    $null = Mount-DiskImage -ImagePath $Path -Access $Access
    foreach ($attempt in 1..40) {
        $number = (Get-DiskImage -ImagePath $Path).Number
        if ($null -ne $number) { return $number }
        Start-Sleep -Milliseconds 500
    }
    throw "Le disque $Path n'apparaît pas dans Windows."
}

# Fichiers à la racine des volumes d'un tel disque : « nom taille », lus par Windows.
function Get-DiskFile([string] $Path) {
    try {
        $number = Mount-Disk $Path 'ReadOnly'
        # Les volumes viennent un instant après le disque.
        $volumes = @()
        foreach ($attempt in 1..20) {
            $volumes = @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Get-Volume -ErrorAction SilentlyContinue | Where-Object { "$($_.Path)" })
            if ($volumes.Count) { break }
            Start-Sleep -Seconds 1
        }
        foreach ($volume in $volumes) {
            foreach ($file in [IO.Directory]::GetFiles("$($volume.Path)")) { '{0} {1}' -f [IO.Path]::GetFileName($file), (New-Object IO.FileInfo $file).Length }
        }
    }
    finally { Dismount-DiskImage -ImagePath $Path -ErrorAction SilentlyContinue | Out-Null }
}

function Get-FileState([string] $Path) { $file = Get-Item -LiteralPath $Path; '{0} octets, {1:o}' -f $file.Length, $file.LastWriteTimeUtc }

# --- Écrans et journaux ---

# Texte d'un fichier que son auteur peut tenir encore ouvert.
function Read-Text([string] $Path) {
    $reader = New-Object IO.StreamReader ([IO.File]::Open((Convert-Path -LiteralPath $Path), 'Open', 'Read', 'ReadWrite, Delete')), $script:Utf8
    try { $reader.ReadToEnd() } finally { $reader.Close() }
}

function Show-Picture([string] $Label, [string] $Path) {
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Convert-Path -LiteralPath $Path)))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

# Écran d'une machine en marche, lu sans NTLike. Windows PowerShell ne doit pas hériter des modules de PowerShell 7.
function Show-Screen([string] $Name) {
    $ErrorActionPreference = 'Continue'
    $path = Join-Path $ReportDirectory "$Name.jpg"
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { & $windowsPowerShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $Name -Path $path 2>&1 | ForEach-Object { Write-Host "  $_" } }
    catch { Write-Host "Écran de $Name : $($_.Exception.Message)" }
    finally { $env:PSModulePath = $modules }
    if (Test-Path -LiteralPath $path) { Show-Picture $Name $path } else { Write-Host "Écran de $Name indisponible." }
}

# Raison pour laquelle une capture n'est pas l'écran d'une machine ; rien si elle l'est. Une image que cet ordinateur ne lit pas est dite :
# la partie en cours a d'autres contrôles à faire.
function Get-PictureProblem([string] $Path) {
    try {
        Add-Type -AssemblyName System.Drawing
        $picture = New-Object System.Drawing.Bitmap (Convert-Path -LiteralPath $Path)
    }
    catch { return "illisible : $($_.Exception.Message)" }
    try {
        if ($picture.Width -ne 1024 -or $picture.Height -ne 768) { return "$($picture.Width) x $($picture.Height)" }
        $bits = $picture.LockBits((New-Object System.Drawing.Rectangle 0, 0, $picture.Width, $picture.Height), 'ReadOnly', 'Format24bppRgb')
        $bytes = New-Object byte[] ($bits.Stride * $bits.Height)
        [Runtime.InteropServices.Marshal]::Copy($bits.Scan0, $bytes, 0, $bytes.Length)
        $picture.UnlockBits($bits)
        # Trois valeurs au plus pour un écran d'une seule couleur, quelques-unes de plus après la compression.
        if (@([Linq.Enumerable]::Distinct($bytes)).Count -lt 8) { return "d'une seule couleur" }
    }
    catch { return "illisible : $($_.Exception.Message)" }
    finally { $picture.Dispose() }
}

function Get-Account { New-Object Management.Automation.PSCredential '.\Testeur', ([Net.NetworkCredential]::new('', $env:NTLIKE_ESSAI_MOTDEPASSE).SecurePassword) }

# Lecture dans une machine : Windows met un moment à accepter une session après son démarrage.
function Read-Guest([string] $Name, [scriptblock] $Reading) {
    foreach ($attempt in 1..36) {
        try { return Invoke-Command -VMName $Name -Credential (Get-Account) -ScriptBlock $Reading -ErrorAction Stop }
        catch {
            if ($attempt -eq 36) { throw }
            if ($attempt % 6 -eq 1) { Write-Host "Session dans $Name : $($_.Exception.Message)" }
            Start-Sleep -Seconds 10
        }
    }
}

# Journaux d'une installation qui n'est pas allée au bout : par une session, sinon sur le disque, machine éteinte.
function Show-Installation($Machine) {
    $logs = '$WINDOWS.~BT\Sources\Panther\setuperr.log', '$WINDOWS.~BT\Sources\Panther\setupact.log', 'Windows\Panther\setuperr.log', 'Windows\Panther\setupact.log', 'Windows\Panther\UnattendGC\setuperr.log', 'Windows\Panther\UnattendGC\setupact.log', 'Windows\Logs\NTLike\*.log'
    $reading = {
        param([string] $Root, [string[]] $Logs)
        foreach ($log in $Logs) {
            foreach ($file in @(Get-ChildItem -Path (Join-Path $Root $log) -File -Force -ErrorAction SilentlyContinue)) {
                "--- $($file.FullName) ($($file.LastWriteTime.ToString('HH:mm:ss')))"
                Get-Content -LiteralPath $file.FullName -Tail 60 -Encoding UTF8 -ErrorAction SilentlyContinue
            }
        }
    }
    try {
        Invoke-Command -VMName $Machine.Name -Credential (Get-Account) -ScriptBlock $reading -ArgumentList 'C:\', $logs -ErrorAction Stop | ForEach-Object { Write-Host "$_" }
        return
    }
    catch { Write-Host "Session dans $($Machine.Name) : $($_.Exception.Message)" }
    try {
        Stop-Machine $Machine.Name -Cut
        $disk = Join-Path $Machine.Folder 'systeme.vhdx'
        try {
            $number = Mount-Disk $disk 'ReadWrite'
            $roots = @()
            foreach ($attempt in 1..10) {
                $roots = @(foreach ($partition in Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Where-Object Size -gt 10GB) {
                        $letter = "$($partition.DriveLetter)".Trim([char[]] @(0, 32))
                        if ($letter) { "${letter}:\" } else { Add-PartitionAccessPath -DiskNumber $number -PartitionNumber $partition.PartitionNumber -AssignDriveLetter -ErrorAction SilentlyContinue }
                    })
                if ($roots.Count) { break }
                Start-Sleep -Seconds 1
            }
            if (-not $roots.Count) { Write-Host "Aucun Windows sur le disque de $($Machine.Name)."; Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Out-String | Write-Host }
            foreach ($root in $roots) { & $reading $root $logs | ForEach-Object { Write-Host "$_" } }
        }
        finally { Dismount-DiskImage -ImagePath $disk -ErrorAction SilentlyContinue | Out-Null }
    }
    catch { Write-Host "Disque de $($Machine.Name) : $($_.Exception.Message)" }
}

# --- Essais ---

# Propriété lue dans du JSON, que NTLike n'écrit que si elle a une valeur.
function Get-Field($Object, [string] $Name) { if ($null -ne $Object -and $Object.PSObject.Properties[$Name]) { $Object.$Name } }

# Liste JSON, élément par élément : Windows PowerShell la rendrait d'un bloc.
function ConvertFrom-JsonList([string] $Text) { if ($Text.Trim()) { $list = $Text | ConvertFrom-Json; foreach ($item in $list) { $item } } }

# Une partie que la limite empêche de commencer est un échec : sans elle, l'essai ne prouve pas ce qu'il annonce.
function Test-Time([string] $Title, [double] $Needed) {
    $passed = $script:Clock.Elapsed.TotalMinutes
    if ($passed + $Needed -le $TimeLimit) { return $true }
    Add-Check $Title 'ECHEC' ('{0:N0} min passées, {1:N0} nécessaires, {2} au plus' -f $passed, $Needed, $TimeLimit)
    $false
}

# Lance « trial run » sans l'attendre. Ses deux sorties vont dans des fichiers, montrés au fur et à mesure.
function Start-Trial([string] $Label, [string[]] $Arguments) {
    $run = [pscustomobject]@{
        Label = $Label; IsJson = $Arguments -contains '--json'; Report = Join-Path $ReportDirectory "$Label.json"; Files = @('txt', 'erreurs.txt' | ForEach-Object { Join-Path $ReportDirectory "$Label.$_" })
        Workspace = $Arguments[[Array]::IndexOf($Arguments, '--workspace') + 1]
        Streams = @(); Copies = @(); Process = $null; Id = 0; Clock = [Diagnostics.Stopwatch]::StartNew()
        Shown = @(0, 0); Moment = ''; MomentAt = [TimeSpan]::Zero; Reading = [TimeSpan]::Zero; Seen = @{}; Told = ''; Stopped = ''; Code = ''; Trial = $null; Folder = ''
    }
    # Le rapport d'un lancement précédent ne doit pas passer pour celui-ci.
    if (Test-Path -LiteralPath $run.Report) { Remove-Item -LiteralPath $run.Report -Force }
    $all = @('trial', 'run') + $Arguments + @('--output', $run.Report)
    Write-Host ('> ntlike {0}' -f ($all -join ' '))
    $start = New-Object Diagnostics.ProcessStartInfo (Convert-Path -LiteralPath $Program)
    $start.Arguments = @($all | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $run.Streams = @($run.Files | ForEach-Object { New-Object IO.FileStream $_, 'Create', 'Write', 'ReadWrite, Delete', 1 })
    $run.Process = [Diagnostics.Process]::Start($start)
    $run.Id = $run.Process.Id
    $run.Copies = @($run.Process.StandardOutput.BaseStream.CopyToAsync($run.Streams[0]), $run.Process.StandardError.BaseStream.CopyToAsync($run.Streams[1]))
    $script:runs.Add($run)
    $run
}

# Temps que NTLike a passé à lire la machine d'un essai, lecture en cours comprise : il y cherche les secrets dans tout le disque.
function Get-ReadingTime($Run) {
    if ($Run.Moment -eq 'Contrôle dans la machine') { $Run.Reading + ($Run.Clock.Elapsed - $Run.MomentAt) } else { $Run.Reading }
}

# Montre ce que l'essai a écrit depuis la dernière fois. La ligne qu'il écrit encore attend son tour.
function Show-TrialOutput($Run, [switch] $Ended) {
    foreach ($i in 0, 1) {
        $lines = @((Read-Text $Run.Files[$i]) -split "`r?`n")
        $count = if ($Ended) { $lines.Count } else { $lines.Count - 1 }
        for ($n = $Run.Shown[$i]; $n -lt $count; $n++) {
            if ($lines[$n] -match '^(\d+/\d+ [^,]+, )?\d\d:\d\d:\d\d (.+)$') { $Run.Reading = Get-ReadingTime $Run; $Run.Moment = $Matches[2]; $Run.MomentAt = $Run.Clock.Elapsed }
            if ($lines[$n] -and -not ($Run.IsJson -and $i -eq 0)) { Write-Host "  $($Run.Label) | $($lines[$n])" }
        }
        $Run.Shown[$i] = [Math]::Max($Run.Shown[$i], $count)
    }
}

# Coupe le programme de l'essai ; sa machine reste.
function Stop-Trial($Run, [string] $Reason) {
    if ($Run.Process.HasExited) { return }
    $Run.Stopped = $Reason
    Write-Host "Essai $($Run.Label) coupé : $Reason"
    try { $Run.Process.Kill() } catch { Write-Host "Arrêt du programme $($Run.Id) : $($_.Exception.Message)" }
    $null = $Run.Process.WaitForExit(30000)
}

# Fin d'un essai : le reste de sa sortie, son code et son rapport.
function Complete-Trial($Run) {
    # Un programme qu'il avait lancé peut tenir ses sorties encore un instant.
    try { $null = [Threading.Tasks.Task]::WaitAll([Threading.Tasks.Task[]] $Run.Copies, 10000) } catch { Write-Host "Sortie de $($Run.Label) : $($_.Exception.Message)" }
    foreach ($stream in $Run.Streams) { $stream.Close() }
    Show-TrialOutput $Run -Ended
    $Run.Code = if ($Run.Stopped) { $Run.Stopped } else { "$($Run.Process.ExitCode)" }
    $reading = (Get-ReadingTime $Run).TotalMinutes
    Write-Host ('code {0}, {1:N1} min{2}' -f $Run.Code, $Run.Clock.Elapsed.TotalMinutes, $(if ($reading -ge 0.1) { ', dont {0:N1} à lire la machine' -f $reading }))
    if (-not $Run.Stopped -and (Test-Path -LiteralPath $Run.Report)) { $Run.Trial = [IO.File]::ReadAllText((Convert-Path -LiteralPath $Run.Report), $script:Utf8) | ConvertFrom-Json }
}

# Attend que la machine d'un essai soit en marche ; ne rend rien s'il s'arrête avant.
function Wait-Machine($Run, [int] $Minutes) {
    while (-not $Run.Process.WaitForExit(3000) -and $Run.Clock.Elapsed.TotalMinutes -lt $Minutes) {
        Show-TrialOutput $Run
        $machine = Get-TrialMachine $Run.Id | Where-Object State -eq 'Running' | Select-Object -First 1
        if ($machine) { return $machine }
    }
}

# Une installation qui attend quelqu'un se voit bien avant la limite de l'essai : disque encore vide, ou premier démarrage sans fin.
function Get-WaitingReason($Run) {
    $machine = Get-TrialMachine $Run.Id | Where-Object State -eq 'Running' | Select-Object -First 1
    if (-not $machine) { return }
    if (-not $Run.Seen.ContainsKey($machine.Name)) { $Run.Seen[$machine.Name] = $Run.Clock.Elapsed }
    $minutes = ($Run.Clock.Elapsed - $Run.Seen[$machine.Name]).TotalMinutes
    if ($minutes -gt 12 -and $Run.Moment -like 'Machine démarrée*') {
        # Taille dite par Hyper-V : celle qu'un dossier montre d'un fichier ouvert peut dater. S'il ne la dit pas, NTLike seul juge l'attente.
        $size = (Get-VHD -Path (Join-Path $machine.Folder 'systeme.vhdx') -ErrorAction Stop).FileSize
        if (-not $size) { throw "Hyper-V ne dit pas la taille du disque de $($machine.Name)." }
        if ($size -lt 2GB) { return 'rien ne s''installe, {0:N1} Go écrits en {1:N0} min' -f ($size / 1GB), $minutes }
    }
    if ($Run.Moment -eq 'Windows se prépare' -and ($Run.Clock.Elapsed - $Run.MomentAt).TotalMinutes -gt 16) { return 'premier démarrage sans fin' }
}

# Suit un essai jusqu'à sa fin ; -Installs : depuis une ISO, une installation qui attend quelqu'un est coupée.
function Wait-Trial($Run, [int] $Minutes, [switch] $Installs) {
    $turns = 0
    while (-not $Run.Process.WaitForExit(5000)) {
        Show-TrialOutput $Run
        $turns++
        $reason = ''
        # L'installation finie, NTLike lit la machine avec sa propre limite, pendant un temps que rien ne dit d'avance : il n'est pas compté
        # ici, et seule la limite du script coupe cette lecture.
        if (($Run.Clock.Elapsed - (Get-ReadingTime $Run)).TotalMinutes -gt $Minutes) { $reason = "pas fini en $Minutes min" }
        elseif ($script:Clock.Elapsed.TotalMinutes -gt $TimeLimit) { $reason = "limite du script passée ($TimeLimit min)" }
        elseif ($Installs -and $turns % 6 -eq 0) {
            # Un refus répété n'est dit qu'une fois.
            try { $reason = Get-WaitingReason $Run } catch { if ($Run.Told -ne $_.Exception.Message) { $Run.Told = $_.Exception.Message; Write-Host "Suivi de $($Run.Label) : $($Run.Told)" } }
        }
        if ($reason) { Stop-Trial $Run $reason }
    }
    Complete-Trial $Run
    if ($Run.Stopped) { Clear-Trial $Run -Shown:$Installs }
}

# Ce que laisse un essai coupé par ce script : montré, puis effacé par NTLike comme le reste d'un programme tué. Une machine gardée reste.
function Clear-Trial($Run, [switch] $Shown) {
    try {
        foreach ($machine in @(Get-TrialMachine $Run.Id)) {
            if (-not $Shown) { continue }
            if ($machine.State -eq 'Running') { Show-Screen $machine.Name }
            Show-Installation $machine
        }
        $null = Invoke-Clean '--workspace', $Run.Workspace
    }
    catch { Write-Host "Restes de l'essai $($Run.Label) : $($_.Exception.Message)" }
}

# Contrôles d'un scénario dans cet état : « rubrique / nom », et de quoi comprendre.
function Get-Check($Result, [string] $State) {
    foreach ($check in @($Result.checks) | Where-Object state -eq $State) {
        $expected = "$(Get-Field $check 'expected')"
        [pscustomobject]@{ Key = "$($check.section) / $($check.name)"; Actual = "$(Get-Field $check 'actual')"; Detail = "$(Get-Field $check 'detail')"
            Text = '{0} / {1} : « {2} »{3}' -f $check.section, $check.name, (Get-Field $check 'actual'), $(if ($expected) { " au lieu de « $expected »" }) }
    }
}

# Captures d'un scénario, dans l'ordre. Rien si « trial list » ne donne pas le dossier de l'essai.
function Get-Picture($Run, $Result, [string] $Workspace) {
    if (-not $Run.Folder) { $Run.Folder = "$(ConvertFrom-JsonList (Invoke-Program @('trial', 'list', '--workspace', $Workspace, '--json')).Text | Where-Object id -eq $Run.Trial.id | ForEach-Object folder | Select-Object -First 1)" }
    if (-not $Run.Folder) { return }
    foreach ($moment in @($Result.moments)) { $screen = Get-Field $moment 'screen'; if ($screen) { Join-Path $Run.Folder $screen } }
}

# Contrôles communs à tous les essais : ses captures, son détail, aucun mot de passe.
function Confirm-Report($Run, [string] $Workspace, [int] $Shown) {
    foreach ($result in @($Run.Trial.results)) {
        $title = "$($Run.Label), $($result.scenario)"
        foreach ($state in 'failed', 'review') {
            foreach ($check in Get-Check $result $state) { Write-Host "  $state | $($check.Text)"; if ($check.Detail) { ($check.Detail -split "`r?`n" | Select-Object -First 15 | ForEach-Object { "      $_" }) -join "`n" | Write-Host } }
        }
        $pictures = @(Get-Picture $Run $result $Workspace | Select-Object -Unique)
        $wrong = @(foreach ($path in $pictures) { $problem = if (Test-Path -LiteralPath $path) { Get-PictureProblem $path } else { 'absente' }; if ($problem) { "$(Split-Path -Leaf $path) $problem" } })
        # Un écran noir est normal entre deux démarrages ; tous, non.
        Confirm-That "Captures, $title" { if (-not $Run.Folder) { "l'essai $($Run.Trial.id) n'est pas dans « trial list »" } elseif ($wrong.Count -lt $pictures.Count) { $true } elseif ($pictures.Count) { "aucune n'est un écran : $($wrong -join ', ')" } else { 'aucune' } } "$($pictures.Count)$(if ($wrong.Count) { ", dont $($wrong -join ', ')" })"
        foreach ($path in $pictures | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Last $Shown) { Show-Picture "$($Run.Label)-$(Split-Path -Leaf $path)" $path }
    }
    Confirm-NoPassword $Run.Label (@($Run.Report) + $Run.Files)
}

function Confirm-NoPassword([string] $Label, [string[]] $Files) {
    $found = @(foreach ($file in $Files) { $text = Read-Text $file; if (@($secrets | Where-Object { $text.Contains($_) }).Count) { $file } })
    Confirm-None "Mot de passe absent, $Label" $found $Files.Count 'fichiers lus'
}

# Un essai dont tout doit être conforme, et dont ces contrôles doivent avoir été faits.
function Confirm-Good($Run, [string[]] $Right) {
    Confirm-Equal "Code de l'essai, $($Run.Label)" 0 $Run.Code
    # Coupé par ce script, il n'a pas de rapport : son code vient de dire pourquoi.
    if (-not $Run.Trial) { if (-not $Run.Stopped) { Add-Check "Rapport de l'essai, $($Run.Label)" 'ECHEC' 'aucun' }; return }
    Confirm-Report $Run $work 2
    foreach ($result in @($Run.Trial.results)) {
        $title = "$($Run.Label), $($result.scenario)"
        Confirm-None "Aucun contrôle en échec, $title" @(Get-Check $result 'failed' | ForEach-Object Text) @($result.checks).Count 'contrôles'
        $wanted = @($Right) + @(switch ("$($result.scenario)") { 'powerCut' { 'Installation / Coupure de courant' } 'reinstall' { 'Installation / Réinstallation' } })
        # La coupure n'a lieu que si Windows laisse entrer pendant sa post-installation : NTLike dit quand il n'a pas pu.
        $late = @(Get-Check $result 'review' | Where-Object Key -eq 'Installation / Coupure de courant')
        if ($late.Count) { $wanted = @($wanted | Where-Object { $_ -ne $late[0].Key }); Add-Check "Coupure de courant, $title" 'IGNORE' $late[0].Actual }
        $found = @(Get-Check $result 'right' | ForEach-Object Key)
        Confirm-None "Contrôles conformes attendus, $title" @($wanted | Where-Object { $found -notcontains $_ }) $wanted.Count 'contrôles'
    }
}

# L'installation est allée au bout, selon son rapport : Windows a été lu dans la machine, ou son disque dit qu'il a fini ; et rien ne dit
# qu'il n'a pas fini ou que sa machine a manqué.
function Test-Finished($Run) {
    if ($null -eq $Run.Trial) { return $false }
    $result = @($Run.Trial.results) | Select-Object -First 1
    $failed = @(Get-Check $result 'failed' | ForEach-Object Key)
    $right = @(Get-Check $result 'right' | ForEach-Object Key)
    ($right -contains 'Installation / Windows installé' -or $right -contains 'Installation / Installation finie') -and $failed -notcontains 'Installation / Installation finie' -and $failed -notcontains 'Installation / Machine virtuelle'
}

# Elle est allée au bout, et la machine a été lue de l'intérieur.
function Test-Installed($Run) { (Test-Finished $Run) -and "$(Get-Field (@($Run.Trial.results) | Select-Object -First 1) 'reading')" -eq 'dans la machine' }

# NTLike est entré dans la machine pour la lire : l'installation avait fini, même si cette lecture a manqué ensuite.
function Test-Entered($Run) { $null -ne $Run.Trial -and @((Get-Field (@($Run.Trial.results) | Select-Object -First 1) 'moments') | Where-Object { "$(Get-Field $_ 'text')" -eq 'Contrôle dans la machine' }).Count -gt 0 }

# Installe une ISO et garde sa machine. Si l'installation ne va pas au bout, tout ce qui l'explique est montré, et rien n'en reste.
function Invoke-Installation([string] $Label, [string] $Disc, [string[]] $Right, [string[]] $Options = @()) {
    $run = Start-Trial $Label (@($script:preset, $Disc, '--workspace', $work, '--keep') + $Options)
    Wait-Trial $run 45 -Installs
    $script:finished = (Test-Finished $run) -or (Test-Entered $run)
    if (Test-Installed $run) { $script:good = $run; $script:iso = $Disc }
    elseif (-not $run.Stopped) {
        # Finie sans Windows lisible : sa machine, gardée, est montrée puis effacée.
        foreach ($machine in @(Get-TrialMachine $run.Id)) {
            if ($machine.State -eq 'Running') { Show-Screen $machine.Name }
            Show-Installation $machine
        }
        $null = Invoke-Program @('trial', 'clean', '--workspace', $work, '--kept', '--yes', '--json')
    }
    Confirm-Good $run $Right
}

# Preset de la répétition : rien à installer, peu de mémoire. Sa limite laisse le temps de tuer et de nettoyer l'autre essai pendant qu'elle tourne ;
# elle tombe pendant le téléchargement ou la construction, et ne coûte donc rien.
function New-SmallPreset { New-TrialPreset 'petit' @{ writeToMedia = $false; bypassHardwareRequirements = $true } @{ memoryMb = 1024; timeoutMinutes = 8 } }

# Essai qui ne peut rien installer, laissé en marche. Rend sa machine ; rien s'il s'est arrêté avant de la démarrer.
function Start-Rehearsal([string] $Label) {
    $script:smallPreset = New-SmallPreset
    $script:rehearsal = Start-Trial $Label @($script:smallPreset, $emptyDisc, '--workspace', $small, '--scenario', 'twoDisks', '--json')
    $machine = Wait-Machine $script:rehearsal 8
    if ($machine) { return $machine }
    Stop-Trial $script:rehearsal 'aucune machine en marche'
    Complete-Trial $script:rehearsal
    Clear-Trial $script:rehearsal
    if ($script:rehearsal.Trial) { foreach ($check in Get-Check @($script:rehearsal.Trial.results)[0] 'failed') { Write-Host "  $($check.Text) $($check.Detail)" } }
}

# Ce que « trial clean » dit de chaque machine, par son nom : essai en cours, effacée.
function Invoke-Clean([string[]] $Options) {
    $answer = Invoke-Program (@('trial', 'clean', '--json', '--yes') + $Options)
    if ($answer.Code -ne 0) { throw "trial clean : code $($answer.Code) $($answer.Errors)" }
    $said = @{}
    foreach ($entry in ConvertFrom-JsonList $answer.Text) { $said["$($entry.name)"] = "$($entry.busy) $($entry.erased)"; Write-Host "  $($entry.name) : en cours $($entry.busy), effacée $($entry.erased)" }
    $said
}

# Le fichier n'est plus tenu par personne : sa taille et sa date sont alors les vraies.
function Wait-Closed([string] $Path) {
    foreach ($attempt in 1..30) {
        try { [IO.File]::Open((Convert-Path -LiteralPath $Path), 'Open', 'Read', 'None').Close(); return } catch { Start-Sleep -Seconds 2 }
    }
    Write-Host "$Path est encore ouvert."
}

# Lecture faite dans la machine, par Windows PowerShell. Une valeur illisible n'empêche pas de lire les autres.
$guestReading = {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $readings = [ordered]@{
        'Nom' = { $env:COMPUTERNAME }
        'Édition' = { (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID }
        'Langue' = { (Get-CimInstance -ClassName Win32_OperatingSystem).MUILanguages -join ', ' }
        'Fuseau horaire' = { (Get-TimeZone).Id }
        'Compte administrateur' = { '{0} {1}' -f $env:USERNAME, (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
        'Construction' = { (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\NTLike\Build').Id }
        'Service SysMain' = { '{0} {1}' -f (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\SysMain').Start, (Get-Service -Name SysMain).Status }
        'Solitaire installé' = { @(Get-AppxPackage -AllUsers -Name 'Microsoft.MicrosoftSolitaireCollection' | ForEach-Object { $_.PackageFullName }) -join ', ' }
        'Solitaire provisionné' = { @(Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq 'Microsoft.MicrosoftSolitaireCollection' } | ForEach-Object { $_.PackageName }) -join ', ' }
        'Solitaire inscrit' = { @(Get-ChildItem -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore\Applications' | ForEach-Object { $_.PSChildName } | Where-Object { $_ -like 'Microsoft.MicrosoftSolitaireCollection_*' }) -join ', ' }
        'Commande' = { [IO.File]::ReadAllText('C:\fait.txt').Trim() }
        'Restes des contrôles' = { @(Get-ChildItem -Path 'C:\Windows\Temp\NTLike-Essai-*' -Force | ForEach-Object { $_.Name }) -join ', ' }
        'Démarrage sécurisé' = { Confirm-SecureBootUEFI }
        'Puce TPM' = { (Get-Tpm).TpmPresent }
        'Cartes réseau branchées' = { @(Get-NetAdapter | Where-Object { $_.Status -eq 'Up' }).Count }
        'Réponses' = { foreach ($file in 'Panther\unattend.xml', 'Panther\unattend-original.xml', 'Panther\Unattend\unattend.xml', 'System32\Sysprep\unattend.xml') { $path = Join-Path $env:SystemRoot $file; if (Test-Path -LiteralPath $path) { "$path`n" + [IO.File]::ReadAllText($path) } } }
    }
    $values = [ordered]@{}
    foreach ($name in $readings.Keys) { $values[$name] = try { & $readings[$name] } catch { "illisible : $($_.Exception.Message)" } }
    [pscustomobject] $values
}

# Contrôles que l'essai d'une image conforme doit tous donner.
$awaited = 'Installation / Windows installé', 'Installation / Post-installation', 'Nom et domaine / Nom', 'Comptes / Testeur', 'Région / Langue de Windows', 'Région / Fuseau horaire',
    'Composants / Conforme au preset', 'Services / Conforme au preset', 'Logiciels / Commande', 'Secrets / Secrets du preset'
$awaitedOfBuild = $awaited + 'Image / Image de cette construction' + 'Installation / Édition'

$isRemote = $Image -match '^https://'
$script:download = $null
try {
    # Le programme du téléchargement ne reçoit que cette fonction : Common.ps1 règle une console, qu'il n'a peut-être pas.
    if ($isRemote) {
        $script:download = Start-Job { param([string] $Function, [string] $Url, [string] $Path) $ErrorActionPreference = 'Stop'; . ([scriptblock]::Create($Function)); Save-Download $Url $Path } -ArgumentList "function Save-Download { ${function:Save-Download} }", $Image, $source
    }

    Invoke-Part 'Programme et Hyper-V' {
        $answer = Invoke-Program @('version')
        if ($answer.Code -ne 0) { throw "ntlike ne démarre pas : code $($answer.Code)" }
        Write-Host $answer.Text
        $answer = Invoke-Program @('trial', 'host', '--workspace', $small, '--json')
        Write-Host $answer.Text
        $hyperV = $answer.Text | ConvertFrom-Json
        Confirm-Equal 'ntlike trial host' '0 hyperV ready' "$($answer.Code) $(Get-Field $hyperV 'engine') $(Get-Field $hyperV 'state')"
        if ($answer.Code -ne 0) { throw "Hyper-V n'est pas prêt : $(Get-Field $hyperV 'problem') $(Get-Field $hyperV 'detail')" }
        $script:hostReady = $true
        # Sans dispense, Windows 11 exige toute cette mémoire, et NTLike n'en donne alors pas moins : elle n'est promise que s'il en reste
        # largement, le programme et ses lectures tournant à côté de la machine.
        $script:memory = Get-VmMemory $MemoryMegabytes -Reserve 1000
        Remove-OtherMachine
        New-OtherMachine
        $script:before = Get-OthersState
        Write-Host $script:before
        # Le commutateur témoin vient d'être créé : « trial host » est relu.
        $hyperV = (Invoke-Program @('trial', 'host', '--workspace', $small, '--json')).Text | ConvertFrom-Json
        Confirm-Equal 'Commutateurs, selon trial host' (@(Get-VMSwitch | ForEach-Object Name | Sort-Object) -join ', ') (@((Get-Field $hyperV 'switches') | ForEach-Object name | Sort-Object) -join ', ')
        New-SmallDisc $emptyDisc 'lisez-moi.txt'
        New-SmallDisc $answeredDisc 'autounattend.xml'
        $script:discHash = (Get-FileHash -LiteralPath $emptyDisc).Hash
    }

    Invoke-Part 'Répétition : une machine, deux disques, des réponses' -Possible ([bool] $script:discHash) {
        # Réponses à donner sur un second lecteur, sauf si le disque optique en porte : NTLike le dit avant de rien créer.
        $preset = New-SmallPreset
        $planned = foreach ($disc in $emptyDisc, $answeredDisc) {
            $plan = (Invoke-Program @('trial', 'run', $preset, $disc, '--workspace', $small, '--scenario', 'twoDisks', '--what-if', '--json')).Text | ConvertFrom-Json
            @((Get-Field $plan 'additions') | Where-Object { $_ -match 'réponses' }) -join ', '
        }
        Confirm-Equal 'Réponses prévues : sur un second lecteur, sauf si le disque optique en porte' 'Fichier de réponses du preset, sur un second lecteur | ' ($planned -join ' | ')
        $machine = Start-Rehearsal 'repetition'
        if (-not $machine) {
            # Un ordinateur sans puce TPM à donner peut refuser de démarrer la machine.
            $script:hasTpm = $false
            $machine = Start-Rehearsal 'repetition-sans-tpm'
            if (-not $machine) { $script:hasTpm = $true; $script:canStart = $false; throw 'Aucune machine ne démarre avec deux disques et un disque de réponses.' }
            Add-Check 'Puce TPM virtuelle' 'IGNORE' "une machine n'y démarre que sans elle"
        }
        $script:canStart = $true
        $script:rehearsalMachine = $machine
        $name = $machine.Name
        if ($script:hasTpm -and -not (Read-HyperV { Get-VMSecurity -VMName $name -ErrorAction Stop }).TpmEnabled) {
            $script:hasTpm = $false
            $script:toldNoTpm = $true
            Add-Check 'Puce TPM virtuelle' 'IGNORE' "Hyper-V ne la donne pas à la machine"
        }
        $vm = Read-HyperV { Get-VM -Name $name -ErrorAction Stop }
        Confirm-Equal 'Mémoire et processeurs' '1024 Mo fixes, 2' ('{0} Mo {1}, {2}' -f ($vm.MemoryStartup / 1MB), $(if ($vm.DynamicMemoryEnabled) { 'variables' } else { 'fixes' }), $vm.ProcessorCount)
        Confirm-Equal 'Démarrage sécurisé' 'On MicrosoftWindows' (Read-HyperV { Get-VMFirmware -VMName $name -ErrorAction Stop } | ForEach-Object { "$($_.SecureBoot) $($_.SecureBootTemplate)" })
        Confirm-Equal 'Disques' 'systeme.vhdx, donnees.vhdx' (@(Read-HyperV { Get-VMHardDiskDrive -VMName $name -ErrorAction Stop } | Sort-Object ControllerLocation | ForEach-Object { [IO.Path]::GetFileName("$($_.Path)") }) -join ', ')
        Confirm-Equal 'Lecteurs optiques' 'vide.iso, reponses.iso' (@(Read-HyperV { Get-VMDvdDrive -VMName $name -ErrorAction Stop } | Sort-Object ControllerLocation | ForEach-Object { [IO.Path]::GetFileName("$($_.Path)") }) -join ', ')
        $adapters = @(Read-HyperV { Get-VMNetworkAdapter -VMName $name -ErrorAction Stop })
        Confirm-Equal 'Carte réseau sans commutateur' '1 : ' ('{0} : {1}' -f $adapters.Count, (@($adapters | ForEach-Object SwitchName) -join ', '))
    }

    Invoke-Part 'Essai tué, puis nettoyé' -Possible ([bool] $script:smallPreset) {
        $run = Start-Trial 'coupe' @($script:smallPreset, $answeredDisc, '--workspace', $small, '--scenario', 'normal')
        $machine = Wait-Machine $run 8
        if (-not $machine) { $script:canStart = [bool] $script:canStart; Stop-Trial $run 'aucune machine en marche'; Complete-Trial $run; Clear-Trial $run; throw 'Aucune machine ne démarre.' }
        $script:canStart = $true
        # Ce disque optique porte déjà des réponses : la machine ne doit pas en recevoir d'autres sur un second lecteur.
        $name = $machine.Name
        Confirm-Equal 'Lecteurs optiques de cet essai : son disque seul' 'repondu.iso' (@(Read-HyperV { Get-VMDvdDrive -VMName $name -ErrorAction Stop } | ForEach-Object { [IO.Path]::GetFileName("$($_.Path)") }) -join ', ')
        # La répétition, si elle dure encore, est l'essai d'un autre programme : elle aussi doit rester.
        $other = if ($script:rehearsalMachine -and -not $script:rehearsal.Process.HasExited) { $script:rehearsalMachine.Name }
        $said = Invoke-Clean '--workspace', $small
        Confirm-Equal 'Essai en cours, laissé par trial clean' 'True False' $said[$machine.Name]
        Confirm-Equal 'Sa machine, encore en marche' 'Running' (@(Get-TrialMachine $run.Id | ForEach-Object State) -join ', ')
        if ($other) {
            # La répétition peut finir d'elle-même entre-temps : sa machine n'est attendue en marche que tant qu'elle n'a rien dit d'autre.
            $state = @(Get-TrialMachine $script:rehearsal.Id | ForEach-Object State) -join ', '
            if ($state -ne 'Running') { Start-Sleep -Seconds 3 }
            Show-TrialOutput $script:rehearsal
            if ($script:rehearsal.Moment -like 'Machine démarrée*') {
                Confirm-Equal 'Répétition en cours, laissée par trial clean' 'True False' $said[$other]
                Confirm-Equal 'Machine de la répétition, encore en marche' 'Running' $state
            }
            else { Add-Check 'Répétition en cours, laissée par trial clean' 'IGNORE' "elle finissait déjà : $($script:rehearsal.Moment)" }
        }
        Stop-Trial $run 'exprès'
        Complete-Trial $run
        Confirm-Equal 'Machine laissée par le programme tué' 'Running' (@(Get-TrialMachine $run.Id | ForEach-Object State) -join ', ')
        $said = Invoke-Clean '--workspace', $small
        Confirm-Equal 'Essai tué, effacé par trial clean' 'False True' $said[$machine.Name]
        Confirm-Equal 'Machine et dossier de l''essai tué' '0 False' "$(@(Get-TrialMachine $run.Id).Count) $(Test-Path -LiteralPath (Split-Path -Parent $machine.Folder))"
        Confirm-Equal 'Autres machines et commutateurs, après trial clean' $script:before (Get-OthersState)
    }

    # Hyper-V prêt, l'installation est tentée même si la répétition n'a pas pu être préparée ; pas si aucune machine n'a démarré.
    Invoke-Part 'Image de départ' -Possible ($script:hostReady -and $false -ne $script:canStart) {
        if ($script:download) {
            try { Receive-Job -Job $script:download -Wait -AutoRemoveJob } catch { Write-Host "Téléchargement en arrière-plan : $($_.Exception.Message)" }
            $script:download = $null
        }
        if ($isRemote) { Save-Download $Image $source; $script:Image = $source }
        Assert-Input
        $script:edition = Read-Edition
        $script:edition | Format-List | Out-String | Write-Host
        $script:language = $script:edition.Language
        $preset = New-TrialPreset 'poste' -Parts (New-ImagePart 'SysMain')
        Confirm-Preset $preset $builtDisc
        $script:preset = $preset
    }

    Invoke-Part 'Construction' -Possible ([bool] $script:preset) {
        if (-not (Test-Time 'Construction' 20)) { return }
        $record = Join-Path $ReportDirectory 'construction.txt'
        if (Test-Path -LiteralPath $record) { Remove-Item -LiteralPath $record -Force }
        $code = Invoke-Logged $Program @('build', $script:preset, '--source', $Image, '--index', "$Index", '--iso', $builtDisc, '--workspace', $work, '--yes', '--verbose') -LogFile $record
        Show-Build $work ($code -ne 0)
        Confirm-Equal 'ntlike build' 0 $code
        if ($code -ne 0 -or -not (Test-Path -LiteralPath $builtDisc)) { throw 'Aucune ISO construite.' }
        $script:build = "$(Get-Field (Get-Journal $work) 'id')"
        # Le jeu était dans l'image si DISM a reçu l'ordre de le retirer : le chercher dans la machine prouvera alors quelque chose.
        $script:hadGame = @($record, (Join-Path $work 'Logs\dism.log') | Where-Object { (Test-Path -LiteralPath $_) -and (Select-String -LiteralPath $_ -Pattern 'Remove-ProvisionedAppxPackage.+Microsoft\.MicrosoftSolitaireCollection' -Quiet) }).Count -gt 0
        Write-Host "Retrait du jeu par DISM : $($script:hadGame)"
        $script:isoState = Get-FileState $builtDisc
        $script:iso = $builtDisc
        if ($isRemote) { Remove-Item -LiteralPath $source -Force }
    }

    Invoke-Part 'Fin de la répétition' -Possible ($null -ne $script:rehearsalMachine) {
        $run = $script:rehearsal
        if (-not $run.Code) { Wait-Trial $run 25 }
        Confirm-Equal 'Code de la répétition' 10 $run.Code
        if (-not $run.Trial) { if ($run.Stopped) { return }; throw "La répétition n'a pas de rapport." }
        Confirm-Report $run $small 1
        $result = @($run.Trial.results)[0]
        Confirm-Equal 'Son seul échec : l''installation' 'Installation / Installation finie' (@(Get-Check $result 'failed' | ForEach-Object Key) -join ', ')
        Confirm-Equal 'Second disque intact' 'Disques / Second disque intact' (@(Get-Check $result 'right' | ForEach-Object Key) -join ', ')
        Confirm-Equal 'Puce TPM refusée par Hyper-V : dite par NTLike' $script:toldNoTpm ([bool] @($result.moments | Where-Object { "$(Get-Field $_ 'text')" -like 'Sans puce TPM*' }).Count)
        Confirm-That 'Sortie --json : le rapport seul' { (Read-Text $run.Files[0] | ConvertFrom-Json).id -eq $run.Trial.id } $run.Trial.id
        Confirm-Equal 'Machine, disques et réponses effacés' '0 False' "$(@(Get-TrialMachine $run.Id).Count) $(Test-Path -LiteralPath $script:rehearsalMachine.Folder)"
        Confirm-Equal 'Disque optique intact' $script:discHash (Get-FileHash -LiteralPath $emptyDisc).Hash
    }

    Invoke-Part 'Installation sans réseau' -Possible ([bool] $script:iso) {
        if (-not (Test-Time 'Installation sans réseau' 25)) { return }
        # Sans image : celle de la dernière construction de ce preset.
        $answer = Invoke-Program @('trial', 'run', $script:preset, '--workspace', $work, '--scenario', 'twoDisks', '--what-if', '--json')
        Write-Host $answer.Text
        $plan = $answer.Text | ConvertFrom-Json
        $subject = Get-Field $plan 'image'
        $chosen = Get-Field $plan 'edition'
        Confirm-Equal 'Image, construction et édition prévues' "$([IO.Path]::GetFullPath($builtDisc)) | $($script:build) | $Index" "$([IO.Path]::GetFullPath("$(Get-Field $subject 'path')")) | $(Get-Field $subject 'buildId') | $(Get-Field $chosen 'index')"
        # NTLike lit le nom que l'image porte, DISM celui qu'elle montre : d'une image traduite, ce ne sont pas les mêmes.
        Confirm-That "Nom de l'édition prévue : un de ceux de l'image" { $script:edition.Names -contains "$(Get-Field $chosen 'name')" } "« $(Get-Field $chosen 'name') » parmi « $($script:edition.Names -join ' », « ') »"
        # Seul le manque de place sur le disque de l'essai est une remarque légitime.
        Confirm-Equal 'Remarques sur l''essai prévu' '' (@((Get-Field $plan 'issues') | Where-Object { $_ -and $_.code -ne 'NTL-VM-013' } | ForEach-Object { "$($_.code) $($_.message)" }) -join ' ; ')
        # L'ISO porte ses réponses : aucun second lecteur ne doit lui en donner d'autres.
        Confirm-Equal 'Ajouts prévus : un second disque, pas de réponses' 'Second disque avec un fichier témoin' (@((Get-Field $plan 'additions') | Where-Object { $_ -match 'disque|réponses' }) -join ', ')
        Invoke-Installation 'conforme' $builtDisc ($awaitedOfBuild + 'Disques / Second disque intact') '--scenario', 'twoDisks'
    }

    # Seconde chance d'une installation qui ne finit pas. Finie mais illisible, elle le serait autant avec un réseau. Vingt-cinq minutes
    # suffisent à celle qui aboutit ; une autre est coupée à la limite du script.
    $title = 'Installation avec un réseau, sans les exigences de Windows 11'
    if ($script:iso -and -not $script:good -and -not $script:finished -and (Test-Time $title 25)) {
        Invoke-Part $title {
            Initialize-TestNetwork
            $script:before = Get-OthersState
            $script:preset = New-TrialPreset 'poste-reseau' @{ bypassHardwareRequirements = $true; disableDynamicUpdate = $true } @{ switch = $script:NetworkName } (New-ImagePart 'SysMain')
            $code = Invoke-Logged $Program @('unattend', 'generate', $script:preset, '--output', (Join-Path $media 'autounattend.xml'), '--architecture', 'amd64')
            if ($code -ne 0) { throw "Fichier de réponses : code $code" }
            $code = Invoke-Logged $Program @('iso', 'create', $media, '--output', $networkDisc, '--workspace', $work)
            if ($code -ne 0 -or -not (Test-Path -LiteralPath $networkDisc)) { throw "ISO : code $code" }
            Invoke-Installation 'avec-reseau' $networkDisc $awaited
        }
    }
    elseif ($script:iso -and -not $script:good -and $script:finished) { Add-Check $title 'IGNORE' "l'installation est allée au bout : un réseau n'y changerait rien" }
    try { if (Test-Path -LiteralPath $media) { Remove-Item -LiteralPath $media -Recurse -Force } } catch { Write-Host "$media reste : $($_.Exception.Message)" }

    Invoke-Part 'Second disque de la machine gardée, lu sans NTLike' -Possible ($null -ne $script:good -and $script:good.Label -eq 'conforme') {
        $machine = Get-TrialMachine $script:good.Id | Select-Object -First 1
        if (-not $machine) { throw "La machine n'a pas été gardée." }
        # NTLike l'éteint pour relire ce disque ; sinon elle l'est ici.
        Write-Host "$($machine.Name) : $($machine.State)"
        Stop-Machine $machine.Name
        $disk = Join-Path $machine.Folder 'donnees.vhdx'
        Wait-Closed $disk
        Confirm-Equal 'Fichier témoin du second disque, après l''installation' 'temoin.bin 16777216' (@(Get-DiskFile $disk) -join ', ')
    }

    Invoke-Part 'Machine gardée, lue sans NTLike' -Possible ($null -ne $script:good) {
        $machine = Get-TrialMachine $script:good.Id | Select-Object -First 1
        if (-not $machine) { throw "La machine n'a pas été gardée." }
        Confirm-Equal 'Machine gardée' "$(@($script:good.Trial.results)[0].machine) True" "$($machine.Name) $($machine.Kept)"
        $name = $machine.Name
        $switch = "$(Get-Field $script:good.Trial.hardware 'switch')"
        Confirm-Equal 'Commutateur de sa carte réseau' $switch (@(Read-HyperV { Get-VMNetworkAdapter -VMName $name -ErrorAction Stop } | ForEach-Object SwitchName) -join ', ')
        # Un disque de réponses porterait des mots de passe : il ne reste ni dans la machine ni dans son dossier.
        $discs = @(Read-HyperV { Get-VMDvdDrive -VMName $name -ErrorAction Stop } | ForEach-Object { [IO.Path]::GetFileName("$($_.Path)") }) + @(Get-ChildItem -LiteralPath $machine.Folder -Filter '*.iso' | ForEach-Object Name)
        Confirm-Equal 'Disques optiques de la machine gardée : son ISO seule' (Split-Path -Leaf $script:iso) ($discs -join ', ')
        if ($machine.State -ne 'Running') { Start-VM -Name $name }
        $guest = Read-Guest $name $guestReading
        $expected = [ordered]@{
            'Nom' = 'ESSAI-VM'; 'Édition' = $script:edition.Id; 'Langue' = $script:language; 'Fuseau horaire' = 'Romance Standard Time'; 'Compte administrateur' = 'Testeur True'
            'Service SysMain' = '4 Stopped'; 'Commande' = 'fait'; 'Restes des contrôles' = ''
            'Démarrage sécurisé' = $true; 'Puce TPM' = $script:hasTpm; 'Cartes réseau branchées' = $(if ($switch) { 1 } else { 0 })
        }
        if ($script:good.Label -eq 'conforme') { $expected['Construction'] = $script:build }
        foreach ($key in $expected.Keys) { Confirm-Equal "Dans la machine : $key" $expected[$key] $guest.$key }
        # Le jeu retiré de l'image : ni installé, ni prévu pour les prochains comptes, par trois lectures dont une au moins doit aboutir.
        $game = @('Solitaire installé', 'Solitaire provisionné', 'Solitaire inscrit' | ForEach-Object { "$($guest.$_)" })
        $unread = @($game | Where-Object { $_ -like 'illisible*' })
        $found = @($game | Where-Object { $_ -and $_ -notlike 'illisible*' })
        Confirm-That 'Dans la machine : Solitaire retiré' { if ($found.Count) { $found -join ', ' } elseif ($unread.Count -eq $game.Count) { $unread -join ' ; ' } else { $true } } "$($game.Count - $unread.Count) lectures sur $($game.Count), $(if ($script:hadGame) { 'retiré par DISM à la construction' } else { 'aucun retrait vu à la construction' })"
        $answers = @($guest.'Réponses' | Where-Object { $_ })
        $left = @($answers | Where-Object { $text = $_; @($secrets | Where-Object { $text.Contains($_) }).Count -or $text -match '^illisible' } | ForEach-Object { ($_ -split "`n")[0] })
        Confirm-That 'Aucun mot de passe dans les fichiers de réponses restés' { if ($left.Count) { $left -join ', ' } else { $true } } "$($answers.Count) lus"
        Confirm-Equal 'Machine gardée, laissée par trial clean' 'False False' (Invoke-Clean '--workspace', $work)[$name]
    }

    Invoke-Part 'Même disque, autre preset' -Possible ($null -ne $script:good) {
        if (-not (Test-Time 'Même disque, autre preset' 10)) { return }
        $machine = Get-TrialMachine $script:good.Id | Select-Object -First 1
        if (-not $machine) { throw "La machine n'a pas été gardée." }
        Stop-Machine $machine.Name
        $disk = Join-Path $machine.Folder 'systeme.vhdx'
        Wait-Closed $disk
        $state = Get-FileState $disk
        $preset = New-TrialPreset 'autre' @{ writeToMedia = $false; embedInImage = $true; computerName = 'ESSAI-AUTRE'; localAccounts = @() } @{ timeoutMinutes = 20 } (New-ImagePart 'SysMain', 'Spooler')
        $run = Start-Trial 'autre' @($preset, $disk, '--workspace', $work, '--user', 'Testeur', '--password-env', 'NTLIKE_ESSAI_MOTDEPASSE')
        Wait-Trial $run 45
        Confirm-Equal "Code de l'essai, autre preset" 10 $run.Code
        if (-not $run.Trial) { if ($run.Stopped) { return }; throw "L'essai n'a pas de rapport." }
        $script:bad = $run
        Confirm-Report $run $work 1
        $known = @(Get-Check @($script:good.Trial.results)[0] 'failed' | ForEach-Object Key)
        Confirm-Equal 'Seuls nouveaux échecs : le nom et le service' 'Nom et domaine / Nom, Services / Spooler' (@(Get-Check @($run.Trial.results)[0] 'failed' | ForEach-Object Key | Where-Object { $known -notcontains $_ } | Sort-Object) -join ', ')
        Confirm-Equal 'Machine de cet essai effacée' 0 @(Get-TrialMachine $run.Id).Count
        Wait-Closed $disk
        Confirm-Equal 'Disque essayé intact' $state (Get-FileState $disk)
    }

    Invoke-Part 'compare, show, list, delete' -Possible ($null -ne $script:bad) {
        $first = $script:good.Trial.id
        $second = $script:bad.Trial.id
        $answer = Invoke-Program @('trial', 'compare', $first, $second, '--workspace', $work, '--json', '--output', (Join-Path $ReportDirectory 'comparaison.html'))
        $comparison = $answer.Text | ConvertFrom-Json
        Confirm-Equal 'ntlike trial compare' '10 True' "$($answer.Code) $(Get-Field $comparison 'isWorse')"
        $worse = @((Get-Field $comparison 'differences') | Where-Object { $_ -and $_.isWorse } | ForEach-Object { "$($_.section) / $($_.name)" })
        Confirm-None 'Le nom et le service y sont moins bons' @('Nom et domaine / Nom', 'Services / Spooler' | Where-Object { $worse -notcontains $_ }) $worse.Count 'différences en moins bien'
        $page = Join-Path $ReportDirectory 'conforme.html'
        Confirm-Equal 'ntlike trial show' 0 (Invoke-Program @('trial', 'show', $first, '--workspace', $work, '--output', $page)).Code
        $shown = @(@($script:good.Trial.results)[0].moments | Where-Object { Get-Field $_ 'screen' }).Count
        Confirm-Equal 'Captures dans la page' $shown ([regex]::Matches((Read-Text $page), 'src="data:image/').Count)
        Confirm-NoPassword 'pages' @($page, (Join-Path $ReportDirectory 'comparaison.html'))
        Confirm-Equal 'ntlike trial delete' 0 (Invoke-Program @('trial', 'delete', $second, '--workspace', $work, '--json')).Code
        $ids = @(ConvertFrom-JsonList (Invoke-Program @('trial', 'list', '--workspace', $work, '--json')).Text | ForEach-Object id)
        Confirm-Equal 'Essai effacé avec son dossier, l''autre gardé' 'False False True' "$($ids -contains $second) $(Test-Path -LiteralPath $script:bad.Folder) $($ids -contains $first)"
    }

    if ($script:good) {
        Invoke-Part 'Machine gardée, effacée' {
            $machine = Get-TrialMachine $script:good.Id | Select-Object -First 1
            if (-not $machine) { throw "La machine n'a pas été gardée." }
            Confirm-Equal 'ntlike trial clean --kept' 'False True' (Invoke-Clean '--workspace', $work, '--kept')[$machine.Name]
            Confirm-Equal 'Machine et disques effacés' '0 False' "$(@(Get-TrialMachine $script:good.Id).Count) $(Test-Path -LiteralPath $machine.Folder)"
        }
    }

    $title = 'Coupure de courant et réinstallation'
    if ($Quick) { Add-Check $title 'IGNORE' '-Quick' }
    elseif (-not $script:good) { Add-Check $title 'IGNORE' "aucune installation n'a abouti" }
    else {
        # Une installation de plus pour la coupure, deux pour la réinstallation.
        $minutes = $script:good.Trial.seconds / 60
        $scenarios = @('powerCut')
        if ($script:Clock.Elapsed.TotalMinutes + 3 * $minutes + 10 -le $TimeLimit) { $scenarios += 'reinstall' }
        else { Add-Check 'Réinstallation' 'ECHEC' ('{0:N0} min passées, trois installations de {1:N0} min à faire, {2} au plus' -f $script:Clock.Elapsed.TotalMinutes, $minutes, $TimeLimit) }
        if (Test-Time $title ($minutes + 6)) {
            Invoke-Part $title {
                $run = Start-Trial 'coupure' (@($script:preset, $script:iso, '--workspace', $work, '--timeout', '60') + @($scenarios | ForEach-Object { '--scenario', $_ }))
                Wait-Trial $run 150 -Installs
                Confirm-Equal 'Scénarios joués' ($scenarios -join ', ') (@(if ($run.Trial) { $run.Trial.results | ForEach-Object scenario }) -join ', ')
                Confirm-Good $run $(if ($script:good.Label -eq 'conforme') { $awaitedOfBuild } else { $awaited })
                $cut = @(if ($run.Trial) { @($run.Trial.results)[0].moments | ForEach-Object { "$(Get-Field $_ 'text')" } | Where-Object { $_ -like 'Courant coupé*' } })
                if ($cut.Count) { Confirm-Equal 'Moment de la coupure' 'Courant coupé pendant la post-installation' ($cut -join ', ') }
            }
        }
    }

    Invoke-Part 'Rien ne reste, rien d''autre n''a changé' -Possible ([bool] $script:before) {
        Confirm-Equal "Machines d'essai restantes" '' (@(Get-TrialMachine | ForEach-Object Name) -join ', ')
        Confirm-None "Aucun fichier de machine dans les espaces de travail" @(Get-ChildItem -Path (Join-Path $small 'Essais'), (Join-Path $work 'Essais') -Recurse -File -ErrorAction SilentlyContinue | Where-Object Name -match '\.a?vhdx$|^essai\.json$|^reponses\.iso$' | ForEach-Object FullName) 2 'espaces de travail'
        Confirm-Equal 'Autres machines et commutateurs' $script:before (Get-OthersState)
        if ($script:build) { Confirm-Equal 'ISO construite intacte et fermée' "$($script:isoState), False" "$(Get-FileState $builtDisc), $((Get-DiskImage -ImagePath $builtDisc).Attached)" }
        $texts = @(foreach ($folder in $small, $work) { foreach ($part in 'Logs', 'Essais', 'Constructions', 'Temp') { Get-ChildItem -Path (Join-Path $folder $part) -Recurse -File -ErrorAction SilentlyContinue | Where-Object Name -match '\.(log|json|html|txt|xml|ps1)$' | ForEach-Object FullName } })
        $texts += @(Get-ChildItem -LiteralPath $ReportDirectory -File | Where-Object Name -match '\.(txt|json|html)$' | ForEach-Object FullName)
        Confirm-NoPassword 'journaux et rapports' $texts
    }
}
catch { Add-Check 'Essai mené au bout' 'ECHEC' $_.Exception.Message; Write-Host $_.ScriptStackTrace }
finally {
    foreach ($run in $script:runs) { try { Stop-Trial $run 'fin du script'; foreach ($stream in $run.Streams) { $stream.Close() } } catch { Write-Host "Essai $($run.Label) : $($_.Exception.Message)" } }
    if ($script:download) { try { Remove-Job -Job $script:download -Force } catch { Write-Host "Téléchargement : $($_.Exception.Message)" } }
    foreach ($machine in @(try { Get-TrialMachine } catch { Write-Host "Hyper-V : $($_.Exception.Message)" })) { try { Stop-Machine $machine.Name -Cut; Remove-VM -Name $machine.Name -Force } catch { Write-Host "$($machine.Name) reste : $($_.Exception.Message)" } }
    try { Remove-OtherMachine } catch { Write-Host "Machines étrangères : $($_.Exception.Message)" }
    Clear-Work @($small, $work, $emptyDisc, $answeredDisc, $source, "$source.partiel", $builtDisc, $networkDisc)
}
exit [Math]::Min(1, (Save-Checks $ReportDirectory 'essai'))
