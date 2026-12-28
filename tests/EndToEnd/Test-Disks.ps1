<#
.SYNOPSIS
  Essaie la règle du disque cible dans une machine virtuelle Hyper-V à deux disques, avec le support d'origine de Microsoft.
.DESCRIPTION
  1. Lance disks.vbs, tel que NTLike l'écrit, sur cet ordinateur : il ne fait que lire les disques et écrire dans le dossier de travail.
  2. Relève dans boot.wim (index 1 et 2) ce dont le script a besoin : cscript, VBScript, WMI et l'espace de noms Storage.
  3. Règle « le plus petit » : le disque 0, le plus grand, porte des données ; Windows doit être installé sur le disque 1, et le disque 0
     rester identique (partitions, volume et empreinte d'un fichier).
  4. Règle « seulement s'il n'y en a qu'un » avec les deux mêmes disques : aucun ne doit changer. Un troisième disque de 1 Go reçoit le
     journal de WinPE : sans lui, des disques intacts ne prouveraient pas que la règle a été appliquée.
  Le fichier de réponses est sur un second DVD ; « Appuyez sur une touche » reçoit une frappe au clavier de la machine.
  À lancer en administrateur sur une machine d'essai avec Hyper-V et 40 Go libres. Durée : 25 à 45 minutes ; 5 avec -Quick (étapes 1 et 2).
.EXAMPLE
  .\Test-Disks.ps1 -Program D:\NTLike\ntlike.exe -Image D:\ISO\Win11_25H2_French_x64.iso -WorkDirectory D:\disques
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Program,
    [Parameter(Mandatory)] [string] $Image,
    [string] $WorkDirectory = 'D:\disques',
    [int] $Index = 1,
    [int] $TimeoutMinutes = 45,
    # Temps laissé à l'installation pour effacer un disque à tort (étape 4).
    [int] $StopMinutes = 8,
    [int] $MemoryMegabytes = 4096,
    [switch] $Quick,
    [switch] $KeepMachine
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$name = 'ntlike-disques'
$report = Join-Path $WorkDirectory 'rapport'
$screens = Join-Path $report 'ecrans'
New-Item -ItemType Directory -Force -Path $WorkDirectory, $report, $screens | Out-Null
if (-not $env:NTLIKE_ESSAI_MOTDEPASSE) { $env:NTLIKE_ESSAI_MOTDEPASSE = 'Essai-' + [Guid]::NewGuid().ToString('N').Substring(0, 12) + '-7' }
if ($env:GITHUB_ACTIONS) { Write-Host "::add-mask::$env:NTLIKE_ESSAI_MOTDEPASSE" }

if ($Image -match '^https://') {
    $local = Join-Path $WorkDirectory 'source.iso'
    if (-not (Test-Path -LiteralPath $local)) { Save-Download $Image $local }
    $Image = $local
}

# Fichier de réponses produit par NTLike pour une règle de disque.
function New-AnswerFile([Parameter(Mandatory)] [string] $Label, [Parameter(Mandatory)] [hashtable] $Rule, [object[]] $Commands = @()) {
    $directory = Join-Path $WorkDirectory "reponses-$Label"
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $password = @{ storage = 'environment'; data = 'NTLIKE_ESSAI_MOTDEPASSE' }
    $preset = @{
        schemaVersion = 1
        name = "Essai des disques, $Label"
        unattend = @{
            enabled = $true; uiLanguage = 'fr-FR'; inputLocale = '040c:0000040c'; systemLocale = 'fr-FR'; userLocale = 'fr-FR'; timeZone = 'Romance Standard Time'
            editionIndex = $Index; diskLayout = 'uefiGptWithRecovery'; wipeDisk = $true; targetDisk = $Rule; bypassHardwareRequirements = $true
            winPECommands = $Commands
            computerNameMode = 'fixed'; computerName = 'ESSAI-DISQUES'
            localAccounts = @(@{ name = 'Testeur'; password = $password; isAdministrator = $true })
            autoLogon = @{ enabled = $true; username = 'Testeur'; password = $password; logonCount = 1 }
        }
    }
    $file = Join-Path $WorkDirectory "disques-$Label.ntlike.json"
    [IO.File]::WriteAllText($file, ($preset | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding $false))
    $answer = Join-Path $directory 'autounattend.xml'
    $code = Invoke-Logged $Program @('unattend', 'generate', $file, '-o', $answer, '--architecture', 'amd64')
    Add-Check "Fichier de réponses, règle $Label" $(if ($code -eq 0 -and (Test-Path -LiteralPath $answer)) { 'OK' } else { 'ECHEC' }) "code $code"
    $answer
}

# Scripts contenus dans le fichier de réponses, comme WinPE les écrit.
function Expand-AnswerScripts([Parameter(Mandatory)] [string] $Answer, [Parameter(Mandatory)] [string] $Directory) {
    New-Item -ItemType Directory -Force -Path $Directory | Out-Null
    $xml = New-Object System.Xml.XmlDocument
    $xml.Load($Answer)
    foreach ($file in $xml.GetElementsByTagName('File', 'urn:ntlike:setup')) {
        [IO.File]::WriteAllText((Join-Path $Directory $file.GetAttribute('name')), ($file.InnerText -replace '\r?\n', "`r`n"), [Text.Encoding]::ASCII)
    }
}

# Petite ISO d'un seul fichier, écrite par Windows (IMAPI).
function New-AnswerDisc([Parameter(Mandatory)] [string] $Answer, [Parameter(Mandatory)] [string] $Path) {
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
    $image = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
    $image.FileSystemsToCreate = 3
    $image.VolumeName = 'REPONSES'
    $image.Root.AddTree((Split-Path -Parent $Answer), $false)
    $result = $image.CreateResultImage()
    [NtlikeIso]::Save($result.ImageStream, $Path, $result.BlockSize, $result.TotalBlocks)
}

function Use-Disk([Parameter(Mandatory)] [string] $Path, [Parameter(Mandatory)] [scriptblock] $Block, [switch] $Write) {
    $access = if ($Write) { 'ReadWrite' } else { 'ReadOnly' }
    $number = (Mount-DiskImage -ImagePath $Path -Access $access -PassThru | Get-DiskImage).Number
    try { & $Block $number } finally { Dismount-DiskImage -ImagePath $Path | Out-Null }
}

# Ce qu'un effacement changerait : style, partitions, volumes et contenu du fichier témoin.
function Get-Fingerprint([Parameter(Mandatory)] [string] $Path) {
    Use-Disk $Path {
        param($number)
        $disk = Get-Disk -Number $number
        $lines = @("style $($disk.PartitionStyle), identifiant $($disk.Guid)$($disk.Signature)")
        foreach ($partition in @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Sort-Object Offset)) {
            $lines += "partition $($partition.PartitionNumber) à $($partition.Offset), $($partition.Size) octets, $($partition.Guid)"
            $volume = $partition | Get-Volume -ErrorAction SilentlyContinue
            if (-not $volume) { continue }
            foreach ($file in [IO.Directory]::GetFiles($volume.Path)) {
                $stream = [IO.File]::OpenRead($file)
                try { $lines += "$([IO.Path]::GetFileName($file)) $((Get-FileHash -InputStream $stream).Hash)" } finally { $stream.Dispose() }
            }
        }
        $lines -join "`n"
    }
}

function New-Disks([Parameter(Mandatory)] [string] $Label) {
    $large = Join-Path $WorkDirectory "$Label-0-grand.vhdx"
    $small = Join-Path $WorkDirectory "$Label-1-petit.vhdx"
    foreach ($path in $large, $small) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
    New-VHD -Path $large -SizeBytes 120GB -Dynamic | Out-Null
    New-VHD -Path $small -SizeBytes 80GB -Dynamic | Out-Null
    Use-Disk $large -Write {
        param($number)
        Initialize-Disk -Number $number -PartitionStyle GPT
        $volume = New-Partition -DiskNumber $number -UseMaximumSize | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'Donnees'
        $bytes = New-Object byte[] (32MB)
        (New-Object Random 7).NextBytes($bytes)
        [IO.File]::WriteAllBytes($volume.Path + 'temoin.bin', $bytes)
    }
    [pscustomobject]@{ Large = $large; Small = $small; Before = (Get-Fingerprint $large); SmallBefore = (Get-Fingerprint $small) }
}

# Disque de 1 Go dont le script copie sur lui-même le journal de WinPE, jusqu'à la ligne qui dit que rien n'a été effacé.
function New-ProofDisk {
    $path = Join-Path $WorkDirectory 'preuve.vhdx'
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    New-VHD -Path $path -SizeBytes 1GB -Dynamic | Out-Null
    Use-Disk $path -Write {
        param($number)
        Initialize-Disk -Number $number -PartitionStyle GPT
        $volume = New-Partition -DiskNumber $number -UseMaximumSize | Format-Volume -FileSystem NTFS -NewFileSystemLabel 'PREUVE'
        $lines = '@echo off', ':copie', 'ping -n 4 127.0.0.1 >nul', 'copy /y X:\NTLike\deploy.log "%~dp0deploy.log" >nul 2>&1',
            'find "Aucun disque n''a ete modifie" "%~dp0deploy.log" >nul 2>&1', 'if %ERRORLEVEL% NEQ 0 goto copie'
        [IO.File]::WriteAllText($volume.Path + 'preuve.cmd', ($lines -join "`r`n") + "`r`n", [Text.Encoding]::ASCII)
    }
    $path
}

# Journal copié par WinPE ; vide si la machine n'a jamais lancé le script. L'arrêt brutal laisse un journal NTFS à rejouer : montage en écriture.
function Get-ProofLog([Parameter(Mandatory)] [string] $Path) {
    Use-Disk $Path -Write {
        param($number)
        $volume = Get-Partition -DiskNumber $number | Get-Volume | Where-Object FileSystemLabel -eq 'PREUVE'
        $file = $volume.Path + 'deploy.log'
        if ([IO.File]::Exists($file)) { [IO.File]::ReadAllText($file) } else { '' }
    }
}

function Show-Screen([Parameter(Mandatory)] [string] $Label) {
    $file = Join-Path $screens "$Label.jpg"
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'Get-VmScreen.ps1') -VMName $name -Path $file 2>&1 | Out-Null
    if (-not (Test-Path -LiteralPath $file)) { return }
    $text = [Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    Write-Host "##ECRAN $Label"
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host $text.Substring($i, [Math]::Min(4000, $text.Length - $i)) }
    Write-Host '##FIN'
}

# Machine UEFI : disque 0 = le grand, disque 1 = le petit, support d'origine, puis le DVD du fichier de réponses.
function Start-DiskMachine([Parameter(Mandatory)] $Disks, [Parameter(Mandatory)] [string] $Answer, [string] $Proof) {
    Remove-Machine
    $disc = Join-Path $WorkDirectory 'reponses.iso'
    if (Test-Path -LiteralPath $disc) { Remove-Item -LiteralPath $disc -Force }
    New-AnswerDisc $Answer $disc
    $memory = Get-VmMemory $MemoryMegabytes
    New-VM -Name $name -Generation 2 -MemoryStartupBytes ($memory * 1MB) -VHDPath $Disks.Large -Path $WorkDirectory | Out-Null
    Add-VMHardDiskDrive -VMName $name -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 1 -Path $Disks.Small
    Add-VMDvdDrive -VMName $name -ControllerNumber 0 -ControllerLocation 2 -Path $Image
    Add-VMDvdDrive -VMName $name -ControllerNumber 0 -ControllerLocation 3 -Path $disc
    if ($Proof) { Add-VMHardDiskDrive -VMName $name -ControllerType SCSI -ControllerNumber 0 -ControllerLocation 4 -Path $Proof }
    Set-VM -Name $name -ProcessorCount ([Environment]::ProcessorCount) -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Disabled
    Set-VMFirmware -VMName $name -FirstBootDevice (Get-VMDvdDrive -VMName $name -ControllerNumber 0 -ControllerLocation 2) -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
    Start-TestMachine $name $memory
    $id = (Get-VM -Name $name).Id.ToString()
    for ($i = 0; $i -lt 15; $i++) {
        try { Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_Keyboard -Filter "SystemName='$id'" | Invoke-CimMethod -MethodName TypeKey -Arguments @{ keyCode = [uint32]32 } | Out-Null } catch { Write-Verbose "$_" }
        Start-Sleep -Milliseconds 700
    }
}

function Remove-Machine {
    if (-not (Get-VM -Name $name -ErrorAction SilentlyContinue)) { return }
    Stop-VM -Name $name -TurnOff -Force -ErrorAction SilentlyContinue
    Remove-VM -Name $name -Force
}

$failures = 0
try {
    Write-Section 'Disques de cet ordinateur, lus par disks.vbs'
    $smallest = New-AnswerFile 'petit' @{ choice = 'smallest' }
    $scripts = Join-Path $WorkDirectory 'scripts'
    Expand-AnswerScripts $smallest $scripts
    $cscript = Join-Path $env:SystemRoot 'System32\cscript.exe'
    $lines = @(& $cscript //Nologo //E:vbscript (Join-Path $scripts 'disks.vbs') $scripts (Join-Path $scripts 'layout.txt') $env:SystemDrive 20 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $lines | Write-Host
    Confirm-That 'disks.vbs décide sans erreur' { if ($code -in 10, 11, 12, 13) { $true } else { "code $code" } } "code $code"
    foreach ($disk in Get-Disk | Where-Object Size -gt 0) {
        # Win32_DiskDrive arrondit la taille au cylindre : un Go d'écart au plus.
        $gigabytes = [int][Math]::Round($disk.Size / 1e9)
        Confirm-That "Disque $($disk.Number) reconnu" { if ($lines -match "^Disque $($disk.Number) : .*, ($gigabytes|$($gigabytes - 1)) Go, ") { $true } else { "absent : $gigabytes Go, $($disk.BusType)" } }
    }
    $system = (Get-Partition -DriveLetter $env:SystemDrive[0]).DiskNumber
    Confirm-That "Disque $system écarté : il porte le support" { [bool]($lines -match "^Disque $system : .* - ecarte : support d'installation") }

    Write-Section 'Contenu de boot.wim'
    $drive = (Mount-DiskImage -ImagePath $Image -PassThru | Get-Volume).DriveLetter
    $mount = Join-Path $WorkDirectory 'boot'
    try {
        foreach ($number in 1, 2) {
            New-Item -ItemType Directory -Force -Path $mount | Out-Null
            Mount-WindowsImage -ImagePath "${drive}:\sources\boot.wim" -Index $number -Path $mount -ReadOnly | Out-Null
            try {
                foreach ($file in 'cscript.exe', 'vbscript.dll', 'scrrun.dll', 'wbem\WmiPrvSE.exe', 'wbem\cimwin32.dll') {
                    Confirm-That "boot.wim $number : $file" { Test-Path -LiteralPath (Join-Path $mount "Windows\System32\$file") }
                }
                $storage = Test-Path -LiteralPath (Join-Path $mount 'Windows\System32\wbem\storagewmi.dll')
                Add-Check "boot.wim $number : espace de noms Storage" $(if ($storage) { 'OK' } else { 'IGNORE' }) $(if (-not $storage) { 'absent : inventaire par Win32_DiskDrive seulement' })
                Get-WindowsPackage -Path $mount | Where-Object PackageName -like 'WinPE*' | ForEach-Object { "  $($_.PackageName)" } | Write-Host
            }
            finally { Dismount-WindowsImage -Path $mount -Discard | Out-Null }
        }
    }
    finally { Dismount-DiskImage -ImagePath $Image | Out-Null }

    if (-not $Quick) {
        Write-Section 'Règle « le plus petit » : installation'
        $disks = New-Disks 'petit'
        Start-DiskMachine $disks $smallest
        $started = Get-Date
        $credential = New-Object System.Management.Automation.PSCredential '.\Testeur', (ConvertTo-SecureString $env:NTLIKE_ESSAI_MOTDEPASSE -AsPlainText -Force)
        $guest = $null
        $picture = [datetime]::MinValue
        while (-not $guest -and ((Get-Date) - $started).TotalMinutes -lt $TimeoutMinutes) {
            Start-Sleep -Seconds 15
            if (((Get-Date) - $picture).TotalSeconds -ge 120) { Show-Screen ('petit-{0:000}' -f [int]((Get-Date) - $started).TotalMinutes); $picture = Get-Date }
            if ("$((Get-VM -Name $name).Heartbeat)" -notlike 'Ok*') { continue }
            try {
                $guest = Invoke-Command -VMName $name -Credential $credential -ErrorAction Stop -ScriptBlock {
                    $ProgressPreference = 'SilentlyContinue'
                    $log = 'C:\Windows\Logs\NTLike\deploy.log'
                    [pscustomobject]@{
                        Disk = (Get-Partition -DriveLetter C | Get-Disk).Size
                        Log = $(if (Test-Path -LiteralPath $log) { [IO.File]::ReadAllText($log) })
                        Recovery = (& "$env:SystemRoot\System32\reagentc.exe" /info | Out-String)
                        Name = $env:COMPUTERNAME
                    }
                }
            }
            catch { Write-Verbose "$_" }
        }
        Show-Screen 'petit-fin'
        Confirm-That 'Windows est installé' { [bool]$guest } ('en {0:N0} min' -f ((Get-Date) - $started).TotalMinutes)
        if ($guest) {
            $guest.Log | Write-Host
            Confirm-Equal 'Windows est sur le petit disque' 80GB $guest.Disk
            Confirm-Equal 'Suite du fichier de réponses appliquée (nom du poste)' 'ESSAI-DISQUES' $guest.Name
            Confirm-That 'Le journal donne le motif' { [bool]($guest.Log -match 'Disque 1 retenu : le plus petit') }
            Confirm-That 'Le journal décrit les deux disques' { [bool]($guest.Log -match '(?m)^Disque 0 : ' -and $guest.Log -match '(?m)^Disque 1 : ') }
            Confirm-That 'Windows RE actif' { [bool]($guest.Recovery -match 'Enabled|Activ') } ($guest.Recovery -split "`n" | Select-Object -Skip 3 -First 2 | Out-String).Trim()
        }
        Remove-Machine
        Confirm-Equal 'Grand disque intact' $disks.Before (Get-Fingerprint $disks.Large)
        foreach ($path in $disks.Large, $disks.Small) { Remove-Item -LiteralPath $path -Force }

        Write-Section 'Règle « seulement s''il n''y en a qu''un » : rien ne doit être effacé'
        $only = New-AnswerFile 'seul' @{ choice = 'only' } @(@{ commandLine = 'cmd.exe /c for %D in (C D E F G H I J) do if exist %D:\preuve.cmd start "" /min cmd.exe /c %D:\preuve.cmd'; description = 'Copie du journal' })
        $disks = New-Disks 'seul'
        $proof = New-ProofDisk
        Start-DiskMachine $disks $only $proof
        for ($minute = 1; $minute -le $StopMinutes; $minute++) { Start-Sleep -Seconds 60; if ($minute % 2 -eq 0) { Show-Screen "seul-$minute" } }
        Remove-Machine
        $log = Get-ProofLog $proof
        $log | Write-Host
        Confirm-That 'WinPE a appliqué la règle et l''a refusée' { if ($log -match 'Plusieurs disques conviennent' -and $log -match 'Aucun disque n''a ete modifie') { $true } else { 'journal absent ou sans le motif' } }
        Confirm-Equal 'Grand disque intact' $disks.Before (Get-Fingerprint $disks.Large)
        Confirm-Equal 'Petit disque intact' $disks.SmallBefore (Get-Fingerprint $disks.Small)
        foreach ($path in $disks.Large, $disks.Small, $proof) { Remove-Item -LiteralPath $path -Force }
    }
}
catch { Add-Check 'Essai des disques' 'ECHEC' "$($_.Exception.Message) ($($_.InvocationInfo.ScriptLineNumber))" }
finally {
    if (-not $KeepMachine) { Remove-Machine }
}
$failures += Save-Checks $report 'disques'
exit [Math]::Min(1, $failures)
