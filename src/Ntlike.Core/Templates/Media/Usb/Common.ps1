# --- Fonctions communes NTLike : clé USB amorçable ---
# Variables : $NtlState (fichier d'état), $NtlNumber, $NtlName, $NtlPath, $NtlSize, $NtlSerial (disque choisi).

function Get-NtlikeUsbRoot {
    param([Parameter(Mandatory = $true)][string]$Letter)
    return $Letter + ':\'
}

function Write-NtlikeUsbWarning([string]$Text) {
    # Préfixe lu par l'exécution ; Write-Warning dépend de la langue de Windows et coupe les lignes.
    Write-Host ('AVERTISSEMENT : ' + ($Text -replace '\s+', ' '))
}

function ConvertTo-NtlikeUsbText($Value) {
    # Modèle et numéro de série sont parfois complétés par des espaces ou des caractères de contrôle.
    return ([string]$Value -replace '\p{Cc}', '').Trim()
}

function Format-NtlikeUsbSize([long]$Bytes) {
    if ($Bytes -lt 1GB) { return '{0:N0} Mo' -f [math]::Ceiling($Bytes / 1MB) }
    return '{0:N1} Go' -f ($Bytes / 1GB)
}

function Read-NtlikeUsbState {
    if (-not [System.IO.File]::Exists($NtlState)) { throw 'La création de la clé doit reprendre depuis le début.' }
    return [System.IO.File]::ReadAllText($NtlState) | ConvertFrom-Json
}

function Write-NtlikeUsbState {
    param([Parameter(Mandatory = $true)]$State)
    [System.IO.Directory]::CreateDirectory((Split-Path -Parent $NtlState)) | Out-Null
    [System.IO.File]::WriteAllText($NtlState, (ConvertTo-Json -InputObject $State -Compress), (New-Object System.Text.UTF8Encoding($false)))
}

function Get-NtlikeUsbDisk {
    # Le numéro d'un disque change quand un autre est débranché : chemin, taille et numéro de série doivent être les mêmes.
    $disk = Get-Disk -Number $NtlNumber -ErrorAction SilentlyContinue
    if ($disk -and (ConvertTo-NtlikeUsbText $disk.Path) -eq $NtlPath -and [long]$disk.Size -eq $NtlSize -and (ConvertTo-NtlikeUsbText $disk.SerialNumber) -ceq $NtlSerial) { return $disk }
    throw "Le disque $NtlNumber n'est plus « $NtlName » : actualisez la liste des disques."
}

function Assert-NtlikeUsbLetters {
    # Les volumes créés doivent toujours être ceux de la clé.
    param([Parameter(Mandatory = $true)]$State)
    $disk = Get-NtlikePreparedUsbDisk
    foreach ($letter in @($State.boot, $State.data)) {
        if (-not $letter) { continue }
        $partition = Get-Partition -DriveLetter $letter -ErrorAction SilentlyContinue
        if (-not $partition -or [int]$partition.DiskNumber -ne [int]$disk.Number) { throw ('Le volume {0}: de la clé a disparu.' -f $letter) }
    }
}

function Get-NtlikeUsbFiles {
    # Fichiers du support : chemin relatif et taille.
    param([Parameter(Mandatory = $true)][string]$Root)
    $base = $Root.TrimEnd([char[]]@('\', '/')) + [System.IO.Path]::DirectorySeparatorChar
    foreach ($top in @(Get-ChildItem -LiteralPath $base -Force)) {
        if ('System Volume Information', '$RECYCLE.BIN' -contains $top.Name) { continue }
        $files = @($top)
        if ($top.PSIsContainer) { $files = @(Get-ChildItem -LiteralPath $top.FullName -Recurse -Force -File) }
        foreach ($file in $files) {
            [pscustomobject]@{ Path = $file.FullName; Relative = $file.FullName.Substring($base.Length); Length = [long]$file.Length; Date = $file.LastWriteTimeUtc }
        }
    }
}

function Test-NtlikeUsbBootFile($File) {
    # Partition de démarrage FAT32 d'une clé à deux partitions : tout sauf « sources », dont seul boot.wim est gardé, et sauf les fichiers de
    # plus de 4 Go dont le démarrage se passe. La partition NTFS a tous les fichiers.
    $name = $File.Relative.Replace('/', '\')
    if ($File.Length -gt 4294967295 -and $name -notmatch '^(boot|efi)\\|^bootmgr|^sources\\boot\.wim$') { return $false }
    return -not $name.StartsWith('sources\', [System.StringComparison]::OrdinalIgnoreCase) -or $name -eq 'sources\boot.wim'
}

function Test-NtlikeUsbSplit($File) {
    # install.wim trop grand pour FAT32 : il est découpé en .swm.
    return $File.Length -gt 4294967295 -and $File.Relative.Replace('/', '\') -eq 'sources\install.wim'
}

function Measure-NtlikeUsbFiles([object[]]$Files) {
    # Place occupée sur la clé : blocs de 32 Ko, structures du système de fichiers.
    $sum = 64MB
    foreach ($file in $Files) { $sum += [math]::Ceiling($file.Length / 32KB) * 32KB }
    return [long]$sum
}

function Close-NtlikeUsbSource {
    # Démonte l'ISO monté par NTLike, même après une interruption en plein montage.
    if (-not [System.IO.File]::Exists($NtlState)) { return }
    $state = Read-NtlikeUsbState
    if ($state.letter) {
        [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: /D' -f $state.letter))
    }
    foreach ($image in @($state.image, $state.staging)) {
        if (-not $image -or -not [System.IO.File]::Exists($image)) { continue }
        try {
            if ((Get-DiskImage -ImagePath $image -ErrorAction Stop).Attached) { Dismount-DiskImage -ImagePath $image -ErrorAction Stop | Out-Null }
        }
        catch { Write-NtlikeUsbWarning ("L'ISO reste monté : {0} ({1})" -f $image, $_.Exception.Message) }
    }
    if ($state.staging -and [System.IO.File]::Exists($state.staging)) { Remove-Item -LiteralPath $state.staging -Force -ErrorAction SilentlyContinue }
    Remove-Item -LiteralPath $NtlState -Force -ErrorAction SilentlyContinue
}

function Assert-NtlikeUsbErasable {
    # Dernier contrôle avant l'effacement : ni Windows, ni l'image, ni l'espace de travail.
    # -Chosen : c'est aussi le disque choisi, un disque vidé depuis, ou la clé que NTLike a déjà préparée avant une reprise.
    param([Parameter(Mandatory = $true)]$Disk, [switch]$Chosen)
    if ($Chosen -and -not (Test-NtlikeUsbSameContent $Disk)) { throw "Le contenu du disque $NtlNumber a changé : actualisez la liste des disques." }
    if ($Disk.IsSystem -or $Disk.IsBoot) { throw 'Le disque de Windows ne peut pas être effacé.' }
    $paths = @($NtlProtected) + $env:SystemRoot
    foreach ($path in $paths) {
        try {
            # Dossier d'un ISO déjà monté : c'est le fichier ISO qui compte.
            $volume = Get-Volume -FilePath $path -ErrorAction Stop
            if ([string]$volume.DriveType -eq 'CD-ROM') {
                $image = [string]($volume | Get-DiskImage -ErrorAction Stop).ImagePath
                if (-not $image) { continue }
                $path = $image
                $volume = Get-Volume -FilePath $image -ErrorAction Stop
            }
            $partition = $volume | Get-Partition -ErrorAction Stop
        }
        catch { continue }
        if (@($partition | Where-Object { [int]$_.DiskNumber -eq [int]$Disk.Number }).Count -gt 0) { throw "Ce disque contient $path : il ne peut pas être effacé." }
    }
}

function Get-NtlikeUsbId($Disk) {
    if ([string]$Disk.PartitionStyle -eq 'GPT') { return ([string]$Disk.Guid).ToLowerInvariant() }
    if ([string]$Disk.PartitionStyle -eq 'MBR') { return [string]$Disk.Signature }
    return ''
}

function Get-NtlikeUsbMark { return (Join-Path (Split-Path -Parent $NtlState) 'cle.txt') }

function Set-NtlikeUsbMark {
    # La clé préparée n'a plus son identité d'origine : une reprise la reconnaît à celle-ci.
    [System.IO.Directory]::CreateDirectory((Split-Path -Parent $NtlState)) | Out-Null
    [System.IO.File]::WriteAllText((Get-NtlikeUsbMark), $NtlPath + '|' + (Get-NtlikeUsbId (Get-NtlikeUsbDisk)))
}

function Test-NtlikeUsbSameContent($Disk) {
    $id = Get-NtlikeUsbId $Disk
    if ($id -eq $NtlId -or -not $id) { return $true }
    return (Test-NtlikeUsbMark $Disk)
}

function Test-NtlikeUsbMark($Disk) {
    $mark = Get-NtlikeUsbMark
    return [System.IO.File]::Exists($mark) -and [System.IO.File]::ReadAllText($mark) -eq ($NtlPath + '|' + (Get-NtlikeUsbId $Disk))
}

function Get-NtlikePreparedUsbDisk {
    # Après diskpart, exiger la signature enregistrée à la préparation, même si les lettres sont restées les mêmes.
    $disk = Get-NtlikeUsbDisk
    if (-not (Test-NtlikeUsbMark $disk)) { throw "Le disque $NtlNumber ne correspond pas à la clé préparée : actualisez la liste des disques." }
    return $disk
}

function Invoke-NtlikeUsbDiskpart([string[]]$Lines) {
    $file = Join-Path (Split-Path -Parent $NtlState) 'diskpart.txt'
    [System.IO.File]::WriteAllLines($file, $Lines, [System.Text.Encoding]::ASCII)
    try { return (Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\diskpart.exe') -Arguments ('/s ' + (ConvertTo-NtlikeArgument $file))) }
    finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
}

function Get-NtlikeUsbOpening($Disk) {
    # Premières lignes de diskpart. Mettre en ligne un disque qui l'est déjà affiche une erreur : seulement au besoin.
    $lines = @("select disk $NtlNumber", 'attributes disk clear readonly noerr')
    if ($Disk.IsOffline) { $lines += 'online disk noerr' }
    return $lines
}

function Clear-NtlikeUsbDisk([string[]]$Lines) {
    # Un volume encore ouvert (Explorateur, antivirus) fait parfois échouer le premier essai, souvent au formatage : « clean » a déjà
    # changé la signature. Elle est notée tout de suite, pour ce nouvel essai et pour une reprise ; une clé échangée ensuite est refusée.
    $code = Invoke-NtlikeUsbDiskpart $Lines
    if ($code -eq 0) { return }
    Write-Host "diskpart : code $code, nouvel essai."
    try { Set-NtlikeUsbMark } catch { Write-Host $_.Exception.Message }
    Start-Sleep -Seconds 5
    Assert-NtlikeUsbErasable (Get-NtlikeUsbDisk) -Chosen
    $code = Invoke-NtlikeUsbDiskpart $Lines
    if ($code -eq 0) { return }
    try { Set-NtlikeUsbMark } catch { Write-Host $_.Exception.Message }
    throw "La clé n'a pas pu être préparée (diskpart, code $code)."
}

function Open-NtlikeUsbDevice([bool]$Write) {
    # .NET refuse d'ouvrir un disque par son nom : CreateFile, sans le cache de Windows, en lecture ou en écriture, partagé.
    if (-not ('NTLike.Usb.Native' -as [type])) {
        Add-Type -Namespace NTLike.Usb -Name Native -MemberDefinition '[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);'
    }
    $access = [System.IO.FileAccess]::Read
    $rights = [uint32]2147483648
    if ($Write) {
        $access = [System.IO.FileAccess]::ReadWrite
        $rights = [uint32]3221225472
    }
    $handle = [NTLike.Usb.Native]::CreateFileW(('\\.\PhysicalDrive{0}' -f $NtlNumber), $rights, 3, [IntPtr]::Zero, 3, [uint32]2147483648, [IntPtr]::Zero)
    if ($handle.IsInvalid) { throw ('Le disque {0} ne s''ouvre pas : {1}' -f $NtlNumber, (New-Object System.ComponentModel.Win32Exception([System.Runtime.InteropServices.Marshal]::GetLastWin32Error())).Message) }
    return (New-Object System.IO.FileStream($handle, $access, 1, $false))
}

function Get-NtlikeUsbRound([long]$Length) {
    # Un disque se lit et s'écrit par secteurs entiers : 4096 convient à tous.
    return [long]([math]::Ceiling($Length / 4096) * 4096)
}

function Assert-NtlikeUsbImageSize([long]$Length) {
    if ($Length -eq 0) { throw "Image vide : $NtlSource" }
    if ((Get-NtlikeUsbRound $Length) -gt $NtlSize) { throw ('Pas assez de place : {0} nécessaires, {1} utilisables.' -f (Format-NtlikeUsbSize $Length), (Format-NtlikeUsbSize $NtlSize)) }
}

function Read-NtlikeUsbBlock($Stream, [byte[]]$Buffer, [int]$Count) {
    # Remplit le bloc : une lecture peut rendre moins que demandé.
    $done = 0
    while ($done -lt $Count) {
        $read = $Stream.Read($Buffer, $done, $Count - $done)
        if ($read -eq 0) { throw 'Lecture interrompue : fichier ou disque plus court que prévu.' }
        $done += $read
    }
}
