# --- Création de l'ISO amorçable (oscdimg de l'ADK, sinon IMAPI2 de Windows) ---
# Variables : $NtlMedia (racine du support), $NtlIsoPath (ISO à créer), $NtlPartialIso (nom pendant la création),
# $NtlOscdimg (oscdimg.exe ou chaîne vide),
# $NtlLabel (étiquette oscdimg), $NtlImapiLabel (étiquette IMAPI2, 15 caractères), $NtlSplitImage (découpage demandé),
# $NtlCandidates (fichiers d'amorçage par ordre de préférence, avec les arguments d'oscdimg correspondants).

function New-NtlikeImapiIso {
    # ISO UDF 1.02 amorçable (BIOS et/ou UEFI) avec IMAPI2FS, sans ADK. Le flux de l'image est écrit par un
    # assistant C# (IStream -> fichier), PowerShell ne sachant pas copier un IStream COM.
    param(
        [Parameter(Mandatory = $true)][string]$MediaRoot,
        [Parameter(Mandatory = $true)][string]$IsoPath,
        [Parameter(Mandatory = $true)][string]$Label,
        [AllowEmptyString()][string]$BiosBootFile,
        [Parameter(Mandatory = $true)][string]$UefiBootFile
    )
    if (-not ('Ntlike.Media.IsoStreamWriter' -as [type])) {
        Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Ntlike.Media
{
    public static class IsoStreamWriter
    {
        // grfMode 0x1001 = STGM_CREATE | STGM_WRITE ; dwAttributes 0x80 = FILE_ATTRIBUTE_NORMAL.
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateStreamOnFileEx(string pszFile, uint grfMode, uint dwAttributes, bool fCreate, IStream pstmTemplate, out IStream ppstm);

        public static void Write(string path, ref object imageStream, int blockSize, int totalBlocks)
        {
            IStream source = imageStream as IStream;
            if (source == null)
            {
                throw new ArgumentException("IMAPI2: the result image stream is not an IStream.");
            }

            IStream destination;
            SHCreateStreamOnFileEx(path, 0x1001, 0x80, true, null, out destination);
            IntPtr counters = Marshal.AllocHGlobal(16);
            try
            {
                long total = (long)blockSize * totalBlocks;
                long chunk = (long)blockSize * 1024;
                long done = 0;
                long lastStep = -1;
                while (done < total)
                {
                    long count = Math.Min(chunk, total - done);
                    Marshal.WriteInt64(counters, 0, 0);
                    Marshal.WriteInt64(counters, 8, 0);
                    source.CopyTo(destination, count, counters, new IntPtr(counters.ToInt64() + 8));
                    long read = Marshal.ReadInt64(counters, 0);
                    long written = Marshal.ReadInt64(counters, 8);
                    long copied = written > 0 ? written : (read > 0 ? read : count);
                    done += copied;
                    long step = done * 10 / total;
                    if (step != lastStep)
                    {
                        Console.WriteLine("IMAPI2: " + (step * 10) + " %");
                        lastStep = step;
                    }
                }

                destination.Commit(0);
            }
            finally
            {
                Marshal.FreeHGlobal(counters);
                Marshal.ReleaseComObject(destination);
            }
        }
    }
}
'@
    }

    $streams = @()
    $fsi = $null
    $result = $null
    try {
        $entries = @()
        if ($BiosBootFile) { $entries += , @($BiosBootFile, 0) }
        $entries += , @($UefiBootFile, 0xEF)
        $bootOptions = @()
        foreach ($entry in $entries) {
            $stream = New-Object -ComObject ADODB.Stream
            $streams += $stream
            $stream.Open()
            $stream.Type = 1                       # adTypeBinary
            $stream.LoadFromFile((Get-NtlikeFullPath $entry[0]))
            $options = New-Object -ComObject IMAPI2FS.BootOptions
            $options.AssignBootImage($stream.psobject.BaseObject)
            $options.Manufacturer = 'Microsoft'
            $options.PlatformId = $entry[1]        # 0 = BIOS (x86), 0xEF = UEFI
            $options.Emulation = 0                 # sans émulation
            $bootOptions += $options.psobject.BaseObject
        }
        $fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
        $fsi.FileSystemsToCreate = 4               # UDF seul (comme oscdimg -u2)
        $fsi.UDFRevision = 0x102                   # UDF 1.02 (comme -udfver102)
        $fsi.FreeMediaBlocks = 0                   # pas de limite de taille (comme -m)
        $fsi.VolumeName = $Label                   # 15 caractères au plus
        $fsi.BootImageOptionsArray = $bootOptions
        Write-Host "IMAPI2 : analyse de $MediaRoot..."
        $fsi.Root.AddTree($MediaRoot, $false)      # contenu du dossier, sans le dossier lui-même
        $result = $fsi.CreateResultImage()
        $expected = [long]$result.BlockSize * [long]$result.TotalBlocks
        Write-Host ('IMAPI2 : écriture de {0:N0} octets dans {1}' -f $expected, $IsoPath)
        [Ntlike.Media.IsoStreamWriter]::Write($IsoPath, [ref]$result.ImageStream, $result.BlockSize, $result.TotalBlocks)
        $actual = (Get-Item -LiteralPath $IsoPath).Length
        if ($actual -ne $expected) { throw ('ISO incomplet : {0} octets écrits sur {1}.' -f $actual, $expected) }
    }
    finally {
        foreach ($stream in $streams) {
            try { $stream.Close() } catch { }
            try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($stream) } catch { }
        }
        if ($null -ne $result) { try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($result) } catch { } }
        if ($null -ne $fsi) { try { [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($fsi) } catch { } }
        [System.GC]::Collect()
        [System.GC]::WaitForPendingFinalizers()
    }
}

function Complete-NtlikeIso {
    # Donne son nom définitif à l'ISO terminé. S'il ne peut pas remplacer l'ancien, il est gardé sous un autre nom.
    param([Parameter(Mandatory = $true)][string]$Partial, [Parameter(Mandatory = $true)][string]$Target)
    if ([System.IO.File]::Exists($Target)) {
        try {
            # $true : ignorer les droits et attributs non recopiés (partage où le compte peut seulement modifier les fichiers).
            [System.IO.File]::Replace($Partial, $Target, [System.Management.Automation.Language.NullString]::Value, $true)
            return
        }
        catch { Write-Host ('Remplacement direct impossible : {0}' -f $_.Exception.GetBaseException().Message) }
    }
    try {
        [System.IO.File]::Delete($Target)
        [System.IO.File]::Move($Partial, $Target)
    }
    catch {
        $reason = $_.Exception.GetBaseException().Message
        $number = 2
        do {
            $kept = [System.IO.Path]::Combine((Split-Path -Parent $Target), ('{0} ({1}){2}' -f [System.IO.Path]::GetFileNameWithoutExtension($Target), $number, [System.IO.Path]::GetExtension($Target)))
            $number++
        } while (Test-Path -LiteralPath $kept)
        [System.IO.File]::Move($Partial, $kept)
        throw ('Impossible de remplacer {0} : {1} Le nouvel ISO est {2}' -f $Target, $reason, $kept)
    }
}

if (-not (Test-Path -LiteralPath $NtlMedia -PathType Container)) { throw "Dossier du support introuvable : $NtlMedia" }
$NtlMedia = Get-NtlikeFullPath $NtlMedia
$NtlIsoPath = Get-NtlikeFullPath $NtlIsoPath
if (Test-NtlikePathUnder -Path $NtlIsoPath -Root $NtlMedia) { throw "L'ISO de sortie serait dans le support lui-même." }
if ($NtlSourceIso -and [string]::Equals($NtlIsoPath, (Get-NtlikeFullPath $NtlSourceIso), [StringComparison]::OrdinalIgnoreCase)) {
    throw "L'ISO de sortie remplacerait l'ISO source."
}

# Fichiers d'amorçage : premier candidat complet (certificat 2023 si ses fichiers sont présents, voir l'étape précédente).
$NtlCandidate = Select-NtlikeBootCandidate -Candidates $NtlCandidates
if ($null -eq $NtlCandidate) {
    $NtlExpected = @($NtlCandidates | ForEach-Object { $_.UefiBootFile } | Select-Object -Unique) -join ', '
    throw "Aucune image d'amorçage UEFI dans le support (attendu : $NtlExpected)."
}
foreach ($NtlNote in @($NtlCandidate.Notes)) { if ($NtlNote) { Write-Warning $NtlNote } }
$NtlBiosText = 'non'
if ($NtlCandidate.BiosBootFile) { $NtlBiosText = $NtlCandidate.BiosBootFile }
Write-Host ('Amorçage UEFI : {0} (certificat {1}) ; amorçage BIOS : {2}.' -f $NtlCandidate.UefiBootFile, $NtlCandidate.Certificate, $NtlBiosText)

# Contrôles faits avant d'écrire l'ISO : ce qui empêcherait le remplacement final se voit tout de suite.
if (Test-Path -LiteralPath $NtlIsoPath -PathType Container) { throw "La destination de l'ISO est un dossier : $NtlIsoPath" }
$NtlPartialIso = Get-NtlikeFullPath $NtlPartialIso
if ([System.IO.File]::Exists($NtlPartialIso)) { [System.IO.File]::Delete($NtlPartialIso) }   # reste d'une création interrompue
$NtlPrevious = [System.IO.File]::Exists($NtlIsoPath)
if ($NtlPrevious) {
    try {
        ([System.IO.FileInfo]$NtlIsoPath).IsReadOnly = $false
        [System.IO.File]::Open($NtlIsoPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None).Dispose()
    }
    catch { throw ('Impossible de remplacer l''ISO existant {0} (ouvert ou monté ?) : {1}' -f $NtlIsoPath, $_.Exception.GetBaseException().Message) }
}

# Taille du support : limite FAT32 (4 Go par fichier) et espace libre du disque de destination.
$NtlFiles = @(Get-ChildItem -LiteralPath $NtlMedia -Recurse -File -Force -ErrorAction SilentlyContinue)
$NtlMediaBytes = [long](($NtlFiles | Measure-Object -Property Length -Sum).Sum)
foreach ($NtlFile in @($NtlFiles | Where-Object { $_.Length -gt 4294967295 })) {
    $NtlAdvice = 'activez le découpage de l''image (Output.SplitImage) pour une clé USB FAT32.'
    if ($NtlSplitImage) { $NtlAdvice = 'il ne pourra pas être copié sur une clé USB FAT32.' }
    Write-Warning ('{0} dépasse 4 Go ({1:N2} Go) : l''ISO reste valide (UDF), mais {2}' -f $NtlFile.FullName, ($NtlFile.Length / 1GB), $NtlAdvice)
}

$NtlIsoDirectory = Split-Path -Parent $NtlIsoPath
[System.IO.Directory]::CreateDirectory($NtlIsoDirectory) | Out-Null
if ($NtlIsoDirectory -match '^[A-Za-z]:') {
    try {
        $NtlDrive = New-Object System.IO.DriveInfo ($NtlIsoDirectory.Substring(0, 1))
        if ($NtlDrive.AvailableFreeSpace -lt $NtlMediaBytes) {
            $NtlAdvice = ''
            if ($NtlPrevious) { $NtlAdvice = ' L''ancien ISO est gardé jusqu''à la fin : supprimez-le pour libérer sa place.' }
            Write-Warning ('Espace libre probablement insuffisant sur {0} : {1:N2} Go libres pour un support de {2:N2} Go.{3}' -f $NtlDrive.Name, ($NtlDrive.AvailableFreeSpace / 1GB), ($NtlMediaBytes / 1GB), $NtlAdvice)
        }
    }
    catch { }
}

$NtlUseOscdimg = $false
if ($NtlOscdimg) {
    if (Test-Path -LiteralPath $NtlOscdimg -PathType Leaf) { $NtlUseOscdimg = $true }
    else { Write-Warning "oscdimg.exe introuvable ($NtlOscdimg) : l'ISO est créé avec IMAPI2 (Windows)." }
}

# Écrire sur le même volume que la destination. L'ancienne ISO reste disponible pendant la construction.
try {
    if ($NtlUseOscdimg) {
        $NtlArguments = $NtlCandidate.Arguments + ' ' + (ConvertTo-NtlikeArgument $NtlPartialIso)
        Write-Host ('> "{0}" {1}' -f $NtlOscdimg, $NtlArguments)
        $NtlCode = Invoke-NtlikeProcess -FilePath $NtlOscdimg -Arguments $NtlArguments
        if ($NtlCode -ne 0) { throw "oscdimg a échoué (code $NtlCode)." }
    }
    else {
        New-NtlikeImapiIso -MediaRoot $NtlMedia -IsoPath $NtlPartialIso -Label $NtlImapiLabel -BiosBootFile ([string]$NtlCandidate.BiosBootFile) -UefiBootFile $NtlCandidate.UefiBootFile
    }

    if (-not (Test-Path -LiteralPath $NtlPartialIso -PathType Leaf)) { throw "L'ISO n'a pas été créé : $NtlIsoPath" }
    $NtlIsoBytes = (Get-Item -LiteralPath $NtlPartialIso -ErrorAction Stop).Length
    if ($NtlIsoBytes -le 0) { throw "L'ISO créé est vide : $NtlIsoPath" }
    Complete-NtlikeIso -Partial $NtlPartialIso -Target $NtlIsoPath
}
finally {
    if (Test-Path -LiteralPath $NtlPartialIso -PathType Leaf) { Remove-Item -LiteralPath $NtlPartialIso -Force -ErrorAction SilentlyContinue }
}

Write-Host ('ISO créé : {0} ({1:N2} Go).' -f $NtlIsoPath, ($NtlIsoBytes / 1GB))
