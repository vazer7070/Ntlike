<#
.SYNOPSIS
  Écrit de vraies clés d'installation avec « ntlike usb create », les relit sans NTLike, puis les fait démarrer dans Hyper-V.
.DESCRIPTION
  Avant de télécharger l'image : disque virtuel vide vu par « usb list », disque de Windows refusé, petite clé écrite d'un dossier.
  1. Clé MBR (FAT32, install.wim découpé), puis clé FAT32 et NTFS dont la création est tuée en pleine copie et redemandée, puis clé GPT. Chacune
     est comparée à l'ISO : partitions, étiquette, chaque fichier par son empreinte, image découpée relue par DISM, code d'amorçage de bootsect.
  2. Démarrages, la clé étant le premier disque et un disque vide de 64 Go la cible. Le fichier de réponses est sur un DVD, car l'installation de
     Windows ne le cherche que sur un support amovible et Hyper-V montre la clé comme un disque fixe. Un petit disque reçoit ce que WinPE voit.
     Preuve : la cible dépasse la taille d'install.wim et porte un Windows ; la clé n'a pas changé.
       - clé MBR, UEFI avec Secure Boot, disque choisi par la règle « seulement s'il n'y en a qu'un » ;
       - clé MBR, BIOS, programme d'installation de Windows seul ;
       - clé FAT32 et NTFS, UEFI, programme d'installation de Windows seul.
     Si le micrologiciel d'Hyper-V refuse un disque MBR, le même contenu démarre d'une clé GPT : elle dit si la faute est à la clé.
  Sans -Quick : la première installation va jusqu'à la première session ; clé GPT démarrée en UEFI, clé FAT32 et NTFS en BIOS avec la règle ;
  fichier de réponses posé sur la clé elle-même ; ISO Ubuntu copiée telle quelle, relue et démarrée.
  À lancer en administrateur sur une machine d'essai avec Hyper-V : 45 Go libres avec -Quick, 60 sans.
.EXAMPLE
  .\Test-UsbKey.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\cle -Quick
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    # ISO de Windows : fichier, ou adresse https.
    [Parameter(Mandatory)] [string] $Image,
    [string] $WorkDirectory = 'D:\cle',
    [string] $ReportDirectory,
    [string] $LinuxImage = 'https://releases.ubuntu.com/26.04.1/ubuntu-26.04.1-live-server-amd64.iso',
    [int] $Index = 1,
    [int] $MemoryMegabytes = 4096,
    # Minutes après lesquelles aucune partie longue ne commence : ce qui reste est en échec.
    [int] $TimeLimit = 75,
    [switch] $Quick
)
. (Join-Path $PSScriptRoot 'Common.ps1')
. (Join-Path $PSScriptRoot 'Images.ps1')

$machine = 'ntlike-cle'
if (-not $ReportDirectory) { $ReportDirectory = Join-Path $WorkDirectory 'rapport' }
$workspace = Join-Path $WorkDirectory 'espace'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $ReportDirectory | Out-Null
$Program = (Resolve-Path -LiteralPath $Program).ProviderPath
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$env:NTLIKE_ESSAI_MOTDEPASSE" }

# Taille que la cible ne dépasse qu'avec une image appliquée : copié, install.wim ferait 6,2 Go ; appliquée, l'image en fait 12,9, et la première
# partie d'un install.wim découpé n'en donne pas dix à elle seule.
$appliedBytes = 10GB
$windowsShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$dismProgram = Join-Path $env:SystemRoot 'System32\dism.exe'

$script:KeyFiles = @{}          # fichier VHDX de chaque clé finie
$script:KeyState = @{}          # contenu de chaque clé, relu après chaque démarrage
$script:AnswerFiles = @{}
$script:RuleScripts = $null     # dossier de disks.vbs et layout.txt
$script:SourceFiles = $null     # fichiers de l'ISO : date, taille et empreinte
$script:SourceInfo = $null      # ce que DISM dit d'install.wim
$script:BootCode = $null        # code d'amorçage écrit par le bootsect du support sur un disque témoin
$script:MbrStarts = $null       # le micrologiciel UEFI d'Hyper-V démarre la clé MBR

# --- Temps ---

# Vrai s'il reste assez de temps ; sinon, la partie laissée est un échec : l'essai n'a rien prouvé d'elle.
function Test-Time([string] $Part, [int] $Minutes) {
    if ($script:Clock.Elapsed.TotalMinutes + $Minutes -le $TimeLimit) { return $true }
    Add-Check $Part 'ECHEC' ('pas commencé : {0:N0} min passées, limite {1}' -f $script:Clock.Elapsed.TotalMinutes, $TimeLimit)
    $false
}

# --- Disques virtuels ---

function New-Disk([string] $File, [long] $Size) {
    if (Test-Path -LiteralPath $File) { Remove-Item -LiteralPath $File -Force }
    New-VHD -Path $File -SizeBytes $Size -Dynamic | Out-Null
}

# Attache un disque virtuel et rend son numéro.
function Connect-Disk([string] $File) {
    # Hyper-V peut tenir le fichier un instant après l'arrêt de la machine.
    for ($try = 1; -not (Get-DiskImage -ImagePath $File).Attached; $try++) {
        try { Mount-DiskImage -ImagePath $File -Access ReadWrite | Out-Null } catch { if ($try -ge 5) { throw }; Start-Sleep -Seconds 3 }
    }
    # Sans numéro, le disque 0 serait celui de Windows : mieux vaut s'arrêter.
    foreach ($attempt in 1..20) {
        $number = (Get-DiskImage -ImagePath $File).Number
        if ($null -ne $number -and [string](Get-Disk -Number $number -ErrorAction SilentlyContinue).BusType -eq 'File Backed Virtual') { return [int] $number }
        Start-Sleep -Milliseconds 500
    }
    throw "Numéro de disque introuvable : $File"
}

function Disconnect-Disk([string] $File) {
    for ($try = 1; ; $try++) {
        try { if ((Get-DiskImage -ImagePath $File).Attached) { Dismount-DiskImage -ImagePath $File | Out-Null }; return }
        catch { if ($try -ge 5) { throw }; [GC]::Collect(); Start-Sleep -Seconds 3 }
    }
}

function Use-Disk([string] $File, [scriptblock] $DiskAction) {
    $diskNumber = Connect-Disk $File
    try { & $DiskAction $diskNumber } finally { Disconnect-Disk $File }
}

# Secteurs lus sur le disque lui-même, sans le système de fichiers.
function Read-Raw([int] $DiskNumber, [long] $Offset, [int] $Count) {
    if (-not ('NtlikeRawDisk' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class NtlikeRawDisk
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFilePointerEx(SafeFileHandle file, long distance, IntPtr position, uint method);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle file, byte[] buffer, int count, out int read, IntPtr overlapped);
    static SafeFileHandle Open(int disk, long offset)
    {
        var file = CreateFileW(@"\\.\PhysicalDrive" + disk, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (file.IsInvalid || !SetFilePointerEx(file, offset, IntPtr.Zero, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return file;
    }
    public static byte[] Read(int disk, long offset, int count)
    {
        using (var file = Open(disk, offset))
        {
            var buffer = new byte[count];
            int read;
            if (!ReadFile(file, buffer, count, out read, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (read != count) throw new Exception("Lecture courte : " + read);
            return buffer;
        }
    }
    public static string Hash(int disk, long offset, long length)
    {
        using (var file = Open(disk, offset))
        using (var sha = System.Security.Cryptography.SHA256.Create())
        {
            var buffer = new byte[4194304];
            for (long left = length - offset; left > 0;)
            {
                int wanted = (int)Math.Min(buffer.Length, (left + 4095) / 4096 * 4096), read;
                if (!ReadFile(file, buffer, wanted, out read, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (read == 0) throw new Exception("Disque plus court que l'image.");
                var used = (int)Math.Min(read, left);
                sha.TransformBlock(buffer, 0, used, null, 0);
                left -= used;
            }
            sha.TransformFinalBlock(buffer, 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "");
        }
    }
}
'@
    }
    if ($Count -gt 0) { , [NtlikeRawDisk]::Read($DiskNumber, $Offset, $Count) }
}

# Code d'amorçage : celui du MBR, puis celui de la partition active, sans la table des partitions ni les paramètres du volume.
function Get-BootCode([int] $DiskNumber) {
    $active = @(Get-Partition -DiskNumber $DiskNumber | Where-Object IsActive)
    if ($active.Count -ne 1) { throw "$($active.Count) partition active sur le disque $DiskNumber" }
    $first = Read-Raw $DiskNumber 0 512
    $volumeStart = Read-Raw $DiskNumber $active[0].Offset 512
    [pscustomobject]@{ Mbr = [BitConverter]::ToString($first, 0, 440); Volume = [BitConverter]::ToString($volumeStart, 90, 420) }
}

# --- Contenu ---

function Get-Hash([string] $File, [long] $Offset = 0) {
    $stream = New-Object System.IO.FileStream($File, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 1048576)
    try { $null = $stream.Seek($Offset, 'Begin'); (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
}

# Fichiers sous une racine : chemin relatif, puis taille, date et empreinte. Windows tient lui-même « System Volume Information ».
function Get-FileTable([string] $Root) {
    $list = @{}
    $base = $Root.TrimEnd('\') + '\'
    foreach ($top in [IO.Directory]::GetFileSystemEntries($base)) {
        if ('System Volume Information', '$RECYCLE.BIN' -contains [IO.Path]::GetFileName($top)) { continue }
        $found = if ([IO.Directory]::Exists($top)) { [IO.Directory]::GetFiles($top, '*', 'AllDirectories') } else { , $top }
        foreach ($path in $found) {
            $information = New-Object System.IO.FileInfo $path
            $list[$path.Substring($base.Length)] = [pscustomobject]@{ Length = $information.Length; Date = $information.LastWriteTimeUtc; Hash = (Get-Hash $path) }
        }
    }
    $list
}

# Partitions d'une clé et fichiers de chacune, tels que Windows les lit. La partition réservée de GPT n'a pas de volume.
function Get-KeyContent([int] $DiskNumber) {
    Update-HostStorageCache
    $disk = Get-Disk -Number $DiskNumber
    $parts = foreach ($partition in @(Get-Partition -DiskNumber $DiskNumber | Sort-Object Offset)) {
        if ([string]$partition.Type -eq 'Reserved') { continue }
        $volume = $partition | Get-Volume
        [pscustomobject]@{
            Number = $partition.PartitionNumber; Active = [bool]$partition.IsActive; Size = $partition.Size; Label = [string]$volume.FileSystemLabel
            FileSystem = [string]$volume.FileSystem; Root = [string]$volume.Path; Files = (Get-FileTable ([string]$volume.Path))
        }
    }
    [pscustomobject]@{ Style = [string]$disk.PartitionStyle; Partitions = @($parts) }
}

# Différences entre deux listes de fichiers. FAT32 arrondit les dates à deux secondes.
function Compare-File([hashtable] $Expected, [hashtable] $Actual) {
    foreach ($path in $Expected.Keys) {
        if (-not $Actual.ContainsKey($path)) { "manque $path"; continue }
        if ($Expected[$path].Length -ne $Actual[$path].Length) { "$path : $($Actual[$path].Length) octets au lieu de $($Expected[$path].Length)" }
        elseif ($Expected[$path].Hash -ne $Actual[$path].Hash) { "$path : contenu différent" }
        elseif ([Math]::Abs(($Expected[$path].Date - $Actual[$path].Date).TotalSeconds) -gt 2) { "$path : daté du $($Actual[$path].Date.ToString('s')) au lieu du $($Expected[$path].Date.ToString('s'))" }
    }
    foreach ($path in $Actual.Keys) { if (-not $Expected.ContainsKey($path)) { "en trop $path" } }
}

function Select-File([hashtable] $From, [scriptblock] $Filter) {
    $kept = @{}
    foreach ($path in $From.Keys) { if (& $Filter $path) { $kept[$path] = $From[$path] } }
    $kept
}

# Édition décrite par DISM, sans le nom du fichier lu ni la date que DISM donne à l'image quand il la réécrit.
function Get-ImageText([string] $File) {
    $text = Invoke-Native $dismProgram @('/English', '/Get-ImageInfo', "/ImageFile:$File", "/Index:$Index")
    @($text -split '\r?\n' | ForEach-Object Trim | Where-Object { $_ -match ' : ' -and $_ -notmatch '^(Details for image|Modified)' }) -join "`n"
}

# Début et fin d'un gros fichier, taille et date : assez pour voir qu'il n'a pas été touché.
function Get-Trace([string] $File) {
    $information = New-Object System.IO.FileInfo $File
    $stream = $information.OpenRead()
    try {
        $block = New-Object byte[] (64MB)
        $sha = [Security.Cryptography.SHA256]::Create()
        $hashes = foreach ($start in 0, [Math]::Max([long]0, $information.Length - 64MB)) {
            $null = $stream.Seek($start, 'Begin')
            $filled = 0
            while ($filled -lt $block.Length -and ($got = $stream.Read($block, $filled, $block.Length - $filled)) -gt 0) { $filled += $got }
            [BitConverter]::ToString($sha.ComputeHash($block, 0, $filled)).Replace('-', '')
        }
    }
    finally { $stream.Dispose() }
    '{0} octets, {1:o}, {2}' -f $information.Length, $information.LastWriteTimeUtc, ($hashes -join ' ')
}

# --- NTLike ---

function Get-UsbList {
    $answer = Invoke-Program @('usb', 'list', '--all', '--json')
    if ($answer.Code -ne 0) { throw "usb list : code $($answer.Code)" }
    @(($answer.Text | ConvertFrom-Json).disks)
}

# Lance ntlike et rend son code et tout ce qu'il a dit sur une seule ligne : la console coupe les phrases.
function Invoke-Usb([string[]] $Arguments) {
    $answer = Invoke-Program $Arguments
    Write-Host $answer.Text
    [pscustomobject]@{ Code = $answer.Code; Text = "$($answer.Text) $($answer.Errors)" -replace '\s+', ' ' }
}

function Get-CreateArgument([string] $Source, [int] $DiskNumber, [string[]] $More) {
    @('usb', 'create', $Source, '--disk', "$DiskNumber", '--workspace', $workspace, '--yes', '--verbose') + $More
}

# Crée une clé, montre ce que NTLike a dit, et rend son code et son texte.
function Invoke-Create([string] $Label, [string] $Source, [int] $DiskNumber, [string[]] $More, [int] $ExpectedCode = 0) {
    $answer = Invoke-Usb (Get-CreateArgument $Source $DiskNumber $More)
    Add-Check "$Label : usb create" $(if ($answer.Code -eq $ExpectedCode) { 'OK' } else { 'ECHEC' }) "code $($answer.Code)"
    if ($answer.Code -ne $ExpectedCode) { Show-Failure }
    $answer
}

function Show-Failure {
    $log = Get-ChildItem -LiteralPath (Join-Path $workspace 'Logs') -File -Filter 'ntlike-*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
    if ($log) { Write-Host "--- $($log.FullName)"; Get-Content -LiteralPath $log.FullName -Tail 60 -Encoding UTF8 | Write-Host }
    Show-DismError (Join-Path $workspace 'Logs\dism.log')
    Get-Disk | Format-Table Number, FriendlyName, BusType, Size, PartitionStyle, OperationalStatus, IsReadOnly -AutoSize | Out-String -Width 200 | Write-Host
    Get-Volume | Format-Table DriveLetter, FileSystemLabel, FileSystem, DriveType, Size, SizeRemaining -AutoSize | Out-String -Width 200 | Write-Host
}

# Compare une clé finie à l'ISO.
function Confirm-Key([string] $Label, [string] $Layout, [int] $DiskNumber) {
    $content = Get-KeyContent $DiskNumber
    foreach ($part in $content.Partitions) { Write-Host ('  partition {0} : {1}, « {2} », {3:N0} Mo, {4} fichiers' -f $part.Number, $part.FileSystem, $part.Label, ($part.Size / 1MB), $part.Files.Count) }
    $description = $content.Style + ' ' + (@($content.Partitions | ForEach-Object { $_.FileSystem + $(if ($_.Active) { ' active' }) + ' ' + $_.Label }) -join ', ')
    $wanted = @{ mbr = 'MBR FAT32 active ESSAI'; gpt = 'GPT FAT32 ESSAI'; ntfs = 'MBR FAT32 active ESSAI, NTFS ESSAI' }[$Layout]
    Confirm-Equal "$Label : partitions, volume actif, étiquettes" $wanted $description
    if ($content.Partitions.Count -ne $wanted.Split(',').Count) { return $content }

    $boot = $content.Partitions[0]
    if ($Layout -eq 'ntfs') {
        Confirm-None "$Label : partition NTFS identique à l'ISO" @(Compare-File $script:SourceFiles $content.Partitions[1].Files) $script:SourceFiles.Count 'fichiers'
        $needed = Select-File $script:SourceFiles { param($path) $path -notlike 'sources\*' -or $path -eq 'sources\boot.wim' }
        Confirm-None "$Label : partition de démarrage" @(Compare-File $needed $boot.Files) $needed.Count 'fichiers'
    }
    else {
        $needed = Select-File $script:SourceFiles { param($path) $path -ne 'sources\install.wim' }
        $others = Select-File $boot.Files { param($path) $path -notmatch '^sources\\install\d*\.swm$' }
        Confirm-None "$Label : fichiers de l'ISO, sans install.wim" @(Compare-File $needed $others) $needed.Count 'fichiers'
        $pieces = @($boot.Files.Keys | Where-Object { $_ -match '^sources\\install\d*\.swm$' } | Sort-Object)
        $total = [long]($pieces | ForEach-Object { $boot.Files[$_].Length } | Measure-Object -Sum).Sum
        Confirm-That "$Label : install.wim découpé" {
            if ($pieces.Count -ge 2 -and $pieces -contains 'sources\install.swm' -and $total -ge 0.98 * $script:SourceFiles['sources\install.wim'].Length) { $true } else { "$($pieces -join ', ') : $total octets" }
        } ('{0} fichiers, {1:N0} octets' -f $pieces.Count, $total)
        # DISM veut une lettre ; Windows en a gardé une à chaque volume.
        $letter = [string](Get-Partition -DiskNumber $DiskNumber -PartitionNumber $boot.Number).DriveLetter
        Confirm-That "$Label : édition lue par DISM dans install.swm" {
            $text = Get-ImageText "${letter}:\sources\install.swm"
            if ($text -eq $script:SourceInfo) { $true } else { "$text`nau lieu de`n$script:SourceInfo" }
        }
    }
    if ($Layout -ne 'gpt') {
        Confirm-That "$Label : code d'amorçage de bootsect" {
            if (-not $script:BootCode) { return 'le disque témoin n''a pas pu être préparé' }
            $code = Get-BootCode $DiskNumber
            if ($code.Mbr -ne $script:BootCode.Mbr) { 'MBR différent : ' + $code.Mbr.Substring(0, 95) }
            elseif ($code.Volume -ne $script:BootCode.Volume) { 'secteur du volume différent : ' + $code.Volume.Substring(0, 95) }
            else { $true }
        }
    }
    $content
}

function Confirm-IsoClosed([string] $Label) {
    Confirm-That "$Label : ISO refermée, intacte" {
        if ((Get-DiskImage -ImagePath $Image).Attached) { Dismount-DiskImage -ImagePath $Image | Out-Null; return 'elle est restée montée' }
        $now = Get-Trace $Image
        if ($now -eq $script:SourceTrace) { $true } else { "$now au lieu de $script:SourceTrace" }
    }
}

# Les clés ont 32 Go : plus que la partition de 32 000 Mo, et assez pour que la règle du disque puisse les prendre pour cible.
function New-Key([string] $Layout, [switch] $Interrupted) {
    $file = Join-Path $WorkDirectory "cle-$Layout.vhdx"
    New-Disk $file 32GB
    $number = Connect-Disk $file
    try {
        $more = @('--layout', $Layout, '--label', 'ESSAI')
        if ($Interrupted) { Stop-Create $Layout $number $more }
        $answer = Invoke-Create "Clé $Layout" $Image $number $more
        if ($answer.Code -ne 0) { return }
        if ($Layout -ne 'gpt') { Confirm-That "Clé $Layout : bootsect a répondu" { if ($answer.Text -match 'Pas de démarrage') { 'NTLike dit : ' + $Matches[0] } else { $true } } }
        # Une comparaison qui s'arrête en route n'empêche pas de démarrer la clé.
        $script:KeyFiles[$Layout] = $file
        Confirm-IsoClosed "Clé $Layout"
        $script:KeyState[$Layout] = Confirm-Key "Clé $Layout" $Layout $number
    }
    finally { Disconnect-Disk $file }
}

# Tue NTLike quand la dernière partition a reçu un gigaoctet. Ses programmes doivent s'arrêter avec lui.
function Stop-Create([string] $Layout, [int] $DiskNumber, [string[]] $More) {
    $output = Join-Path $ReportDirectory 'coupure.txt'
    # Aucun de ces arguments n'a d'espace, sauf si le dossier de travail en a un.
    $line = @(Get-CreateArgument $Image $DiskNumber $More | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    Write-Host "> ntlike $line, à arrêter en pleine copie"
    $process = Start-Process -FilePath $Program -ArgumentList $line -PassThru -WindowStyle Hidden -RedirectStandardOutput $output -RedirectStandardError "$output.erreurs"
    $null = $process.Handle
    # Place occupée, demandée au système de fichiers : Get-Volume peut rendre celle que Windows a gardée en mémoire.
    $written = {
        [long] $used = 0
        foreach ($drive in [IO.DriveInfo]::GetDrives()) { try { if ($drive.VolumeLabel -eq 'INACHEVEE' -and $drive.DriveFormat -eq 'NTFS') { $used = $drive.TotalSize - $drive.TotalFreeSpace } } catch { continue } }
        $used
    }
    $reached = 0
    for ($turn = 0; $turn -lt 400 -and -not $process.HasExited; $turn++) {
        $reached = & $written
        if ($reached -gt 1GB) { break }
        Start-Sleep -Milliseconds 500
    }
    $wasRunning = -not $process.HasExited
    if ($wasRunning) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    Get-Content -LiteralPath $output -Encoding UTF8 -ErrorAction SilentlyContinue | Select-Object -Last 15 | Write-Host
    if (-not $wasRunning -or $reached -le 1GB) { Add-Check 'Coupure : NTLike arrêté en pleine copie' 'ECHEC' ('{0} Mo copiés, {1}' -f [int]($reached / 1MB), $(if ($wasRunning) { 'trop lent' } else { "déjà fini, code $($process.ExitCode)" })); return }
    Add-Check 'Coupure : NTLike arrêté en pleine copie' 'OK' ('{0:N0} Mo copiés' -f ($reached / 1MB))
    Start-Sleep -Seconds 4
    $before = & $written
    Start-Sleep -Seconds 6
    $after = & $written
    Confirm-That 'Coupure : plus rien ne s''écrit sur la clé' { if ([Math]::Abs($after - $before) -lt 16MB) { $true } else { "$before, puis $after octets" } } ('{0:N0} Mo' -f ($after / 1MB))
    $labels = @(Get-Partition -DiskNumber $DiskNumber | Get-Volume | ForEach-Object FileSystemLabel) -join ', '
    Confirm-Equal 'Coupure : la clé se dit inachevée' 'INACHEVEE, INACHEVEE' $labels
}

# --- Fichiers de réponses ---

# « Rule » : règle du disque ; sans elle, le programme d'installation de Windows reçoit le numéro 1.
function New-AnswerFile([string] $Label, [string] $DiskLayout, [switch] $Rule) {
    $directory = Join-Path $WorkDirectory "reponses-$Label"
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }
    $unattend = @{
        enabled = $true; uiLanguage = 'fr-FR'; inputLocale = '040c:0000040c'; systemLocale = 'fr-FR'; userLocale = 'fr-FR'; timeZone = 'Romance Standard Time'
        editionIndex = $Index; diskLayout = $DiskLayout; wipeDisk = $true; diskId = 1; bypassHardwareRequirements = $true
        winPECommands = @(@{ commandLine = 'cmd.exe /c for %D in (C D E F G H I J K L) do if exist %D:\preuve.cmd call %D:\preuve.cmd'; description = 'Releve de WinPE' })
        computerNameMode = 'fixed'; computerName = 'ESSAI-CLE'
        localAccounts = @(@{ name = 'Testeur'; password = $password; isAdministrator = $true })
        autoLogon = @{ enabled = $true; username = 'Testeur'; password = $password; logonCount = 1 }
    }
    # Vingt gigaoctets : le disque du relevé, de 1 Go, n'est pas une cible ; la clé, de 32, en serait une si elle n'était pas reconnue.
    if ($Rule) { $unattend.targetDisk = @{ choice = 'only'; minSizeGb = 20 } }
    $file = Join-Path $WorkDirectory "cle-$Label.ntlike.json"
    [IO.File]::WriteAllText($file, (@{ schemaVersion = 1; name = "Essai de la clé, $Label"; unattend = $unattend } | ConvertTo-Json -Depth 10), $script:Utf8)
    $answer = Join-Path $directory 'autounattend.xml'
    $result = Invoke-Program @('unattend', 'generate', $file, '-o', $answer, '--architecture', 'amd64')
    if ($result.Code -ne 0 -or -not (Test-Path -LiteralPath $answer)) { Write-Host $result.Text; throw "fichier de réponses $Label : code $($result.Code)" }
    $script:AnswerFiles[$Label] = $answer
}

# Scripts que porte un fichier de réponses, comme WinPE les écrit.
function Expand-AnswerScript([string] $Answer, [string] $Directory) {
    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    $xml = New-Object System.Xml.XmlDocument
    $xml.Load($Answer)
    foreach ($node in $xml.GetElementsByTagName('File', 'urn:ntlike:setup')) {
        [IO.File]::WriteAllText((Join-Path $Directory $node.GetAttribute('name')), ($node.InnerText -replace '\r?\n', "`r`n"), [Text.Encoding]::ASCII)
    }
}

# Petite ISO d'un seul fichier, écrite par Windows (IMAPI).
function New-AnswerDisc([string] $Answer, [string] $Path) {
    if (Test-Path -LiteralPath $Path) { Remove-Item -LiteralPath $Path -Force }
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
    $disc = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
    $disc.FileSystemsToCreate = 3
    $disc.VolumeName = 'REPONSES'
    $disc.Root.AddTree((Split-Path -Parent $Answer), $false)
    $result = $disc.CreateResultImage()
    [NtlikeIso]::Save($result.ImageStream, $Path, $result.BlockSize, $result.TotalBlocks)
}

# --- Relevé de WinPE ---

# Disque de 1 Go. « preuve.cmd » y note ce que WinPE voit, avant l'installation, puis y recopie les journaux jusqu'à l'arrêt de la machine : dans
# deux dossiers tour à tour, car la coupure du courant perd ce qui vient d'être écrit.
function New-ProofDisk([switch] $Inventory) {
    $path = Join-Path $WorkDirectory 'preuve.vhdx'
    New-Disk $path 1GB
    Use-Disk $path {
        param($diskNumber)
        Initialize-Disk -Number $diskNumber -PartitionStyle GPT
        $volume = New-Partition -DiskNumber $diskNumber -UseMaximumSize | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'PREUVE'
        $lines = @'
@echo off
set "P=%~dp0"
if /i "%~1"=="boucle" goto boucle
set "S="
for %%L in (C D E F G H I J K L) do if exist %%L:\sources\install.wim set "S=%%L:"
for %%L in (C D E F G H I J K L) do if exist %%L:\sources\install.swm set "S=%%L:"
>"%P%etat.txt" echo support %S%
if not exist X:\depart.txt >>"%P%departs.txt" echo %date% %time%
>X:\depart.txt echo fait
if not defined S set "S=X:"
reg query HKLM\SYSTEM\CurrentControlSet\Control /v PEFirmwareType >>"%P%etat.txt" 2>&1
reg query HKLM\SYSTEM\CurrentControlSet\Control /v PEBootRamdiskSourceDrive >>"%P%etat.txt" 2>&1
reg query HKLM\SYSTEM\Setup /v UnattendFile >>"%P%etat.txt" 2>&1
for %%L in (C D E F G H I J K L) do if exist %%L:\* call :lecteur %%L:
if exist "%P%disks.vbs" cscript.exe //Nologo //E:vbscript "%P%disks.vbs" "%P%." "%P%layout.txt" %S% 0 >"%P%inventaire.txt" 2>&1
start "" /min cmd.exe /c %P%preuve.cmd boucle
exit /b 0
:lecteur
>>"%P%etat.txt" echo --- lecteur %1
dir /a /b %1\ >>"%P%etat.txt" 2>nul
dir /a %1\sources\*.wim %1\sources\*.swm 2>nul | find "install" >>"%P%etat.txt"
goto :eof
:boucle
set /a N=0
:tour
set /a N+=1
set /a M=N %% 2
if not exist "%P%journal%M%\" md "%P%journal%M%"
copy /y X:\NTLike\*.log "%P%journal%M%\" >nul 2>&1
copy /y X:\Windows\Panther\setupact.log "%P%journal%M%\setupact-x.log" >nul 2>&1
copy /y X:\Windows\Panther\setuperr.log "%P%journal%M%\setuperr-x.log" >nul 2>&1
for %%L in (X C D E F G H W) do for %%F in (setupact setuperr) do if exist "%%L:\$WINDOWS.~BT\Sources\Panther\%%F.log" copy /y "%%L:\$WINDOWS.~BT\Sources\Panther\%%F.log" "%P%journal%M%\%%F-bt.log" >nul 2>&1
ping -n 8 127.0.0.1 >nul
if %N% LSS 200 goto tour
'@
        [IO.File]::WriteAllText($volume.Path + 'preuve.cmd', ($lines -replace '\r?\n', "`r`n") + "`r`n", [Text.Encoding]::ASCII)
        if ($Inventory) { foreach ($entry in 'disks.vbs', 'layout.txt') { [IO.File]::Copy((Join-Path $script:RuleScripts $entry), $volume.Path + $entry) } }
    }
    $path
}

# Ce que WinPE a laissé : état, inventaire et journaux ; de chaque journal, la copie la plus longue.
function Get-Proof([string] $Path) {
    Use-Disk $Path {
        param($diskNumber)
        $root = [string](Get-Partition -DiskNumber $diskNumber | Get-Volume | Where-Object FileSystemLabel -eq 'PREUVE').Path
        $texts = @{ 'etat.txt' = ''; 'inventaire.txt' = ''; 'departs.txt' = ''; 'deploy.log' = ''; 'setupact-x.log' = ''; 'setupact-bt.log' = ''; 'setuperr-x.log' = ''; 'setuperr-bt.log' = '' }
        foreach ($entry in @($texts.Keys)) {
            foreach ($folder in '', 'journal0\', 'journal1\') {
                $file = $root + $folder + $entry
                if (-not [IO.File]::Exists($file)) { continue }
                try { $text = [IO.File]::ReadAllText($file) } catch { Write-Host "$file : $($_.Exception.Message)"; continue }
                if ($text.Length -gt $texts[$entry].Length) { $texts[$entry] = $text }
            }
        }
        $texts
    }
}

# Journaux du programme d'installation de Windows. Après un échec, tout ce qui dit où il a cherché l'image, ses erreurs et ses derniers mots.
function Show-SetupLog([hashtable] $Proof, [bool] $Failed) {
    foreach ($entry in 'setupact-x.log', 'setupact-bt.log') {
        $lines = @($Proof[$entry] -split '\r?\n' | Where-Object { $_ })
        if (-not $lines) { continue }
        Write-Host "--- $entry : $($lines.Count) lignes, extrait"
        if ($Failed) {
            $lines | Where-Object { $_ -match 'install\.(wim|swm|esd)|media|\\sources|InstallFrom|RamdiskSource' } | Select-Object -Unique -First 60 | Write-Host
            Write-Host '... fin :'
            $lines | Select-Object -Last 40 | Write-Host
        }
        else { $lines | Where-Object { $_ -match 'install\.(wim|swm)|, Error|DiskConfig|unattend' } | Select-Object -Last 15 | Write-Host }
    }
    if (-not $Failed) { return }
    foreach ($entry in 'setuperr-x.log', 'setuperr-bt.log') {
        if ($Proof[$entry]) { Write-Host "--- $entry"; $Proof[$entry] -split '\r?\n' | Where-Object { $_ } | Select-Object -Last 60 | Write-Host }
    }
}

# --- Machine virtuelle ---

function Remove-Machine {
    for ($try = 1; $try -le 5; $try++) {
        try {
            if (-not (Get-VM -Name $machine -ErrorAction SilentlyContinue)) { return }
            Stop-VM -Name $machine -TurnOff -Force -ErrorAction SilentlyContinue
            Remove-VM -Name $machine -Force -ErrorAction Stop
            return
        }
        catch { Write-Host "Suppression de la machine : $($_.Exception.Message)"; Start-Sleep -Seconds 3 }
    }
}

# La clé est le premier disque : numéro 0 dans WinPE ; la cible, le numéro 1.
function Start-Machine([int] $Generation, [string] $Key, [string] $Target, [string] $Answer, [string] $Proof, [string] $SecureBoot = 'MicrosoftWindows') {
    Remove-Machine
    $memory = Get-VmMemory $MemoryMegabytes
    New-VM -Name $machine -Generation $Generation -MemoryStartupBytes ($memory * 1MB) -NoVHD -Path $WorkDirectory | Out-Null
    Set-VM -Name $machine -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
    $disc = $null
    if ($Answer) { $disc = Join-Path $WorkDirectory 'reponses.iso'; New-AnswerDisc $Answer $disc }
    if ($Generation -eq 1) {
        # Contrôleur IDE 0 : la clé puis la cible ; contrôleur 1 : le DVD que New-VM a créé, puis le relevé.
        Add-VMHardDiskDrive -VMName $machine -ControllerType IDE -ControllerNumber 0 -ControllerLocation 0 -Path $Key
        Add-VMHardDiskDrive -VMName $machine -ControllerType IDE -ControllerNumber 0 -ControllerLocation 1 -Path $Target
        if ($disc) {
            Get-VMDvdDrive -VMName $machine | Remove-VMDvdDrive
            Add-VMDvdDrive -VMName $machine -ControllerNumber 1 -ControllerLocation 0 -Path $disc
        }
        if ($Proof) { Add-VMHardDiskDrive -VMName $machine -ControllerType IDE -ControllerNumber 1 -ControllerLocation 1 -Path $Proof }
        Set-VMBios -VMName $machine -StartupOrder @('IDE', 'CD', 'LegacyNetworkAdapter', 'Floppy')
    }
    else {
        Add-VMHardDiskDrive -VMName $machine -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 0 -Path $Key
        if ($Target) { Add-VMHardDiskDrive -VMName $machine -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 1 -Path $Target }
        if ($disc) { Add-VMDvdDrive -VMName $machine -ControllerNumber 0 -ControllerLocation 2 -Path $disc }
        if ($Proof) { Add-VMHardDiskDrive -VMName $machine -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 3 -Path $Proof }
        $first = Get-VMHardDiskDrive -VMName $machine -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 0
        Set-VMFirmware -VMName $machine -FirstBootDevice $first -EnableSecureBoot On -SecureBootTemplate $SecureBoot
    }
    Start-TestMachine $machine $memory
}

# Photographie l'écran, et l'affiche s'il a changé.
function Show-Screen([string] $Label) {
    $file = Join-Path $ReportDirectory "$Label.jpg"
    $modules = $env:PSModulePath
    $env:PSModulePath = $null
    try { & $windowsShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $machine -Path $file 2>&1 | ForEach-Object { Write-Host "  $_" } }
    catch { Write-Host "Écran $Label : $($_.Exception.Message)" }
    finally { $env:PSModulePath = $modules }
    if (-not (Test-Path -LiteralPath $file)) { return }
    $bytes = [IO.File]::ReadAllBytes($file)
    $text = [Convert]::ToBase64String($bytes)
    if ($text -eq $script:LastScreen) { return }
    $script:LastScreen = $text
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

# Suit la machine jusqu'à ce que la cible dépasse une taille, ou jusqu'à la première session (« $Session »). Rend « but », ou ce qui l'a arrêtée.
function Watch-Machine([string] $Label, [string] $Target, [long] $Bytes, [scriptblock] $Session, [int] $Minutes = 10, [double] $QuietMinutes = 5) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $script:LastScreen = ''
    $script:Guest = $null
    $refusals = 0
    $nextScreen = 0
    $largest = 0
    $lastGrowth = 0.0
    $result = "temps écoulé ($Minutes min)"
    while ($watch.Elapsed.TotalMinutes -lt $Minutes) {
        Start-Sleep -Seconds 5
        $size = if ($Target) { (New-Object System.IO.FileInfo $Target).Length } else { 0 }
        # Un disque vide grossit de quelques mégaoctets quand Windows le regarde.
        if ($size -gt $largest + 32MB) { $largest = $size; $lastGrowth = $watch.Elapsed.TotalMinutes }
        if ($watch.Elapsed.TotalSeconds -ge $nextScreen) {
            Show-Screen ('{0}-{1:0000}' -f $Label, [int]$watch.Elapsed.TotalSeconds)
            # Rapprochés au démarrage, espacés quand l'image s'applique.
            $nextScreen = $watch.Elapsed.TotalSeconds + $(if ($size -lt 256MB) { 12 } else { 60 })
        }
        if ($Bytes -and $size -ge $Bytes) { $result = 'but'; break }
        try { $state = Get-VM -Name $machine -ErrorAction Stop; $refusals = 0 }
        catch { if (++$refusals -ge 5) { $result = "Hyper-V ne répond plus : $($_.Exception.Message)"; break }; continue }
        if ("$($state.State)" -eq 'Off') { $result = 'machine éteinte'; break }
        if ($Session -and "$($state.Heartbeat)" -like 'Ok*') {
            try { $script:Guest = & $Session; $result = 'but'; break } catch { Write-Verbose "$_" }
        }
        elseif ($watch.Elapsed.TotalMinutes - $lastGrowth -ge $QuietMinutes) { $result = "rien ne s'écrit depuis $QuietMinutes min"; break }
    }
    Show-Screen "$Label-fin"
    Write-Host ('{0} : {1}, {2:N1} min, cible de {3:N1} Go' -f $Label, $result, $watch.Elapsed.TotalMinutes, ($largest / 1GB))
    $result
}

# Démarre une clé et prouve que l'installation la lit et ne touche qu'à la cible. Rend vrai si WinPE a démarré.
# « $Answer » : fichier de réponses, sur DVD ; « -Rule » : c'est NTLike qui choisit le disque ; « -ToSession » : jusqu'à la première session.
function Test-Start([string] $Layout, [int] $Generation, [string] $Answer, [switch] $Rule, [switch] $ToSession, [switch] $MayRefuse) {
    $label = '{0}-{1}' -f $Layout, $(if ($Generation -eq 2) { 'uefi' } else { 'bios' })
    $title = 'Démarrage {0}, {1}' -f $Layout, $(if ($Generation -eq 2) { 'UEFI' } else { 'BIOS' })
    $target = Join-Path $WorkDirectory 'cible.vhdx'
    New-Disk $target 64GB
    $proofFile = New-ProofDisk -Inventory:(-not $Rule)
    try {
        Start-Machine $Generation $script:KeyFiles[$Layout] $target $script:AnswerFiles[$Answer] $proofFile
        if ($ToSession) {
            $credential = New-Object System.Management.Automation.PSCredential '.\Testeur', (ConvertTo-SecureString $env:NTLIKE_ESSAI_MOTDEPASSE -AsPlainText -Force)
            $session = {
                Invoke-Command -VMName $machine -Credential $credential -ErrorAction Stop -ScriptBlock {
                    $ProgressPreference = 'SilentlyContinue'
                    if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) { throw 'session pas encore ouverte' }
                    [pscustomobject]@{ Name = $env:COMPUTERNAME; Disk = (Get-Partition -DriveLetter C | Get-Disk).Size }
                }
            }
            $outcome = Watch-Machine $label $target 0 $session -Minutes 20 -QuietMinutes 6
        }
        else { $outcome = Watch-Machine $label $target $appliedBytes -QuietMinutes $(if ($MayRefuse) { 3 } else { 4 }) }
        Remove-Machine
        $proof = Get-Proof $proofFile
        $alive = [bool]$proof['etat.txt']
        if (-not $alive -and $MayRefuse) { return $false }

        foreach ($entry in 'etat.txt', 'inventaire.txt', 'deploy.log') { if ($proof[$entry]) { Write-Host "--- $entry"; Write-Host $proof[$entry].Trim() } }
        Add-Check "$title : WinPE démarre de la clé" $(if ($alive) { 'OK' } else { 'ECHEC' }) $outcome
        if (-not $alive) { Confirm-KeyUnchanged $title $Layout; return $false }
        Confirm-That "$title : WinPE voit les fichiers d'installation" { if ($proof['etat.txt'] -match '(?m)^support ([A-Z]:)') { $true } else { 'aucun lecteur n''a sources\install.wim ou install.swm' } }
        $listing = if ($Rule) { $proof['deploy.log'] } else { $proof['inventaire.txt'] }
        Confirm-That "$title : la règle écarte la clé" { if ($listing -match "(?m)^Disque 0 : .*, 34 Go, .* - ecarte : support d'installation") { $true } else { 'ligne absente du relevé' } }
        Confirm-That "$title : la règle retient la cible" { if ($listing -match '(?m)Disque 1 retenu : seul disque qui convient') { $true } else { 'ligne absente du relevé' } }
        Confirm-That $(if ($ToSession) { "$title : Windows installé jusqu'à la première session" } else { "$title : l'image de la clé s'applique" }) { if ($outcome -eq 'but') { $true } else { $outcome } } ('cible de {0:N1} Go' -f ((New-Object System.IO.FileInfo $target).Length / 1GB))
        if ($outcome -ne 'but' -or -not $Rule) { Show-SetupLog $proof ($outcome -ne 'but') }
        if ($ToSession -and $script:Guest) {
            Confirm-Equal "$title : nom de l'ordinateur" 'ESSAI-CLE' $script:Guest.Name
            Confirm-Equal "$title : Windows est sur la cible" 64GB $script:Guest.Disk
            # Le redémarrage doit mener au disque : une clé qui repart réinstalle tout.
            Confirm-Equal "$title : démarrages de la clé" 1 @($proof['departs.txt'] -split '\r?\n' | Where-Object { $_ }).Count
        }
        Confirm-That "$title : partitions de la cible" {
            Use-Disk $target {
                param($diskNumber)
                $style = [string](Get-Disk -Number $diskNumber).PartitionStyle
                $found = @(Get-Partition -DiskNumber $diskNumber | Sort-Object Offset)
                # Le programme d'installation peut ranger l'image dans « NewOS » avant de la mettre en place.
                $holders = @($found | Get-Volume -ErrorAction SilentlyContinue | Where-Object { [IO.Directory]::Exists($_.Path + 'Windows\System32') -or [IO.Directory]::Exists($_.Path + '$WINDOWS.~BT\NewOS\Windows\System32') })
                Write-Host ('  {0} : {1}' -f $style, (@($found | ForEach-Object { '{0} {1:N0} Mo' -f $_.Type, ($_.Size / 1MB) }) -join ', '))
                $expectedStyle = if ($Generation -eq 2) { 'GPT' } else { 'MBR' }
                $first = if ($Generation -eq 2) { @($found | Where-Object { [string]$_.Type -eq 'System' }).Count } else { @($found | Where-Object IsActive).Count }
                if ($style -eq $expectedStyle -and $first -eq 1 -and $holders.Count -eq 1) { $true } else { "$style au lieu de $expectedStyle, $first partition de démarrage, $($holders.Count) Windows" }
            }
        }
        Confirm-KeyUnchanged $title $Layout
        return $true
    }
    finally {
        Remove-Machine
        foreach ($file in $target, $proofFile) { try { Disconnect-Disk $file; Remove-Item -LiteralPath $file -Force } catch { Write-Host "$file reste : $($_.Exception.Message)" } }
    }
}

function Confirm-KeyUnchanged([string] $Title, [string] $Layout) {
    $script:Now = $null
    Use-Disk $script:KeyFiles[$Layout] { param($diskNumber) $script:Now = Get-KeyContent $diskNumber }
    $known = $script:KeyState[$Layout]
    if (-not $known) { Add-Check "$Title : clé inchangée" 'ECHEC' 'son contenu de départ n''a pas pu être lu'; return }
    $changes = @()
    $total = 0
    # Démarré d'un disque où il peut écrire, Windows tient à jour ses propres données de démarrage : ce n'est pas l'installation qui touche la clé.
    $boot = '^(manque |en trop )?(boot|efi\\microsoft\\boot)\\(bcd(\.log\d*)?|bootstat\.dat)( :|$)'
    if ($script:Now.Partitions.Count -ne $known.Partitions.Count -or $script:Now.Style -ne $known.Style) { $changes += "$($script:Now.Style), $($script:Now.Partitions.Count) partition(s)" }
    else {
        for ($i = 0; $i -lt $known.Partitions.Count; $i++) {
            $total += $known.Partitions[$i].Files.Count
            $changes += @(Compare-File $known.Partitions[$i].Files $script:Now.Partitions[$i].Files)
        }
    }
    $own = @($changes | Where-Object { $_ -match $boot })
    if ($own) { Write-Host "  Données de démarrage tenues par Windows : $($own -join ' ; ')" }
    Confirm-None "$Title : clé inchangée" @($changes | Where-Object { $_ -notmatch $boot }) $total 'fichiers'
}

# --- Essai ---

$possible = $false
try {
    Invoke-Part 'Programme, Hyper-V et fichiers de réponses' {
        Assert-Program
        $free = Get-FreeSpace $WorkDirectory
        $wanted = if ($Quick) { 45 } else { 60 }
        if ($free -lt $wanted) { throw ('{0:N0} Go libres, {1} nécessaires' -f $free, $wanted) }
        $null = Get-VMHost -ErrorAction Stop
        New-AnswerFile 'regle-uefi' 'uefiGptWithRecovery' -Rule
        New-AnswerFile 'setup-uefi' 'uefiGptWithRecovery'
        New-AnswerFile 'setup-bios' 'biosMbrWithRecovery'
        New-AnswerFile 'regle-bios' 'biosMbrWithRecovery' -Rule
        $script:RuleScripts = Join-Path $WorkDirectory 'scripts'
        Expand-AnswerScript $script:AnswerFiles['regle-uefi'] $script:RuleScripts
        foreach ($entry in 'disks.vbs', 'layout.txt') { if (-not (Test-Path -LiteralPath (Join-Path $script:RuleScripts $entry))) { throw "$entry absent du fichier de réponses" } }
        Add-Check 'Fichiers de réponses' 'OK' "$($script:AnswerFiles.Count)"
        $script:possible = $true
    }

    Invoke-Part 'Liste des disques, refus, petite clé' {
        $folder = Join-Path $WorkDirectory 'petit support'
        foreach ($entry in 'bootmgr', 'autounattend.xml', 'efi\boot\bootx64.efi', 'boot\boot.sdi', 'sources\boot.wim', 'sources\été à Nîmes.txt') {
            $path = Join-Path $folder $entry
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $path) | Out-Null
            [IO.File]::WriteAllText($path, $entry, $script:Utf8)
        }
        # FAT32 commence en 1980.
        [IO.File]::SetLastWriteTime((Join-Path $folder 'boot\boot.sdi'), [datetime]'1975-06-01')

        $systemNumber = (Get-Partition -DriveLetter $env:SystemDrive[0]).DiskNumber
        $before = Get-Partition -DiskNumber $systemNumber | ForEach-Object { "$($_.Offset) $($_.Size) $($_.Guid)" }
        $refused = Invoke-Usb (Get-CreateArgument $folder $systemNumber @())
        Confirm-That 'Le disque de Windows est refusé' { if ($refused.Code -eq 3 -and $refused.Text -match 'NTL-USB-002') { $true } else { "code $($refused.Code)" } }
        $after = Get-Partition -DiskNumber $systemNumber | ForEach-Object { "$($_.Offset) $($_.Size) $($_.Guid)" }
        Confirm-Equal 'Le disque de Windows n''a pas changé' ($before -join ' ; ') ($after -join ' ; ')

        $file = Join-Path $WorkDirectory 'petite.vhdx'
        New-Disk $file 16GB
        $number = Connect-Disk $file
        try {
            $seen = @(Get-UsbList)
            Write-Host ($seen | ConvertTo-Json -Depth 5)
            Confirm-That 'usb list voit le disque vide' {
                $mine = @($seen | Where-Object number -eq $number)
                if ($mine.Count -eq 1 -and $mine[0].sizeBytes -eq 16GB -and $mine[0].bus -eq [string](Get-Disk -Number $number).BusType -and $mine[0].usable -and -not $mine[0].removable -and @($mine[0].partitions).Count -eq 0) { $true } else { $mine | ConvertTo-Json -Depth 4 -Compress }
            }
            Confirm-That 'usb list refuse le disque de Windows' { $line = @($seen | Where-Object number -eq $systemNumber); $line.Count -eq 1 -and -not $line[0].usable }
            $made = Invoke-Create 'Petite clé' $folder $number @('--layout', 'gpt', '--label', 'PETITE')
            # Une petite clé impossible à faire : l'image ne vaut pas son téléchargement.
            $script:possible = $made.Code -eq 0
            if ($made.Code -ne 0) { return }
            Confirm-That 'Avertissement : ni clé USB ni carte SD' { $made.Text -match 'NTL-USB-007' }
            Confirm-That 'Avertissement : autounattend.xml sur un disque fixe' { $made.Text -match 'n''y lira peut-être pas autounattend\.xml' }
            $content = Get-KeyContent $number
            Confirm-That 'Petite clé : une partition FAT32' { if ($content.Style -eq 'GPT' -and $content.Partitions.Count -eq 1 -and $content.Partitions[0].FileSystem -eq 'FAT32' -and $content.Partitions[0].Label -eq 'PETITE') { $true } else { $content.Partitions | Format-List Number, FileSystem, Label | Out-String } }
            $expected = Get-FileTable $folder
            # La date refusée par FAT32 est celle de la copie.
            $expected['boot\boot.sdi'].Date = $content.Partitions[0].Files['boot\boot.sdi'].Date
            Confirm-None 'Petite clé : fichiers' @(Compare-File $expected $content.Partitions[0].Files) $expected.Count 'fichiers'
        }
        finally { Disconnect-Disk $file; Remove-Item -LiteralPath $file -Force }
    } $possible

    Invoke-Part 'Image de Windows' {
        $script:possible = $false
        if ($Image -match '^https://') {
            $local = Join-Path $WorkDirectory 'source.iso'
            Save-Download $Image $local
            $script:Image = $local
        }
        if (-not (Test-Path -LiteralPath $Image)) { throw "Fichier introuvable : $Image" }
        $script:SourceTrace = Get-Trace $Image
        $root = Mount-Iso $Image
        try {
            $script:SourceFiles = Get-FileTable $root
            $install = $script:SourceFiles['sources\install.wim']
            if (-not $install -or $install.Length -le 4294967295) { throw 'cette ISO n''a pas d''install.wim de plus de 4 Go' }
            Write-Host ('{0} fichiers, install.wim de {1:N0} octets' -f $script:SourceFiles.Count, $install.Length)
            $script:SourceInfo = Get-ImageText (Join-Path $root 'sources\install.wim')
            Write-Host $script:SourceInfo
            $script:possible = $true

            # Disque témoin, écrit par le bootsect du support : le code que NTLike doit avoir demandé.
            $witness = Join-Path $WorkDirectory 'temoin.vhdx'
            New-Disk $witness 1GB
            Use-Disk $witness {
                param($diskNumber)
                Initialize-Disk -Number $diskNumber -PartitionStyle MBR
                $partition = New-Partition -DiskNumber $diskNumber -UseMaximumSize -IsActive -AssignDriveLetter
                $partition | Format-Volume -FileSystem FAT32 -NewFileSystemLabel 'TEMOIN' | Out-Null
                $letter = [string](Get-Partition -DiskNumber $diskNumber -PartitionNumber $partition.PartitionNumber).DriveLetter
                $clean = Get-BootCode $diskNumber
                Write-Host (Invoke-Native (Join-Path $root 'boot\bootsect.exe') @('/nt60', "${letter}:", '/force', '/mbr'))
                $script:BootCode = Get-BootCode $diskNumber
                Write-Host ('bootsect a changé le MBR : {0} ; le secteur du volume : {1}' -f ($clean.Mbr -ne $script:BootCode.Mbr), ($clean.Volume -ne $script:BootCode.Volume))
            }
            Remove-Item -LiteralPath $witness -Force
            Add-Check 'Bootsect du support sur un disque virtuel' 'OK'
        }
        finally { Dismount-DiskImage -ImagePath $Image | Out-Null }
    } $possible

    Invoke-Part 'Clé MBR' { if (Test-Time 'Clé MBR' 4) { New-Key 'mbr' } } $possible

    Invoke-Part 'Clé MBR, UEFI avec Secure Boot, règle du disque' {
        if (-not (Test-Time 'Démarrage mbr, UEFI' 6)) { return }
        $script:MbrStarts = Test-Start 'mbr' 2 'regle-uefi' -Rule -ToSession:(-not $Quick) -MayRefuse
        if ($script:MbrStarts) { return }
        # WinPE n'a rien écrit : le micrologiciel ou la clé ? Le même contenu sur un disque GPT le dit.
        Write-Section 'WinPE n''a pas démarré de la clé MBR : même contenu sur un disque GPT'
        New-Key 'gpt'
        if (-not $script:KeyFiles['gpt']) { Add-Check 'Démarrage mbr, UEFI' 'ECHEC' 'WinPE n''a pas démarré, et la clé GPT n''a pas pu être faite'; return }
        if (Test-Start 'gpt' 2 'regle-uefi' -Rule -ToSession:(-not $Quick)) { Add-Check 'Démarrage mbr, UEFI' 'IGNORE' 'le micrologiciel d''Hyper-V ne démarre pas ce disque MBR ; le même contenu démarre en GPT' }
        else { Add-Check 'Démarrage mbr, UEFI' 'ECHEC' 'ni la clé MBR, ni la clé GPT ne démarrent' }
    } ($script:KeyFiles.ContainsKey('mbr'))

    Invoke-Part 'Clé MBR, BIOS, programme d''installation de Windows' {
        if (Test-Time 'Démarrage mbr, BIOS' 6) { $null = Test-Start 'mbr' 1 'setup-bios' }
    } ($script:KeyFiles.ContainsKey('mbr'))
    if ($script:KeyFiles.ContainsKey('mbr')) { Remove-Item -LiteralPath $script:KeyFiles['mbr'] -Force -ErrorAction SilentlyContinue }

    Invoke-Part 'Clé FAT32 et NTFS, création coupée puis redemandée' { if (Test-Time 'Clé ntfs' 5) { New-Key 'ntfs' -Interrupted } } $possible

    Invoke-Part 'Clé FAT32 et NTFS, UEFI, programme d''installation de Windows' {
        if (-not (Test-Time 'Démarrage ntfs, UEFI' 6)) { return }
        if ($script:MbrStarts -eq $false) { Add-Check 'Démarrage ntfs, UEFI' 'IGNORE' 'cette clé est en MBR, que ce micrologiciel ne démarre pas'; return }
        $null = Test-Start 'ntfs' 2 'setup-uefi'
    } ($script:KeyFiles.ContainsKey('ntfs'))

    if (-not $Quick -or $script:MbrStarts -eq $false) {
        Invoke-Part 'Clé FAT32 et NTFS, BIOS, règle du disque' {
            if (Test-Time 'Démarrage ntfs, BIOS' 6) { $null = Test-Start 'ntfs' 1 'regle-bios' -Rule }
        } ($script:KeyFiles.ContainsKey('ntfs'))
    }
    if ($script:KeyFiles.ContainsKey('ntfs')) { Remove-Item -LiteralPath $script:KeyFiles['ntfs'] -Force -ErrorAction SilentlyContinue }

    if (-not $script:KeyFiles.ContainsKey('gpt')) {
        Invoke-Part 'Clé GPT' { if (Test-Time 'Clé gpt' 3) { New-Key 'gpt' } } $possible
        if (-not $Quick) {
            Invoke-Part 'Clé GPT, UEFI, programme d''installation de Windows' {
                if (Test-Time 'Démarrage gpt, UEFI' 6) { $null = Test-Start 'gpt' 2 'setup-uefi' }
            } ($script:KeyFiles.ContainsKey('gpt'))
        }
    }

    if (-not $Quick) {
        Invoke-Part 'Fichier de réponses sur la clé elle-même' {
            # Un constat, pas un contrôle de NTLike : il dit si l'avertissement « disque fixe » est juste, et si « sources » serait un remède.
            foreach ($place in 'autounattend.xml', 'sources\autounattend.xml') {
                if (-not (Test-Time "Fichier de réponses, $place" 4)) { return }
                Use-Disk $script:KeyFiles['gpt'] {
                    param($diskNumber)
                    $root = [string](Get-Partition -DiskNumber $diskNumber | Get-Volume -ErrorAction SilentlyContinue | Where-Object FileSystem -eq 'FAT32').Path
                    [IO.File]::Copy($script:AnswerFiles['regle-uefi'], $root + $place, $true)
                }
                $target = Join-Path $WorkDirectory 'cible.vhdx'
                New-Disk $target 64GB
                $proofFile = New-ProofDisk
                Start-Machine 2 $script:KeyFiles['gpt'] $target '' $proofFile
                $outcome = Watch-Machine "reponses-$($place.Replace('\', '-').Replace('.xml', ''))" $target 512MB -Minutes 4 -QuietMinutes 3
                Remove-Machine
                $read = [bool](Get-Proof $proofFile)['etat.txt']
                foreach ($file in $target, $proofFile) { Remove-Item -LiteralPath $file -Force }
                Add-Check "Fichier de réponses, $place" $(if ($read) { 'OK' } else { 'IGNORE' }) $(if ($read) { "lu sur un disque fixe ($outcome)" } else { 'pas lu sur un disque fixe : voir l''écran' })
                if ($read) { return }
            }
        } ($script:KeyFiles.ContainsKey('gpt'))
        if ($script:KeyFiles.ContainsKey('gpt')) { Remove-Item -LiteralPath $script:KeyFiles['gpt'] -Force -ErrorAction SilentlyContinue }

        Invoke-Part 'ISO de Linux copiée telle quelle' {
            if (-not (Test-Time 'Clé Linux' 9)) { return }
            $linux = $LinuxImage
            if ($linux -match '^https://') { $linux = Join-Path $WorkDirectory 'linux.iso'; Save-Download $LinuxImage $linux }
            $file = Join-Path $WorkDirectory 'cle-linux.vhdx'
            New-Disk $file 8GB
            $number = Connect-Disk $file
            try {
                $made = Invoke-Create 'Clé Linux' $linux $number @('--layout', 'raw')
                if ($made.Code -ne 0) { return }
                Confirm-That 'Clé Linux : copie identique à l''ISO' {
                    # Dès qu'il la voit, Windows adapte à la clé la table GPT de l'image : octets 440 à 17407.
                    $table = 17408
                    $onKey = Read-Raw $number 0 1024
                    $inImage = New-Object byte[] 1024
                    $stream = [IO.File]::OpenRead($linux)
                    try { $null = $stream.Read($inImage, 0, 1024) } finally { $stream.Dispose() }
                    Write-Host "Copie de secours de la table GPT : secteur $([BitConverter]::ToInt64($onKey, 544)) sur la clé, $([BitConverter]::ToInt64($inImage, 544)) dans l'ISO"
                    $written = [NtlikeRawDisk]::Hash($number, $table, (Get-Item -LiteralPath $linux).Length)
                    if ([BitConverter]::ToString($onKey, 0, 440) -ne [BitConverter]::ToString($inImage, 0, 440)) { 'code de démarrage différent' }
                    elseif ($written -ne (Get-Hash $linux $table)) { "empreinte $written" }
                    else { $true }
                }
            }
            finally { Disconnect-Disk $file }
            Start-Machine 2 $file '' '' '' 'MicrosoftUEFICertificateAuthority'
            # Le noyau de Linux répond au service de pulsation d'Hyper-V ; le menu se voit sur les écrans.
            $outcome = Watch-Machine 'linux' '' 0 { 'noyau' } -Minutes 5 -QuietMinutes 5
            Remove-Machine
            Add-Check 'Clé Linux : démarre avec Secure Boot' $(if ($outcome -eq 'but') { 'OK' } else { 'ECHEC' }) $(if ($outcome -eq 'but') { 'le noyau répond à Hyper-V' } else { "$outcome : voir les écrans" })
            Remove-Item -LiteralPath $file -Force
        } $possible
    }
}
catch { Add-Check 'Essai des clés' 'ECHEC' "$($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber))" }
finally {
    Remove-Machine
    foreach ($file in @(Get-ChildItem -LiteralPath $WorkDirectory -File -Filter '*.vhdx' -ErrorAction SilentlyContinue)) {
        try { Disconnect-Disk $file.FullName; Remove-Item -LiteralPath $file.FullName -Force } catch { Write-Host "$($file.Name) reste : $($_.Exception.Message)" }
    }
}
$failures = Save-Checks $ReportDirectory 'cle'
exit [Math]::Min(1, $failures)
