# NTLike : démasquage des paquets CBS de l'image montée (Visibility=1, suppression des sous-clés Owners).
# Les clés CBS appartiennent à TrustedInstaller : elles sont ouvertes avec REG_OPTION_BACKUP_RESTORE après activation
# de SeBackupPrivilege et SeRestorePrivilege (processus élevé requis). La ruche SOFTWARE de l'image est chargée par l'étape.
$ErrorActionPreference = 'Stop'
$packagesKey = {{PackagesKey}}

if (-not ('Ntlike.Registry.CbsPackageUnhider' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Ntlike.Registry
{
    public sealed class CbsUnhideResult
    {
        public int Packages;
        public int VisibilityChanged;
        public int OwnersRemoved;
        public List<string> Failures = new List<string>();
    }

    public static class CbsPackageUnhider
    {
        private const int ErrorSuccess = 0;
        private const int ErrorFileNotFound = 2;
        private const int ErrorNoMoreItems = 259;
        private const int ErrorNotAllAssigned = 1300;
        private const uint RegOptionBackupRestore = 4;
        private const int KeyRead = 0x20019;
        private const int RegDword = 4;
        private const uint TokenAdjustPrivileges = 0x20;
        private const uint TokenQuery = 0x8;
        private const uint SePrivilegeEnabled = 0x2;
        private static readonly IntPtr HkeyLocalMachine = new IntPtr(unchecked((int)0x80000002));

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
        private static extern int RegQueryValueEx(IntPtr key, string valueName, IntPtr reserved, out int type, byte[] data, ref int dataLength);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegSetValueEx(IntPtr key, string valueName, int reserved, int type, byte[] data, int dataLength);

        [DllImport("advapi32.dll")]
        private static extern int RegCloseKey(IntPtr key);

        [DllImport("ntdll.dll")]
        private static extern int NtDeleteKey(IntPtr key);

        public static CbsUnhideResult Unhide(string packagesSubKey)
        {
            EnablePrivilege("SeBackupPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            IntPtr packages = OpenExisting(HkeyLocalMachine, packagesSubKey);
            if (packages == IntPtr.Zero)
            {
                throw new InvalidOperationException("Clé introuvable : HKLM\\" + packagesSubKey);
            }

            CbsUnhideResult result = new CbsUnhideResult();
            try
            {
                foreach (string name in EnumerateSubKeys(packages))
                {
                    result.Packages++;
                    try
                    {
                        ProcessPackage(packages, name, result);
                    }
                    catch (Exception ex)
                    {
                        result.Failures.Add(name + " : " + ex.Message);
                    }
                }
            }
            finally
            {
                RegCloseKey(packages);
            }

            return result;
        }

        private static void ProcessPackage(IntPtr packages, string name, CbsUnhideResult result)
        {
            IntPtr package = OpenExisting(packages, name);
            if (package == IntPtr.Zero)
            {
                return;
            }

            try
            {
                int? visibility = ReadDword(package, "Visibility");
                if (!visibility.HasValue || visibility.Value != 1)
                {
                    byte[] one = BitConverter.GetBytes(1);
                    Check(RegSetValueEx(package, "Visibility", 0, RegDword, one, one.Length), "RegSetValueEx Visibility");
                    result.VisibilityChanged++;
                }

                IntPtr owners = OpenExisting(package, "Owners");
                if (owners != IntPtr.Zero)
                {
                    try
                    {
                        DeleteTree(owners);
                    }
                    finally
                    {
                        RegCloseKey(owners);
                    }

                    result.OwnersRemoved++;
                }
            }
            finally
            {
                RegCloseKey(package);
            }
        }

        private static int? ReadDword(IntPtr key, string name)
        {
            byte[] data = new byte[4];
            int length = data.Length;
            int type;
            int status = RegQueryValueEx(key, name, IntPtr.Zero, out type, data, ref length);
            if (status != ErrorSuccess || type != RegDword || length != 4)
            {
                return null;
            }

            return BitConverter.ToInt32(data, 0);
        }

        private static void DeleteTree(IntPtr key)
        {
            foreach (string child in EnumerateSubKeys(key))
            {
                IntPtr handle = OpenExisting(key, child);
                if (handle == IntPtr.Zero)
                {
                    continue;
                }

                try
                {
                    DeleteTree(handle);
                }
                finally
                {
                    RegCloseKey(handle);
                }
            }

            int status = NtDeleteKey(key);
            if (status != 0)
            {
                throw new InvalidOperationException(String.Format("NtDeleteKey : NTSTATUS 0x{0:X8}", status));
            }
        }

        private static List<string> EnumerateSubKeys(IntPtr key)
        {
            List<string> names = new List<string>();
            StringBuilder buffer = new StringBuilder(256);
            for (int index = 0; ; index++)
            {
                buffer.Length = 0;
                int length = buffer.Capacity;
                int status = RegEnumKeyEx(key, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (status == ErrorNoMoreItems)
                {
                    break;
                }

                Check(status, "RegEnumKeyEx");
                names.Add(buffer.ToString());
            }

            return names;
        }

        private static IntPtr OpenExisting(IntPtr parent, string subKey)
        {
            IntPtr probe;
            int status = RegOpenKeyEx(parent, subKey, 0, KeyRead, out probe);
            if (status == ErrorFileNotFound)
            {
                return IntPtr.Zero;
            }

            if (status == ErrorSuccess)
            {
                RegCloseKey(probe);
            }

            IntPtr handle;
            int disposition;
            Check(RegCreateKeyEx(parent, subKey, 0, null, RegOptionBackupRestore, 0, IntPtr.Zero, out handle, out disposition), "RegCreateKeyEx " + subKey);
            return handle;
        }

        private static void EnablePrivilege(string privilege)
        {
            IntPtr token;
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out token))
            {
                throw Failure("OpenProcessToken", Marshal.GetLastWin32Error());
            }

            try
            {
                long luid;
                if (!LookupPrivilegeValue(null, privilege, out luid))
                {
                    throw Failure("LookupPrivilegeValue " + privilege, Marshal.GetLastWin32Error());
                }

                TokenPrivileges state = new TokenPrivileges();
                state.PrivilegeCount = 1;
                state.Luid = luid;
                state.Attributes = SePrivilegeEnabled;
                if (!AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero))
                {
                    throw Failure("AdjustTokenPrivileges " + privilege, Marshal.GetLastWin32Error());
                }

                if (Marshal.GetLastWin32Error() == ErrorNotAllAssigned)
                {
                    throw new InvalidOperationException("Privilège " + privilege + " non accordé : exécutez NTLike en tant qu'administrateur.");
                }
            }
            finally
            {
                CloseHandle(token);
            }
        }

        private static void Check(int status, string operation)
        {
            if (status != ErrorSuccess)
            {
                throw Failure(operation, status);
            }
        }

        private static Exception Failure(string operation, int code)
        {
            return new InvalidOperationException(String.Format("{0} : {1} (code {2})", operation, new Win32Exception(code).Message, code));
        }
    }
}
'@
}

$result = [Ntlike.Registry.CbsPackageUnhider]::Unhide($packagesKey)
Write-Output ('Paquets CBS examinés : {0} ; Visibility passée à 1 : {1} ; sous-clés Owners supprimées : {2}.' -f $result.Packages, $result.VisibilityChanged, $result.OwnersRemoved)
foreach ($failure in $result.Failures) {
    Write-Warning ('Paquet non modifié : {0}' -f $failure)
}

if ($result.Packages -eq 0) {
    throw 'Aucun paquet CBS trouvé dans la ruche SOFTWARE de l''image.'
}

if ($result.Failures.Count -eq $result.Packages) {
    throw 'Aucun paquet CBS n''a pu être modifié.'
}
