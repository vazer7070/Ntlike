#nullable disable
// Nom et description d'une édition WIM (NAME, DESCRIPTION, DISPLAYNAME, DISPLAYDESCRIPTION) via wimgapi.dll.
// Compilé par Add-Type sous Windows PowerShell 5.1 : C# 5 uniquement (pas d'interpolation, de membres « => »...).
// Une copie identique est compilée et testée par Ntlike.Core.Tests (Dism/WimInformationSource.cs).
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;

namespace Ntlike
{
    public static class WimInformation
    {
        private const uint WimGenericRead = 0x80000000;
        private const uint WimGenericWrite = 0x40000000;
        private const uint WimOpenExisting = 3;

        [DllImport("wimgapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr WIMCreateFile(string path, uint desiredAccess, uint creationDisposition, uint flagsAndAttributes, uint compressionType, out uint creationResult);

        [DllImport("wimgapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WIMSetTemporaryPath(IntPtr wim, string path);

        [DllImport("wimgapi.dll", SetLastError = true)]
        private static extern IntPtr WIMLoadImage(IntPtr wim, uint index);

        [DllImport("wimgapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WIMGetImageInformation(IntPtr image, out IntPtr information, out uint size);

        [DllImport("wimgapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WIMSetImageInformation(IntPtr image, IntPtr information, uint size);

        [DllImport("wimgapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WIMCloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LocalFree(IntPtr memory);

        /// <summary>Modifie le nom et/ou la description (null ou vide = inchangé) de l'édition et retourne le XML écrit.</summary>
        public static string Update(string wimPath, string temporaryPath, int index, string name, string description)
        {
            IntPtr wim = IntPtr.Zero;
            IntPtr image = IntPtr.Zero;
            try
            {
                uint creationResult;
                wim = WIMCreateFile(wimPath, WimGenericRead | WimGenericWrite, WimOpenExisting, 0, 0, out creationResult);
                if (wim == IntPtr.Zero)
                {
                    throw Failure("ouverture de " + wimPath);
                }

                if (!WIMSetTemporaryPath(wim, temporaryPath))
                {
                    throw Failure("dossier temporaire " + temporaryPath);
                }

                image = WIMLoadImage(wim, (uint)index);
                if (image == IntPtr.Zero)
                {
                    throw Failure("chargement de l'édition " + index);
                }

                IntPtr information;
                uint size;
                if (!WIMGetImageInformation(image, out information, out size))
                {
                    throw Failure("lecture des informations de l'édition " + index);
                }

                string xml;
                try
                {
                    xml = Marshal.PtrToStringUni(information, (int)(size / 2));
                }
                finally
                {
                    LocalFree(information);
                }

                string updated = UpdateXml(xml, name, description);
                byte[] bytes = Encoding.Unicode.GetBytes("\uFEFF" + updated);
                IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, buffer, bytes.Length);
                    if (!WIMSetImageInformation(image, buffer, (uint)bytes.Length))
                    {
                        throw Failure("écriture des informations de l'édition " + index);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                return updated;
            }
            finally
            {
                if (image != IntPtr.Zero)
                {
                    WIMCloseHandle(image);
                }

                if (wim != IntPtr.Zero)
                {
                    WIMCloseHandle(wim);
                }
            }
        }

        /// <summary>Applique le nom et la description (null ou vide = inchangé) à l'élément IMAGE et retourne son XML.</summary>
        public static string UpdateXml(string xml, string name, string description)
        {
            if (xml == null)
            {
                throw new ArgumentNullException("xml");
            }

            XmlDocument document = new XmlDocument();
            document.XmlResolver = null;
            document.PreserveWhitespace = true;
            document.LoadXml(xml.TrimStart('\uFEFF').TrimEnd('\0'));
            XmlElement image = document.DocumentElement;
            if (image == null || image.Name != "IMAGE")
            {
                throw new InvalidOperationException("Informations d'édition inattendues : élément IMAGE absent.");
            }

            if (!string.IsNullOrEmpty(name))
            {
                SetElement(document, image, "NAME", name);
                SetElement(document, image, "DISPLAYNAME", name);
            }

            if (!string.IsNullOrEmpty(description))
            {
                SetElement(document, image, "DESCRIPTION", description);
                SetElement(document, image, "DISPLAYDESCRIPTION", description);
            }

            return image.OuterXml;
        }

        private static void SetElement(XmlDocument document, XmlElement parent, string elementName, string value)
        {
            XmlNode node = parent.SelectSingleNode(elementName);
            if (node == null)
            {
                node = document.CreateElement(elementName);
                parent.AppendChild(node);
            }

            node.InnerText = value;
        }

        private static Exception Failure(string operation)
        {
            int code = Marshal.GetLastWin32Error();
            return new Win32Exception(code, "WIMGAPI : échec (" + operation + ", code " + code + ").");
        }
    }
}
