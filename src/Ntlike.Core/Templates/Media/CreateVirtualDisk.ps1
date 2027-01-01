# --- Disque virtuel amorçable (UEFI/GPT), sans Hyper-V : diskpart, DISM, bcdboot ---
# Le disque est construit sous un nom provisoire, puis prend son nom définitif une fois complet.

function Invoke-NtlikeDiskpart {
    param([Parameter(Mandatory = $true)][string[]]$Lines)
    $file = Join-Path $env:TEMP ('ntlike-' + [guid]::NewGuid().ToString('N') + '.txt')
    [System.IO.File]::WriteAllLines($file, $Lines, [System.Text.Encoding]::ASCII)
    try {
        $code = Invoke-NtlikeProcess -FilePath 'diskpart.exe' -Arguments ('/s ' + (ConvertTo-NtlikeArgument $file))
        if ($code -ne 0) { throw "diskpart a échoué (code $code)." }
    }
    finally { Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue }
}

function Get-NtlikeFreeLetter {
    param([Parameter(Mandatory = $true)][int]$Count)
    $used = @([System.IO.DriveInfo]::GetDrives() | ForEach-Object { $_.Name.Substring(0, 1).ToUpperInvariant() })
    $used += @(Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue | ForEach-Object { $_.Name.ToUpperInvariant() })
    $free = @(90..68 | ForEach-Object { [string][char]$_ } | Where-Object { $used -notcontains $_ })
    if ($free.Count -lt $Count) { throw "Il faut $Count lettres de lecteur libres." }
    return $free[0..($Count - 1)]
}

function New-NtlikeDiskFile {
    # diskpart lit son script dans la page de codes du système : un chemin accentué passe par un dossier ASCII.
    param([Parameter(Mandatory = $true)][string]$Path, [Parameter(Mandatory = $true)][int]$SizeMb, [bool]$Fixed)
    $type = 'expandable'
    if ($Fixed) { $type = 'fixed' }
    $file = $Path
    if ($Path -match '[^\x20-\x7e]') {
        $file = Join-Path $env:SystemRoot ('Temp\ntlike-' + [guid]::NewGuid().ToString('N') + [System.IO.Path]::GetExtension($Path))
    }
    Invoke-NtlikeDiskpart -Lines @(('create vdisk file="{0}" maximum={1} type={2}' -f $file, $SizeMb, $type))
    if ($file -ne $Path) { Move-Item -LiteralPath $file -Destination $Path -Force }
}

function Mount-NtlikeDisk {
    # Attache le disque et rend son numéro, après avoir vérifié que c'est bien ce disque virtuel, vide.
    param([Parameter(Mandatory = $true)][string]$Path)
    Mount-DiskImage -ImagePath $Path -Access ReadWrite -NoDriveLetter -ErrorAction Stop | Out-Null
    for ($try = 0; $try -lt 40; $try++) {
        $disk = Get-DiskImage -ImagePath $Path -ErrorAction Stop | Get-Disk -ErrorAction SilentlyContinue
        if ($disk) { break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $disk) { throw "Le disque virtuel n'apparaît pas dans Windows : $Path" }
    if ($disk.PartitionStyle -ne 'RAW' -or $disk.BusType -ne 'File Backed Virtual') { throw "Le disque $($disk.Number) n'est pas le disque virtuel vide attendu." }
    return [int]$disk.Number
}

$NtlDirectory = Split-Path -Parent $NtlDiskPath
[System.IO.Directory]::CreateDirectory($NtlDirectory) | Out-Null
if (Test-Path -LiteralPath $NtlDiskPath) {
    try { [System.IO.File]::Open($NtlDiskPath, 'Open', 'ReadWrite', 'None').Dispose() }
    catch { throw ('Le disque {0} est utilisé : arrêtez la machine virtuelle ou détachez-le. {1}' -f $NtlDiskPath, $_.Exception.Message) }
}

if ($NtlRecoverySizeFile -and (Test-Path -LiteralPath $NtlRecoverySizeFile -PathType Leaf)) {
    # WinRE traité pendant cette construction : la partition ne descend pas sous ce qu'il demande.
    $NtlRecoveryMb = [math]::Max($NtlRecoveryMb, [int][System.IO.File]::ReadAllText($NtlRecoverySizeFile))
    Write-Host ('Partition de récupération : ' + $NtlRecoveryMb + ' Mo')
}

New-NtlikeDiskFile -Path $NtlWorkPath -SizeMb $NtlSizeMb -Fixed $NtlFixed
$NtlNumber = Mount-NtlikeDisk -Path $NtlWorkPath
$NtlLetters = @(Get-NtlikeFreeLetter -Count 3)
$NtlSystem = $NtlLetters[0] + ':'
$NtlWindows = $NtlLetters[1] + ':'
$NtlRecovery = $NtlLetters[2] + ':'

Invoke-NtlikeDiskpart -Lines @("select disk $NtlNumber", 'attributes disk clear readonly noerr', 'online disk noerr', 'convert gpt')
$NtlLines = @("select disk $NtlNumber")
if (Get-Partition -DiskNumber $NtlNumber -ErrorAction SilentlyContinue) {
    # Hors de WinPE, la conversion ajoute une partition réservée en tête : elle vient après la partition EFI.
    $NtlLines += @('select partition 1', 'delete partition override')
}
$NtlLines += @(
    'create partition efi size=260',
    'format quick fs=fat32 label="System"',
    ('assign letter={0}' -f $NtlLetters[0]),
    'create partition msr size=16',
    'create partition primary'
)
if ($NtlRecoveryMb -gt 0) { $NtlLines += "shrink minimum=$NtlRecoveryMb" }
$NtlLines += @('format quick fs=ntfs label="Windows"', ('assign letter={0}' -f $NtlLetters[1]))
if ($NtlRecoveryMb -gt 0) {
    $NtlLines += @(
        'create partition primary',
        'format quick fs=ntfs label="Recovery"',
        ('assign letter={0}' -f $NtlLetters[2]),
        'set id="de94bba4-06d1-4d40-a16a-bfd50179d6ac"',
        'gpt attributes=0x8000000000000001'
    )
}
Invoke-NtlikeDiskpart -Lines $NtlLines

$NtlArguments = '/Apply-Image /ImageFile:{0} /Index:{1} /ApplyDir:{2}\ /English /LogPath:{3}' -f (ConvertTo-NtlikeArgument $NtlImage), $NtlIndex, $NtlWindows, (ConvertTo-NtlikeArgument $NtlLog)
if ($NtlSwmPattern) { $NtlArguments += ' /SWMFile:' + (ConvertTo-NtlikeArgument $NtlSwmPattern) }
$NtlCode = Invoke-NtlikeProcess -FilePath $NtlDism -Arguments $NtlArguments
if ($NtlCode -ne 0) { throw "DISM n'a pas appliqué l'image (code $NtlCode, journal $NtlLog)." }

if ($NtlAnswerFile) {
    $NtlPanther = Join-Path $NtlWindows 'Windows\Panther'
    [System.IO.Directory]::CreateDirectory($NtlPanther) | Out-Null
    Copy-Item -LiteralPath $NtlAnswerFile -Destination (Join-Path $NtlPanther 'unattend.xml') -Force
}

$NtlCode = Invoke-NtlikeProcess -FilePath 'bcdboot.exe' -Arguments "$NtlWindows\Windows /s $NtlSystem /f UEFI"
if ($NtlCode -ne 0) { throw "bcdboot a échoué (code $NtlCode)." }

if ($NtlRecoveryMb -gt 0) {
    $NtlWinre = Join-Path $NtlWindows 'Windows\System32\Recovery\Winre.wim'
    if (-not (Test-Path -LiteralPath $NtlWinre)) {
        Write-Warning 'Winre.wim est absent de l''image : partition de récupération laissée vide.'
    }
    else {
        $NtlTarget = Join-Path $NtlRecovery 'Recovery\WindowsRE'
        [System.IO.Directory]::CreateDirectory($NtlTarget) | Out-Null
        Copy-Item -LiteralPath $NtlWinre -Destination (Join-Path $NtlTarget 'Winre.wim') -Force
        $NtlCode = Invoke-NtlikeProcess -FilePath 'reagentc.exe' -Arguments "/setreimage /path $NtlTarget /target $NtlWindows\Windows"
        if ($NtlCode -ne 0) { Write-Warning "Windows RE n'est pas configuré (reagentc, code $NtlCode)." }
    }
}

Dismount-DiskImage -ImagePath $NtlWorkPath -ErrorAction Stop | Out-Null
if ([System.IO.File]::Exists($NtlDiskPath)) {
    # D'un seul geste : Move-Item -Force efface l'ancien disque avant de déplacer le nouveau.
    try { [System.IO.File]::Replace($NtlWorkPath, $NtlDiskPath, [System.Management.Automation.Language.NullString]::Value, $true) }
    catch { Write-Host ('Remplacement direct impossible : {0}' -f $_.Exception.GetBaseException().Message) }
}
if ([System.IO.File]::Exists($NtlWorkPath)) { Move-Item -LiteralPath $NtlWorkPath -Destination $NtlDiskPath -Force }
Write-Host ('Disque virtuel créé : {0} ({1:N2} Go).' -f $NtlDiskPath, ((Get-Item -LiteralPath $NtlDiskPath).Length / 1GB))
