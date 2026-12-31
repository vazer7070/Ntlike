# Ouvre les sources en lecture seule et vérifie qu'elles sont celles du plan, avant d'écrire quoi que ce soit.
# Variables : $NtlSources (Number, Path, Kind, Image, Id, Count), $NtlDestination, $NtlOverwrite, $NtlDestinationIsFolder.

function Mount-NtlikeSource {
    # Monte un ISO ou un disque virtuel ; un partage, un fichier fragmenté ou compressé passe par une copie locale.
    param([Parameter(Mandatory = $true)]$Source)
    $state = [pscustomobject]@{ image = ''; staging = ''; letter = ''; root = '' }
    $image = $Source.Path
    $attached = $false
    try { $attached = [bool](Get-DiskImage -ImagePath $image -ErrorAction Stop).Attached } catch { $attached = $false }
    if ($attached) { return @($state, $image) }
    # L'état est écrit avant le montage : une interruption laisse de quoi démonter.
    $state.image = $image
    Set-NtlikeSourceState -Number $Source.Number -State $state
    try { Mount-DiskImage -ImagePath $image -Access ReadOnly -ErrorAction Stop | Out-Null }
    catch {
        if ($Source.Kind -ne 'Iso') { throw ('Ce disque ne s''ouvre pas : {0} {1}' -f $image, $_.Exception.Message) }
        Write-Host ('Montage impossible ({0}) : copie locale de l''ISO.' -f $_.Exception.Message)
        $state.image = ''
        $state.staging = Join-Path $NtlState ('source-' + $Source.Number + '.iso')
        Set-NtlikeSourceState -Number $Source.Number -State $state
        Copy-Item -LiteralPath $image -Destination $state.staging -Force
        [void](Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\fsutil.exe') -Arguments ('sparse setflag {0} 0' -f (ConvertTo-NtlikeArgument $state.staging)))
        $image = $state.staging
        Mount-DiskImage -ImagePath $image -Access ReadOnly -ErrorAction Stop | Out-Null
    }
    return @($state, $image)
}

function Open-NtlikeIso {
    param([Parameter(Mandatory = $true)]$Source)
    $state, $image = Mount-NtlikeSource -Source $Source
    $volume = $null
    $letter = ''
    for ($try = 0; $try -lt 30; $try++) {
        $volume = Get-DiskImage -ImagePath $image | Get-Volume -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($volume) { $letter = [string]$volume.DriveLetter }
        if ($letter -match '^[A-Za-z]$') { break }
        Start-Sleep -Milliseconds 500
    }
    if ($letter -notmatch '^[A-Za-z]$') {
        if (-not $volume -or -not $volume.Path) { throw "L'ISO est monté mais son contenu est introuvable : $image" }
        $letter = Get-NtlikeFreeDriveLetter
        $state.letter = $letter
        Set-NtlikeSourceState -Number $Source.Number -State $state
        $code = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\mountvol.exe') -Arguments ('{0}: {1}' -f $letter, $volume.Path)
        if ($code -ne 0) { throw "Aucune lettre n'a pu être donnée à l'ISO (mountvol, code $code)." }
    }
    $state.root = $letter + ':\'
    Set-NtlikeSourceState -Number $Source.Number -State $state
}

function Open-NtlikeDisk {
    # Partition de Windows d'un disque virtuel : la première qui a une ruche SOFTWARE.
    param([Parameter(Mandatory = $true)]$Source)
    $state, $image = Mount-NtlikeSource -Source $Source
    $refusal = ''
    $disk = $null
    for ($try = 0; $try -lt 30 -and -not $disk; $try++) {
        $disk = Get-DiskImage -ImagePath $image | Get-Disk -ErrorAction SilentlyContinue
        if (-not $disk) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $disk) { throw "Le disque virtuel n'apparaît pas dans Windows : $image" }
    if ($disk.IsOffline) {
        # Stratégie de Windows, ou disque de même identifiant déjà présent (une copie) : sans mise en ligne, aucune partition n'est lisible.
        # Un disque que l'utilisateur a attaché lui-même peut l'être en écriture : Windows y changerait l'identifiant.
        $reason = ''
        if ($state.image) { try { Set-Disk -Number $disk.Number -IsOffline $false -ErrorAction Stop } catch { $reason = ' ' + $_.Exception.Message } }
        if ((Get-Disk -Number $disk.Number).IsOffline) { throw "Windows garde ce disque hors connexion (une copie est peut-être déjà ouverte) : $image$reason" }
        for ($try = 0; $try -lt 20 -and -not (Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue); $try++) { Start-Sleep -Milliseconds 500 }
    }
    foreach ($partition in @(Get-Partition -DiskNumber $disk.Number -ErrorAction SilentlyContinue)) {
        if ('System', 'Reserved', 'Recovery' -contains [string]$partition.Type) { continue }
        $letter = [string]$partition.DriveLetter
        # Windows donne ses lettres un instant après le montage, et refuse la demande faite au même moment.
        for ($try = 0; $try -lt 10 -and $letter -notmatch '^[A-Za-z]$'; $try++) {
            if ($try -gt 0) { Start-Sleep -Milliseconds 500 }
            try { Add-PartitionAccessPath -DiskNumber $disk.Number -PartitionNumber $partition.PartitionNumber -AssignDriveLetter -ErrorAction Stop } catch { $refusal = ' ' + $_.Exception.Message }
            $letter = [string](Get-Partition -DiskNumber $disk.Number -PartitionNumber $partition.PartitionNumber -ErrorAction SilentlyContinue).DriveLetter
        }
        if ($letter -match '^[A-Za-z]$' -and (Test-Path -LiteralPath ($letter + ':\Windows\System32\config\SOFTWARE') -PathType Leaf)) {
            $state.root = $letter + ':\'
            Set-NtlikeSourceState -Number $Source.Number -State $state
            return
        }
    }
    throw "Aucun Windows lisible dans $($Source.Path) (disque vide ou chiffré par BitLocker).$refusal"
}

function Test-NtlikeGeneralized {
    # État laissé par sysprep dans le registre du disque ; $null s'il est illisible. La ruche est lue dans une copie.
    param([Parameter(Mandatory = $true)][string]$Root)
    $folder = Join-Path $NtlState 'ruche'
    $file = Join-Path $folder 'SOFTWARE'
    $key = 'HKLM\NTLIKE_CONVERSION'
    $loaded = $false
    try {
        New-Item -ItemType Directory -Force -Path $folder | Out-Null
        foreach ($name in 'SOFTWARE', 'SOFTWARE.LOG1', 'SOFTWARE.LOG2') {
            $from = Join-Path $Root ('Windows\System32\config\' + $name)
            if (Test-Path -LiteralPath $from -PathType Leaf) { Copy-Item -LiteralPath $from -Destination (Join-Path $folder $name) -Force }
        }
        Get-ChildItem -LiteralPath $folder -Force | ForEach-Object { $_.Attributes = 'Normal' }
        if ((Invoke-NtlikeProcess -FilePath $NtlReg -Arguments ('load ' + $key + ' ' + (ConvertTo-NtlikeArgument $file))) -ne 0) { return $null }
        $loaded = $true
        # Avec « Stop », Windows PowerShell 5.1 arrêterait l'appel à la première ligne de la sortie d'erreur.
        $ErrorActionPreference = 'Continue'
        $text = (& $NtlReg query ($key + '\Microsoft\Windows\CurrentVersion\Setup\State') /v ImageState 2>&1 | Out-String)
        if ($text -notmatch 'IMAGE_STATE_\w+') { return $null }
        Write-Host ('État de Windows : ' + $Matches[0])
        return $Matches[0] -like 'IMAGE_STATE_GENERALIZE_*'
    }
    catch { return $null }
    finally {
        if ($loaded) { [void](Invoke-NtlikeProcess -FilePath $NtlReg -Arguments ('unload ' + $key)) }
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if ($NtlDestinationIsFolder) {
    if (Test-Path -LiteralPath $NtlDestination -PathType Leaf) { throw "Un fichier porte déjà le nom de ce dossier : $NtlDestination" }
    if (Test-Path -LiteralPath $NtlDestination -PathType Container) {
        $NtlContent = @(Get-ChildItem -LiteralPath $NtlDestination -Force)
        if ($NtlContent.Count -gt 0) {
            if (-not $NtlOverwrite) { throw "Le dossier existe déjà : $NtlDestination" }
            $NtlImages = @('wim', 'esd', 'swm' | Where-Object { Test-Path -LiteralPath (Join-Path $NtlDestination ('sources\install.' + $_)) -PathType Leaf })
            if ($NtlImages.Count -eq 0) { throw "Ce dossier contient autre chose qu'un support de Windows : $NtlDestination" }
        }
    }
}
else {
    if (Test-Path -LiteralPath $NtlDestination -PathType Container) { throw "Un dossier porte déjà le nom de ce fichier : $NtlDestination" }
    if (-not $NtlOverwrite) {
        if (Test-Path -LiteralPath $NtlDestination -PathType Leaf) { throw "Le fichier existe déjà : $NtlDestination" }
        if ($NtlDestination -like '*.swm' -and (Test-Path -LiteralPath (Split-Path -Parent $NtlDestination) -PathType Container)) {
            $NtlParts = '^' + [regex]::Escape([System.IO.Path]::GetFileNameWithoutExtension((Split-Path -Leaf $NtlDestination))) + '\d+\.swm$'
            foreach ($NtlPart in @(Get-ChildItem -LiteralPath (Split-Path -Parent $NtlDestination) -Force -File | Where-Object { $_.Name -match $NtlParts })) { throw ('Une partie d''une autre image porte ce nom : ' + $NtlPart.FullName) }
        }
    }
}

Add-NtlikeWimType
foreach ($NtlItem in $NtlSources) {
    if ('Iso', 'VirtualDisk' -contains $NtlItem.Kind) {
        if (-not (Test-Path -LiteralPath $NtlItem.Path -PathType Leaf)) { throw ('Source introuvable : ' + $NtlItem.Path) }
        if ($NtlItem.Kind -eq 'Iso') { Open-NtlikeIso -Source $NtlItem } else { Open-NtlikeDisk -Source $NtlItem }
    }
    $NtlFile = Resolve-NtlikeSource -Number $NtlItem.Number -Path $NtlItem.Image
    if ($NtlItem.Kind -eq 'VirtualDisk') {
        $NtlGeneralized = Test-NtlikeGeneralized -Root $NtlFile
        if ($null -eq $NtlGeneralized) { Write-NtlikeNotice 'L''état de sysprep est illisible : ce Windows n''est peut-être pas généralisé.' }
        elseif (-not $NtlGeneralized) { Write-NtlikeNotice 'Ce Windows n''est pas généralisé par sysprep : ses copies auront le même nom et les mêmes identifiants.' }
        continue
    }
    if (-not (Test-Path -LiteralPath $NtlFile -PathType Leaf)) { throw ('Source introuvable : ' + $NtlFile) }
    $NtlWim = [Ntlike.WimFormat.WimContainer]::Read($NtlFile)
    if ([string]$NtlWim.Id -ne $NtlItem.Id -or $NtlWim.ImageCount -ne $NtlItem.Count) { throw ('L''image a changé depuis sa lecture : ' + $NtlFile) }
    Write-Host ('{0} : {1} édition(s), compression {2}.' -f $NtlFile, $NtlWim.ImageCount, $NtlWim.Compression)
}
