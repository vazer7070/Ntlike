# Attache un disque virtuel et cherche son Windows, ou le détache ($NtlAttach). $NtlDisk : ce disque.
# $NtlCopy : disque enfant créé pour lire ; il reçoit ce que Windows écrit en montant un volume, $NtlDisk reste intact.
# $NtlLetter : lettre à reprendre, vide sinon.
$NtlDisk = [System.IO.Path]::GetFullPath($NtlDisk)
if ($NtlCopy) { $NtlCopy = [System.IO.Path]::GetFullPath($NtlCopy) }
$file = $(if ($NtlCopy) { $NtlCopy } else { $NtlDisk })

function Dismount-NtlDisk {
    # Une lettre donnée par NTLike disparaît avec le disque.
    if ((Test-Path -LiteralPath $file -PathType Leaf) -and (Get-DiskImage -ImagePath $file).Attached) { $null = Dismount-DiskImage -ImagePath $file }
    if ($NtlCopy) { Remove-Item -LiteralPath $NtlCopy -Force -ErrorAction SilentlyContinue }
}

function Get-NtlLetter {
    # Une partition sans lettre rend le caractère nul.
    param($Partition)
    $letter = [string]$Partition.DriveLetter
    if ($letter -and [int][char]$letter[0] -ne 0) { return $letter }
}

function New-NtlChildDisk {
    # CreateVirtualDisk accepte tous les chemins, sans Hyper-V ; diskpart lit son script dans la page de codes du système.
    param([string]$Path, [string]$Parent)
    if (-not ('Ntlike.Installed.ChildDisk' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
namespace Ntlike.Installed {
    public static class ChildDisk {
        [StructLayout(LayoutKind.Sequential)]
        private struct StorageType { public int Device; public Guid Vendor; }
        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern int CreateVirtualDisk(ref StorageType type, string path, int access, IntPtr security, int flags, int providerFlags, IntPtr parameters, IntPtr overlapped, out IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        public static void Create(string path, string parent) {
            // CREATE_VIRTUAL_DISK_PARAMETERS, version 2 : tout à zéro, sauf ParentPath. Le format vient de l'extension.
            const int size = 256;
            IntPtr parameters = Marshal.AllocHGlobal(size);
            IntPtr text = Marshal.StringToHGlobalUni(parent);
            try {
                for (int i = 0; i < size; i++) { Marshal.WriteByte(parameters, i, 0); }
                Marshal.WriteInt32(parameters, 0, 2);
                Marshal.WriteIntPtr(parameters, IntPtr.Size == 8 ? 48 : 44, text);
                StorageType type = new StorageType();
                IntPtr handle;
                int error = CreateVirtualDisk(ref type, path, 0, IntPtr.Zero, 0, 0, parameters, IntPtr.Zero, out handle);
                if (error != 0) { throw new Win32Exception(error); }
                CloseHandle(handle);
            }
            finally { Marshal.FreeHGlobal(text); Marshal.FreeHGlobal(parameters); }
        }
    }
}
'@
    }
    [Ntlike.Installed.ChildDisk]::Create($Path, $Parent)
}

function Get-NtlChildren {
    # Points de contrôle (« nom_GUID.avhdx ») et disques enfants à côté : modifier leur parent les rend inutilisables.
    $name = [System.IO.Path]::GetFileName($NtlDisk)
    $base = [System.IO.Path]::GetFileNameWithoutExtension($NtlDisk)
    foreach ($item in @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetDirectoryName($NtlDisk)) -File | Where-Object { $_.Extension -match '^\.a?vhdx?$' -and $_.Name -ne $name })) {
        if ($item.Name.StartsWith($base + '_', [StringComparison]::OrdinalIgnoreCase) -and $item.Extension -like '.a*') { $item.Name; continue }
        # Le nom du parent est écrit en UTF-16 au début du fichier.
        try {
            $stream = New-Object System.IO.FileStream($item.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]'ReadWrite, Delete')
            try {
                $bytes = New-Object byte[] ([int][Math]::Min([long]$stream.Length, 4MB))
                $read = $stream.Read($bytes, 0, $bytes.Length)
            }
            finally { $stream.Dispose() }
        }
        catch { continue }
        foreach ($text in @([System.Text.Encoding]::Unicode.GetString($bytes, 0, $read), [System.Text.Encoding]::BigEndianUnicode.GetString($bytes, 0, $read))) {
            if ($text.IndexOf($name, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $item.Name; break }
        }
    }
}

if (-not $NtlAttach) {
    Dismount-NtlDisk
    Write-NtlResult @{ attached = $false }
    return
}
if (-not (Test-Path -LiteralPath $NtlDisk -PathType Leaf)) { throw ('Disque introuvable : ' + $NtlDisk) }
$here = -not (Get-DiskImage -ImagePath $NtlDisk).Attached
# Un disque que l'utilisateur a lui-même attaché sert tel quel.
if (-not $here) { $file = $NtlDisk; $NtlCopy = $null }
try {
    if ($here) {
        if ($NtlCopy) {
            # Restes d'un NTLike arrêté ; un disque encore attaché ne se supprime pas.
            Get-ChildItem -Path (Join-Path ([System.IO.Path]::GetDirectoryName($NtlCopy)) 'lecture-*') -File | Where-Object { $_.LastWriteTime -lt (Get-Date).AddHours(-1) } | Remove-Item -Force -ErrorAction SilentlyContinue
            New-NtlChildDisk -Path $NtlCopy -Parent $NtlDisk
        }
        $null = Mount-DiskImage -ImagePath $file -Access ReadWrite -NoDriveLetter
    }
    $number = $null
    for ($try = 0; $try -lt 40 -and $null -eq $number; $try++) {
        $number = (Get-DiskImage -ImagePath $file).Number
        if ($null -eq $number) { Start-Sleep -Milliseconds 250 }
    }
    if ($here) {
        $disk = Get-Disk -Number $number
        if ($disk.IsOffline) { Set-Disk -Number $number -IsOffline $false }
        if ((Get-Disk -Number $number).IsReadOnly) { Set-Disk -Number $number -IsReadOnly $false }
    }
    $root = $null
    # Partitions, volumes et lettres paraissent un instant après le disque.
    for ($try = 0; $try -lt 20 -and -not $root; $try++) {
        if ($try -gt 0) { Start-Sleep -Milliseconds 500 }
        foreach ($partition in @(Get-Partition -DiskNumber $number -ErrorAction SilentlyContinue | Sort-Object -Property Size -Descending)) {
            $volume = $partition | Get-Volume -ErrorAction SilentlyContinue
            if (-not $volume -or [string]$volume.FileSystem -notin @('NTFS', 'ReFS')) { continue }
            # Chemin \\?\Volume{...}\ : lisible sans lettre.
            if (-not [System.IO.File]::Exists([string]$volume.Path + 'Windows\System32\config\SOFTWARE')) { continue }
            $letter = Get-NtlLetter $partition
            if ($NtlLetter -and $letter -ne $NtlLetter) {
                if ($letter) { $partition | Set-Partition -NewDriveLetter $NtlLetter }
                else { $null = $partition | Add-PartitionAccessPath -AccessPath ($NtlLetter + ':\') }
                $letter = $NtlLetter
            }
            elseif (-not $letter) {
                $null = $partition | Add-PartitionAccessPath -AssignDriveLetter
                for ($wait = 0; $wait -lt 20 -and -not $letter; $wait++) {
                    if ($wait -gt 0) { Start-Sleep -Milliseconds 500 }
                    $letter = Get-NtlLetter (Get-Partition -DiskNumber $number -PartitionNumber $partition.PartitionNumber)
                }
                if (-not $letter) { throw 'Disque sans lettre de lecteur.' }
            }
            $root = $letter + ':\'
            break
        }
    }
    if (-not $root) { throw 'Pas de Windows sur ce disque.' }
    Write-NtlResult @{ root = $root; attached = $here; children = @(Get-NtlChildren) }
}
catch {
    if ($here) { Dismount-NtlDisk }
    throw
}
