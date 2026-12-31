# Fonctions communes aux retraits de l'image montée (Windows PowerShell 5.1).

# Registre hors ligne : clés sous HKLM\NTLIKE_*, dont beaucoup appartiennent à TrustedInstaller ou à SYSTEM. Elles sont
# ouvertes avec REG_OPTION_BACKUP_RESTORE et les privilèges de sauvegarde et de restauration (processus élevé requis).
if (-not ('Ntlike.Offline.Registry' -as [type])) {
    Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Ntlike.Offline
{
    public static class Registry
    {
        private const int KeyRead = 0x20019;
        private const uint BackupRestore = 4;
        private static readonly IntPtr LocalMachine = new IntPtr(unchecked((int)0x80000002));
        private static readonly IntPtr Users = new IntPtr(unchecked((int)0x80000003));
        private static bool ready;

        // Vrai seulement pour un Windows en service : les clés sont alors celles de HKLM, ou de HKU avec « HKU\ ».
        public static bool Online;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public long Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string systemName, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges, ref TokenPrivileges newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegOpenKeyEx(IntPtr key, string subKey, int options, int desired, out IntPtr result);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegCreateKeyEx(IntPtr key, string subKey, int reserved, string keyClass, uint options, int desired, IntPtr securityAttributes, out IntPtr result, out int disposition);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegEnumKeyEx(IntPtr key, int index, StringBuilder name, ref int nameLength, IntPtr reserved, IntPtr keyClass, IntPtr classLength, IntPtr lastWriteTime);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegEnumValue(IntPtr key, int index, StringBuilder name, ref int nameLength, IntPtr reserved, IntPtr type, IntPtr data, IntPtr dataLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegQueryValueEx(IntPtr key, string valueName, IntPtr reserved, out int type, byte[] data, ref int dataLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegSetValueEx(IntPtr key, string valueName, int reserved, int type, byte[] data, int dataLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegDeleteValue(IntPtr key, string valueName);

        [DllImport("advapi32.dll")]
        private static extern int RegCloseKey(IntPtr key);

        [DllImport("ntdll.dll")]
        private static extern int NtDeleteKey(IntPtr key);

        public static bool Exists(string key)
        {
            IntPtr handle = Open(key, false);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            RegCloseKey(handle);
            return true;
        }

        public static string[] SubKeys(string key)
        {
            return Enumerate(key, false);
        }

        public static string[] ValueNames(string key)
        {
            return Enumerate(key, true);
        }

        public static object Read(string key, string name)
        {
            int type;
            byte[] data = ReadBytes(key, name, out type);
            if (data == null)
            {
                return null;
            }

            switch (type)
            {
                case 1:
                case 2:
                    return Encoding.Unicode.GetString(data).TrimEnd('\0');
                case 4:
                    return data.Length < 4 ? (object)data : BitConverter.ToInt32(data, 0);
                case 7:
                    return Encoding.Unicode.GetString(data).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                default:
                    return data;
            }
        }

        // Donnée telle que Windows la garde, et son type ; null si la valeur est absente.
        public static byte[] ReadBytes(string key, string name, out int type)
        {
            type = 0;
            IntPtr handle = Open(key, false);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                int length = 0;
                int status = RegQueryValueEx(handle, name, IntPtr.Zero, out type, null, ref length);
                if (status == 2)
                {
                    return null;
                }

                Check(status, key);
                byte[] data = new byte[length];
                Check(RegQueryValueEx(handle, name, IntPtr.Zero, out type, data, ref length), key);
                Array.Resize(ref data, length);
                return data;
            }
            finally
            {
                RegCloseKey(handle);
            }
        }

        public static void CreateKey(string key)
        {
            RegCloseKey(Open(key, true));
        }

        public static void Write(string key, string name, object value)
        {
            int type;
            byte[] data;
            if (value is int)
            {
                type = 4;
                data = BitConverter.GetBytes((int)value);
            }
            else if (value is string[])
            {
                type = 7;
                data = Encoding.Unicode.GetBytes(String.Join("\0", (string[])value) + "\0\0");
            }
            else
            {
                type = 1;
                data = Encoding.Unicode.GetBytes((string)value + "\0");
            }

            WriteBytes(key, name, type, data);
        }

        public static void WriteBytes(string key, string name, int type, byte[] data)
        {
            IntPtr handle = Open(key, true);
            try
            {
                Check(RegSetValueEx(handle, name, 0, type, data, data.Length), key);
            }
            finally
            {
                RegCloseKey(handle);
            }
        }

        public static bool DeleteValue(string key, string name)
        {
            IntPtr handle = Open(key, false);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                int status = RegDeleteValue(handle, name);
                if (status != 0 && status != 2)
                {
                    Check(status, key);
                }

                return status == 0;
            }
            finally
            {
                RegCloseKey(handle);
            }
        }

        public static bool DeleteKey(string key)
        {
            IntPtr handle = Open(key, false);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                foreach (string name in Enumerate(key, false))
                {
                    DeleteKey(key + "\\" + name);
                }

                int status = NtDeleteKey(handle);
                if (status != 0)
                {
                    throw new InvalidOperationException(String.Format("{0} : NTSTATUS 0x{1:X8}", key, status));
                }

                return true;
            }
            finally
            {
                RegCloseKey(handle);
            }
        }

        private static string[] Enumerate(string key, bool values)
        {
            List<string> names = new List<string>();
            IntPtr handle = Open(key, false);
            if (handle == IntPtr.Zero)
            {
                return names.ToArray();
            }

            try
            {
                StringBuilder buffer = new StringBuilder(16384);
                for (int index = 0; ; index++)
                {
                    buffer.Length = 0;
                    int length = buffer.Capacity;
                    int status = values
                        ? RegEnumValue(handle, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)
                        : RegEnumKeyEx(handle, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (status == 259)
                    {
                        break;
                    }

                    Check(status, key);
                    names.Add(buffer.ToString());
                }
            }
            finally
            {
                RegCloseKey(handle);
            }

            return names.ToArray();
        }

        private static IntPtr Open(string key, bool create)
        {
            if (key == null || (!Online && !key.StartsWith("NTLIKE_", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("Clé hors des ruches de l'image : " + key);
            }

            IntPtr root = LocalMachine;
            if (key.StartsWith("HKU\\", StringComparison.OrdinalIgnoreCase))
            {
                root = Users;
                key = key.Substring(4);
            }

            EnablePrivileges();
            if (!create)
            {
                IntPtr probe;
                int status = RegOpenKeyEx(root, key, 0, KeyRead, out probe);
                if (status == 2)
                {
                    return IntPtr.Zero;
                }

                if (status == 0)
                {
                    RegCloseKey(probe);
                }
            }

            IntPtr handle;
            int disposition;
            Check(RegCreateKeyEx(root, key, 0, null, BackupRestore, 0, IntPtr.Zero, out handle, out disposition), key);
            return handle;
        }

        internal static void EnablePrivileges()
        {
            if (!ready)
            {
                EnablePrivilege("SeBackupPrivilege");
                EnablePrivilege("SeRestorePrivilege");
                ready = true;
            }
        }

        private static void EnablePrivilege(string privilege)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), 0x28, out token))
            {
                Check(Marshal.GetLastWin32Error(), "OpenProcessToken");
            }

            try
            {
                TokenPrivileges state = new TokenPrivileges();
                state.PrivilegeCount = 1;
                state.Attributes = 2;
                if (!LookupPrivilegeValue(null, privilege, out state.Luid))
                {
                    Check(Marshal.GetLastWin32Error(), privilege);
                }

                AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
                Check(Marshal.GetLastWin32Error(), privilege);
            }
            finally
            {
                CloseHandle(token);
            }
        }

        private static void Check(int status, string what)
        {
            if (status != 0)
            {
                throw new InvalidOperationException(String.Format("{0} : {1} (code {2})", what, new Win32Exception(status).Message, status));
            }
        }
    }

    // Suppression avec le privilège de restauration : les droits des fichiers ne sont ni consultés ni modifiés. Un fichier de
    // WinSxS partage les siens avec celui de System32 (lien physique) : en changer le propriétaire toucherait les deux.
    public static class Files
    {
        private const uint DeleteAccess = 0x00010000;
        private const uint WriteAttributes = 0x00000100;
        private const uint ShareAll = 7;
        private const uint OpenExisting = 3;
        private const uint BackupSemantics = 0x02000000;
        private const uint OpenReparsePoint = 0x00200000;
        private const uint ReadOnly = 0x1;
        private const uint Normal = 0x80;
        private const uint Directory = 0x10;
        private const uint ReparsePoint = 0x400;
        // Étiquettes qui désignent un autre emplacement (jonction, lien symbolique), à la différence de celle des images montées.
        private const uint NameSurrogate = 0x20000000;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public uint Attributes;
            public long CreationTime;
            public long LastAccessTime;
            public long LastWriteTime;
            public uint SizeHigh;
            public uint SizeLow;
            public uint ReparseTag;
            public uint Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string ShortName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            public long CreationTime;
            public long LastAccessTime;
            public long LastWriteTime;
            public long ChangeTime;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(IntPtr handle, int infoClass, ref byte info, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(IntPtr handle, int infoClass, ref BasicInfo info, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindFirstFileW(string name, out FindData data);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool FindNextFileW(IntPtr handle, out FindData data);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FindClose(IntPtr handle);

        // Fichier, lien ou dossier avec son contenu ; un lien est supprimé sans toucher à sa cible.
        public static void Delete(string path)
        {
            Registry.EnablePrivileges();
            string full = Full(path);
            foreach (FindData item in Find(full))
            {
                Delete(full, item);
            }
        }

        // Jonction ou lien symbolique.
        public static bool IsLink(string path)
        {
            foreach (FindData item in Find(Full(path)))
            {
                return IsLink(item);
            }

            return false;
        }

        private static bool IsLink(FindData item)
        {
            return (item.Attributes & ReparsePoint) != 0 && (item.ReparseTag & NameSurrogate) != 0;
        }

        private static string Full(string path)
        {
            return path.StartsWith("\\\\", StringComparison.Ordinal) ? path : "\\\\?\\" + path;
        }

        private static void Delete(string path, FindData item)
        {
            if ((item.Attributes & Directory) != 0 && !IsLink(item))
            {
                foreach (FindData child in Find(path + "\\*"))
                {
                    if (child.Name != "." && child.Name != "..")
                    {
                        Delete(path + "\\" + child.Name, child);
                    }
                }
            }

            bool readOnly = (item.Attributes & ReadOnly) != 0;
            IntPtr handle = CreateFileW(path, readOnly ? DeleteAccess | WriteAttributes : DeleteAccess, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (handle == InvalidHandle)
            {
                Throw(path);
            }

            try
            {
                if (readOnly)
                {
                    BasicInfo info = new BasicInfo();
                    info.Attributes = Normal;
                    if (!SetFileInformationByHandle(handle, 0, ref info, Marshal.SizeOf(typeof(BasicInfo))))
                    {
                        Throw(path);
                    }
                }

                byte delete = 1;
                if (!SetFileInformationByHandle(handle, 4, ref delete, 1))
                {
                    Throw(path);
                }
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        private static List<FindData> Find(string path)
        {
            List<FindData> result = new List<FindData>();
            FindData data;
            IntPtr find = FindFirstFileW(path, out data);
            if (find == InvalidHandle)
            {
                Throw(path);
            }

            try
            {
                do
                {
                    result.Add(data);
                }
                while (FindNextFileW(find, out data));
            }
            finally
            {
                FindClose(find);
            }

            return result;
        }

        private static void Throw(string path)
        {
            int error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(String.Format("{0} : {1}", path, new Win32Exception(error).Message));
        }
    }
}
"@
}

function Write-NtlLine {
    param([string]$Text)
    [Console]::Out.WriteLine($Text)
}

# Ligne reprise en avertissement de l'étape par NTLike et par le script exporté.
function Write-NtlWarning {
    param([string]$Text)
    Write-NtlLine ('AVERTISSEMENT : ' + ($Text -replace '\s+', ' '))
}

# Ligne du rapport de construction : rien dans un script exporté.
$NtlSection = 'components'
function Write-NtlReport {
    param([string]$Status, [string]$Name, [string]$Detail)
    if (-not (Test-Path -LiteralPath 'Variable:NtlReport')) {
        return
    }
    $entry = @{ section = $NtlSection; status = $Status; name = $Name }
    if ($Detail) {
        $entry['detail'] = $Detail
    }
    Write-NtlLine ('##ntlike report ' + (ConvertTo-Json -InputObject $entry -Compress))
}

$script:NtlRemoved = 0

# Retire un élément ; un échec est signalé sans arrêter les autres.
function Invoke-NtlRemoval {
    param([string]$NtlLabel, [scriptblock]$NtlAction)
    try {
        & $NtlAction
        $script:NtlRemoved++
        Write-NtlLine ('Retiré : ' + $NtlLabel)
        Write-NtlReport -Status 'removed' -Name $NtlLabel
    }
    catch {
        Write-NtlWarning ($NtlLabel + ' : ' + $_.Exception.GetBaseException().Message)
        Write-NtlReport -Status 'refused' -Name $NtlLabel -Detail $_.Exception.GetBaseException().Message
    }
}

# Bilan : nombre d'éléments retirés et motifs sans effet.
function Write-NtlSummary {
    param([hashtable]$Set)
    if ($script:NtlRemoved -gt 1) {
        Write-NtlLine ([string]$script:NtlRemoved + ' éléments retirés.')
    }
    else {
        Write-NtlLine ([string]$script:NtlRemoved + ' élément retiré.')
    }
    foreach ($line in @(Get-NtlKept -Set $Set)) {
        Write-NtlLine $line
    }
    $unmatched = @($Set['Remove'] | Where-Object { -not $Set['Used'].ContainsKey($_) })
    if ($unmatched.Count -gt 0) {
        Write-NtlLine ('Motifs sans correspondance : ' + ($unmatched -join ', ') + '.')
        foreach ($pattern in $unmatched) {
            Write-NtlReport -Status 'notFound' -Name $pattern
        }
    }
}

# Jonction ou lien symbolique. L'attribut ReparsePoint ne suffit pas : les fichiers d'une image montée le portent aussi. PowerShell 4.0 n'a pas
# LinkType : sous Windows, l'étiquette du fichier répond.
function Test-NtlLink {
    param($Item)
    if (-not ($Item.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { return $false }
    if ($env:OS -eq 'Windows_NT') { return [Ntlike.Offline.Files]::IsLink($Item.FullName) }
    return @('Junction', 'SymbolicLink') -contains $Item.LinkType
}

# Clés « Services » de chaque ControlSet d'une ruche SYSTEM chargée.
function Get-NtlServiceRoots {
    param([string]$System)
    [Ntlike.Offline.Registry]::SubKeys($System) | Where-Object { $_ -match '^ControlSet\d{3}$' } | ForEach-Object { $System + '\' + $_ + '\Services' }
}

# Services des fonctions protégées et ceux dont ils dépendent, de proche en proche : nom, puis fonctions à qui il est nécessaire.
function Get-NtlNeededServices {
    param([string[]]$Roots, [object[]]$Protected)
    $needed = @{}
    $queue = New-Object System.Collections.Queue
    $names = @($Roots | ForEach-Object { [Ntlike.Offline.Registry]::SubKeys($_) } | Sort-Object -Unique)
    foreach ($entry in $Protected) {
        foreach ($name in $names) {
            if (@(Select-NtlPattern -Patterns @($entry['Pattern']) -Names @($name)).Count -gt 0) {
                $queue.Enqueue(@($entry['Purpose'], $name))
            }
        }
    }
    while ($queue.Count -gt 0) {
        $purpose, $name = $queue.Dequeue()
        if (@($needed[$name]) -contains $purpose) {
            continue
        }
        $needed[$name] = @($needed[$name] | Where-Object { $_ }) + $purpose
        foreach ($root in $Roots) {
            foreach ($other in @([Ntlike.Offline.Registry]::Read($root + '\' + $name, 'DependOnService'))) {
                if ($other) {
                    $queue.Enqueue(@($purpose, [string]$other))
                }
            }
        }
    }
    return $needed
}

# Fichiers d'un service, relatifs à la racine de l'image : son pilote, ou son programme et sa bibliothèque.
function Get-NtlServiceFiles {
    param([string]$Root, [string]$Name)
    $key = $Root + '\' + $Name
    $type = [Ntlike.Offline.Registry]::Read($key, 'Type')
    if ($null -eq $type) {
        return
    }
    $commands = @([string][Ntlike.Offline.Registry]::Read($key, 'ImagePath'))
    if ($type -band 11) {
        if (-not $commands[0]) {
            return 'Windows\System32\drivers\' + $Name + '.sys'
        }
    }
    else {
        $commands += [string][Ntlike.Offline.Registry]::Read($key, 'ServiceDll')
        $commands += [string][Ntlike.Offline.Registry]::Read($key + '\Parameters', 'ServiceDll')
    }
    foreach ($command in $commands) {
        $path = $command.Trim()
        if ($path -match '^"([^"]*)"') {
            $path = $Matches[1]
        }
        elseif ($path -match '^(.*?\.(exe|com|cmd|bat|dll|sys))(\s|$)') {
            $path = $Matches[1]
        }
        $path = $path -replace '^\\[\\?]\?\\', ''
        $path = $path -replace '^(%SystemRoot%|%windir%|\\SystemRoot)\\', 'Windows\'
        $path = $path -replace '^%(ProgramFiles|ProgramW6432)%\\', 'Program Files\'
        $path = $path -replace '^%CommonProgramFiles%\\', 'Program Files\Common Files\'
        $path = $path -replace '^%(ProgramFiles\(x86\))%\\', 'Program Files (x86)\'
        $path = $path -replace '^%(CommonProgramFiles\(x86\))%\\', 'Program Files (x86)\Common Files\'
        $path = $path -replace '^%(ProgramData|ALLUSERSPROFILE)%\\', 'ProgramData\'
        $path = ($path -replace '^([a-z]:|%SystemDrive%)', '').Trim('\')
        $path = $path -replace '^(Windows\\)?system32\\', 'Windows\System32\'
        if (-not $path -or $path -match '[%:]' -or @($path -split '\\') -contains '..') {
            continue
        }
        if ($path -notmatch '\\') {
            $path = 'Windows\System32\' + $path
        }
        $path
    }
}

# Supprime un fichier ou un dossier de l'image, sans suivre les liens ; $false s'il n'existe pas.
function Remove-NtlItem {
    param([string]$Path)
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if ($null -eq $item) {
        return $false
    }
    if ($env:OS -eq 'Windows_NT') {
        [Ntlike.Offline.Files]::Delete($item.FullName)
    }
    else {
        Clear-NtlItem -Item $item
    }
    return $true
}

function Clear-NtlItem {
    param($Item)
    if ($Item.PSIsContainer) {
        if (Test-NtlLink $Item) {
            [System.IO.Directory]::Delete($Item.FullName)
            return
        }
        foreach ($child in @(Get-ChildItem -LiteralPath $Item.FullName -Force)) {
            Clear-NtlItem -Item $child
        }
        $Item.Attributes = [System.IO.FileAttributes]::Directory
        [System.IO.Directory]::Delete($Item.FullName)
        return
    }
    if (-not (Test-NtlLink $Item) -and ($Item.Attributes -band [System.IO.FileAttributes]::ReadOnly)) {
        $Item.Attributes = [System.IO.FileAttributes]::Normal
    }
    [System.IO.File]::Delete($Item.FullName)
}
