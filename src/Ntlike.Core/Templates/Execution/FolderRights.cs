// Compilé avec NTLike et, dans un script exporté, par Add-Type sous Windows PowerShell 5.1 : C# 5 et .NET Framework.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Ntlike.Core.Execution
{
    /// <summary>
    /// Dossiers de travail de NTLike : SYSTEM et Administrateurs en accès complet, compte en cours en lecture (complet s'il n'est
    /// pas élevé), rien d'hérité du disque. Disque réseau : droits laissés à son serveur.
    /// </summary>
    public static partial class FolderRights
    {
        private const int AllAccess = 0x1F01FF;
        private const int ReadAndExecute = 0x1200A9;
        private const int OwnerInformation = 1;
        private const int DaclInformation = 4;
        private const int AlreadyExists = 183;
        private const AceFlags Inheritable = AceFlags.ObjectInherit | AceFlags.ContainerInherit;

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Length;
            public IntPtr Descriptor;
            public int Inherit;
        }

        /// <summary>Crée un dossier ; le premier dossier créé reçoit les droits, les autres en héritent. Un dossier présent garde les siens.</summary>
        public static void Create(string path)
        {
            string full = Path.GetFullPath(path);
            if (!Directory.Exists(full) && IsLocal(full))
            {
                string top = full;
                string parent = Parent(top);
                while (parent.Length > 0 && !Directory.Exists(parent))
                {
                    top = parent;
                    parent = Parent(top);
                }

                byte[] descriptor = Descriptor(ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclProtected, Rights(AceFlags.None, true));
                GCHandle pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
                try
                {
                    SecurityAttributes attributes = new SecurityAttributes();
                    attributes.Length = Marshal.SizeOf(typeof(SecurityAttributes));
                    attributes.Descriptor = pinned.AddrOfPinnedObject();
                    if (!CreateDirectoryW(Extended(top), ref attributes))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != AlreadyExists)
                        {
                            // Chemin impossible : Directory.CreateDirectory en donne la raison.
                            Directory.CreateDirectory(full);
                        }
                    }
                }
                finally
                {
                    pinned.Free();
                }
            }

            Directory.CreateDirectory(full);
        }

        /// <summary>
        /// Crée le dossier au besoin et lui donne les droits, avec tout ce qu'il contient ou, sans <paramref name="contents"/>, ses
        /// seuls sous-dossiers vides : ceux d'une image montée font partie de l'image.
        /// </summary>
        /// <returns>Réserve à journaliser ; vide si tout va bien.</returns>
        public static string Restrict(string path, bool contents)
        {
            Create(path);
            string full = Path.GetFullPath(path);
            if (!IsLocal(full))
            {
                return string.Empty;
            }

            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                return "« " + full + " » est un lien : ses droits restent inchangés.";
            }

            CommonAce[] rights = Rights(AceFlags.None, true);
            byte[] current;
            if (!TryRead(full, out current))
            {
                return "Droits de « " + full + " » illisibles.";
            }

            string foreign = ForeignOwner(full, current);
            if (!Matches(current, rights))
            {
                if (!SetFileSecurityW(Extended(full), DaclInformation, Descriptor(ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclProtected, rights))
                    || !TryRead(full, out current) || !Matches(current, rights))
                {
                    return "« " + full + " » n'a pas pu être réservé aux administrateurs.";
                }

                string inside = Inherit(full, contents);
                foreign = foreign.Length == 0 ? inside : foreign;
            }

            return foreign;
        }

        /// <summary>Refait les droits hérités du contenu, sans suivre les liens ; rend la première réserve.</summary>
        private static string Inherit(string directory, bool contents)
        {
            string note = string.Empty;
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(directory);
            }
            catch (Exception)
            {
                return "Contenu de « " + directory + " » illisible.";
            }

            foreach (string entry in entries)
            {
                FileAttributes attributes;
                byte[] current;
                try
                {
                    attributes = File.GetAttributes(entry);
                }
                catch (Exception)
                {
                    continue;
                }

                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (!contents && !(isDirectory && IsEmpty(entry)))
                {
                    continue;
                }

                if (TryRead(entry, out current))
                {
                    note = note.Length == 0 ? ForeignOwner(entry, current) : note;
                    RawSecurityDescriptor descriptor = new RawSecurityDescriptor(current, 0);
                    if ((descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0
                        && !SetFileSecurityW(Extended(entry), DaclInformation, WithInherited(descriptor, isDirectory)))
                    {
                        note = note.Length == 0 ? "« " + entry + " » n'a pas pu être réservé aux administrateurs." : note;
                    }
                }

                if (isDirectory)
                {
                    string inside = Inherit(entry, contents);
                    note = note.Length == 0 ? inside : note;
                }
            }

            return note;
        }

        /// <summary>Droits propres de l'élément, gardés, suivis de ceux du dossier de travail.</summary>
        private static byte[] WithInherited(RawSecurityDescriptor descriptor, bool isDirectory)
        {
            RawAcl list = new RawAcl(GenericAcl.AclRevision, 8);
            if (descriptor.DiscretionaryAcl != null)
            {
                foreach (GenericAce ace in descriptor.DiscretionaryAcl)
                {
                    if ((ace.AceFlags & AceFlags.Inherited) == 0)
                    {
                        list.InsertAce(list.Count, ace);
                    }
                }
            }

            foreach (CommonAce ace in Rights(AceFlags.Inherited, isDirectory))
            {
                list.InsertAce(list.Count, ace);
            }

            return Bytes(ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclAutoInherited | ControlFlags.DiscretionaryAclAutoInheritRequired, list);
        }

        private static CommonAce[] Rights(AceFlags flags, bool isDirectory)
        {
            AceFlags all = isDirectory ? flags | Inheritable : flags;
            SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            CommonAce[] common = new[]
            {
                new CommonAce(all, AceQualifier.AccessAllowed, AllAccess, system, false, null),
                new CommonAce(all, AceQualifier.AccessAllowed, AllAccess, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), false, null),
            };
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                var user = identity.User;
                if (user == null || user.Equals(system))
                {
                    return common;
                }

                bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                return new[] { common[0], common[1], new CommonAce(all, AceQualifier.AccessAllowed, elevated ? ReadAndExecute : AllAccess, user, false, null) };
            }
        }

        /// <summary>Vrai si la liste donne exactement ces droits, hérités ou non.</summary>
        private static bool Matches(byte[] descriptor, CommonAce[] rights)
        {
            var list = new RawSecurityDescriptor(descriptor, 0).DiscretionaryAcl;
            if (list == null || list.Count != rights.Length)
            {
                return false;
            }

            foreach (CommonAce right in rights)
            {
                bool found = false;
                foreach (GenericAce entry in list)
                {
                    var ace = entry as CommonAce;
                    found |= ace != null && ace.AceQualifier == right.AceQualifier && ace.AccessMask == right.AccessMask
                        && (ace.AceFlags & ~AceFlags.Inherited) == right.AceFlags && ace.SecurityIdentifier.Equals(right.SecurityIdentifier);
                }

                if (!found)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Le propriétaire d'un élément peut toujours en changer les droits.</summary>
        private static string ForeignOwner(string path, byte[] descriptor)
        {
            var owner = new RawSecurityDescriptor(descriptor, 0).Owner;
            if (owner == null || owner.IsWellKnown(WellKnownSidType.LocalSystemSid) || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                || owner.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                return identity.User != null && owner.Equals(identity.User) ? string.Empty : "« " + path + " » appartient à un autre compte, qui peut le modifier.";
            }
        }

        private static bool TryRead(string path, out byte[] descriptor)
        {
            int length;
            descriptor = new byte[1024];
            if (GetFileSecurityW(Extended(path), OwnerInformation | DaclInformation, descriptor, descriptor.Length, out length))
            {
                return true;
            }

            if (length <= descriptor.Length)
            {
                return false;
            }

            descriptor = new byte[length];
            return GetFileSecurityW(Extended(path), OwnerInformation | DaclInformation, descriptor, descriptor.Length, out length);
        }

        private static byte[] Descriptor(ControlFlags control, CommonAce[] rights)
        {
            RawAcl list = new RawAcl(GenericAcl.AclRevision, rights.Length);
            foreach (CommonAce ace in rights)
            {
                list.InsertAce(list.Count, ace);
            }

            return Bytes(control, list);
        }

        private static byte[] Bytes(ControlFlags control, RawAcl list)
        {
            RawSecurityDescriptor descriptor = new RawSecurityDescriptor(control, null, null, null, list);
            byte[] bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            return bytes;
        }

        private static bool IsEmpty(string directory)
        {
            try
            {
                return Directory.GetFileSystemEntries(directory).Length == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsLocal(string full)
        {
            string root = string.Concat(Path.GetPathRoot(full));
            return !full.StartsWith(@"\\", StringComparison.Ordinal) && root.Length > 0 && new DriveInfo(root).DriveType != DriveType.Network;
        }

        private static string Parent(string path)
        {
            return string.Concat(Path.GetDirectoryName(path));
        }

        /// <summary>Forme acceptée au-delà de 260 caractères.</summary>
        private static string Extended(string full)
        {
            return @"\\?\" + full;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateDirectoryW(string path, ref SecurityAttributes attributes);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileSecurityW(string path, int information, byte[] descriptor, int length, out int needed);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetFileSecurityW(string path, int information, byte[] descriptor);
    }
}
