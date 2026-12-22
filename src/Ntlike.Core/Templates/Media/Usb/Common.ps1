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

function Format-NtlikeUsbSize([long]$Bytes) { return '{0:N1} Go' -f ($Bytes / 1GB) }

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
    $disk = Get-NtlikeUsbDisk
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

function Test-NtlikeUsbBootFile([string]$Relative) {
    # Partition de démarrage FAT32 d'une clé à deux partitions : tout sauf « sources », dont seul boot.wim est gardé.
    $name = $Relative.Replace('/', '\')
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
