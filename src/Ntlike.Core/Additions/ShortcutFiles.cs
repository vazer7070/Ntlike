using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Additions;

/// <summary>
/// Raccourcis <c>.lnk</c> ([MS-SHLLINK] ; éléments de la liste d'identifiants selon la documentation de libfwsi) et <c>.url</c>.
/// </summary>
internal static partial class ShortcutFiles
{
    [Flags]
    private enum LinkFlags : uint
    {
        HasLinkTargetIdList = 0x1,
        HasWorkingDirectory = 0x10,
        HasArguments = 0x20,
        HasIconLocation = 0x40,
        IsUnicode = 0x80,
        HasExpandableTarget = 0x200,
    }

    private static readonly Guid ShellLink = new("00021401-0000-0000-C000-000000000046");

    private static readonly Guid Computer = new("20D04FE0-3AEA-1069-A2D8-08002B30309D");

    /// <summary>Variables dont la valeur est connue sur le poste installé (lecteur C:).</summary>
    private static readonly (string Name, string Value)[] KnownVariables =
    [
        ("%SystemRoot%", @"C:\Windows"), ("%windir%", @"C:\Windows"), ("%SystemDrive%", "C:"), ("%ProgramFiles%", @"C:\Program Files"),
        ("%ProgramW6432%", @"C:\Program Files"), ("%ProgramFiles(x86)%", @"C:\Program Files (x86)"), ("%ProgramData%", @"C:\ProgramData"),
        ("%ALLUSERSPROFILE%", @"C:\ProgramData"), ("%PUBLIC%", @"C:\Users\Public"), ("%CommonProgramFiles%", @"C:\Program Files\Common Files"),
    ];

    /// <summary>Vrai pour une adresse (<c>https:</c>, <c>mailto:</c>, <c>ms-settings:</c>…) : raccourci .url.</summary>
    public static bool IsUrl(string target) => UrlScheme().IsMatch(target.Trim()) && !target.Trim().StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fichier et index d'une icône <c>chemin,index</c>.</summary>
    public static (string File, int Index) SplitIcon(string icon)
    {
        var text = icon.Trim().Trim('"');
        var comma = text.LastIndexOf(',');
        return comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index)
            ? (text[..comma].Trim().Trim('"'), index)
            : (text, 0);
    }

    public static string BuildUrl(ShortcutAddition shortcut)
    {
        var text = new StringBuilder("[InternetShortcut]\r\nURL=").Append(shortcut.Target.Trim()).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(shortcut.Icon))
        {
            var (file, index) = SplitIcon(shortcut.Icon);
            text.Append("IconFile=").Append(file).Append("\r\nIconIndex=").Append(index.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }

        return text.ToString();
    }

    public static byte[] BuildLink(ShortcutAddition shortcut)
    {
        var target = shortcut.Target.Trim().Trim('"');
        var idList = BuildIdList(Expand(target));
        var flags = LinkFlags.IsUnicode | LinkFlags.HasExpandableTarget;
        flags |= idList is null ? 0 : LinkFlags.HasLinkTargetIdList;
        flags |= string.IsNullOrWhiteSpace(shortcut.WorkingDirectory) ? 0 : LinkFlags.HasWorkingDirectory;
        flags |= string.IsNullOrWhiteSpace(shortcut.Arguments) ? 0 : LinkFlags.HasArguments;
        flags |= string.IsNullOrWhiteSpace(shortcut.Icon) ? 0 : LinkFlags.HasIconLocation;
        var icon = string.IsNullOrWhiteSpace(shortcut.Icon) ? (File: string.Empty, Index: 0) : SplitIcon(shortcut.Icon);

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode);
        writer.Write(0x4C);
        writer.Write(ShellLink.ToByteArray());
        writer.Write((uint)flags);
        writer.Write(IsFolder(target) ? 0x10 : 0x20);
        writer.Write(new byte[24]);
        writer.Write(0);
        writer.Write(icon.Index);
        writer.Write(1);
        writer.Write(new byte[12]);
        if (idList is not null)
        {
            writer.Write((ushort)idList.Length);
            writer.Write(idList);
        }

        // StringData : dossier, arguments, icône, dans cet ordre.
        foreach (var (flag, text) in new[]
        {
            (LinkFlags.HasWorkingDirectory, shortcut.WorkingDirectory), (LinkFlags.HasArguments, shortcut.Arguments), (LinkFlags.HasIconLocation, icon.File),
        })
        {
            if (flags.HasFlag(flag))
            {
                var value = text!.Trim();
                writer.Write((ushort)value.Length);
                writer.Write(Encoding.Unicode.GetBytes(value));
            }
        }

        // EnvironmentVariableDataBlock : cible, variables comprises, en ANSI puis en Unicode.
        writer.Write(0x314);
        writer.Write(0xA0000001);
        writer.Write(Fixed(Ansi(target), 260));
        writer.Write(Fixed(Encoding.Unicode.GetBytes(target), 520));
        writer.Write(0);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Ordinateur, lecteur puis dossiers et fichier ; null si la cible n'est pas un chemin absolu connu.</summary>
    private static byte[]? BuildIdList(string? path)
    {
        if (path is null || !AbsolutePath().IsMatch(path))
        {
            return null;
        }

        using var list = new MemoryStream();
        list.Write([0x14, 0x00, 0x1F, 0x50, .. Computer.ToByteArray()]);
        list.Write([0x19, 0x00, 0x2F, .. Fixed(Encoding.ASCII.GetBytes(char.ToUpperInvariant(path[0]) + @":\"), 22)]);
        var parts = path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            list.Write(FileItem(parts[i], i < parts.Length - 1 || IsFolder(path)));
        }

        list.Write([0, 0]);
        return list.ToArray();
    }

    /// <summary>Élément de fichier (Windows XP et suivants) : nom ANSI, puis bloc d'extension 0xBEEF0004 avec le nom Unicode.</summary>
    private static byte[] FileItem(string name, bool folder)
    {
        using var item = new MemoryStream();
        item.Write([0, 0, folder ? (byte)0x31 : (byte)0x32, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        item.Write([folder ? (byte)0x10 : (byte)0x20, 0]);
        item.Write([.. Ansi(name), 0]);
        if (item.Length % 2 != 0)
        {
            item.WriteByte(0);
        }

        var extension = (ushort)item.Length;
        Span<byte> block = stackalloc byte[20];
        block.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(block, checked((ushort)(20 + (2 * (name.Length + 1)) + 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(block[2..], 3);
        BinaryPrimitives.WriteUInt32LittleEndian(block[4..], 0xBEEF0004);
        BinaryPrimitives.WriteUInt16LittleEndian(block[16..], 20);
        item.Write(block);
        item.Write(Encoding.Unicode.GetBytes(name + '\0'));
        item.Write([(byte)extension, (byte)(extension >> 8)]);
        var bytes = item.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)bytes.Length));
        return bytes;
    }

    /// <summary>Remplace les variables connues ; null s'il en reste une autre.</summary>
    internal static string? Expand(string target)
    {
        foreach (var (name, value) in KnownVariables)
        {
            target = target.Replace(name, value, StringComparison.OrdinalIgnoreCase);
        }

        return target.Contains('%', StringComparison.Ordinal) ? null : target;
    }

    private static bool IsFolder(string path)
    {
        var name = path[(path.LastIndexOf('\\') + 1)..];
        return !name.Contains('.', StringComparison.Ordinal);
    }

    private static byte[] Ansi(string text) => Encoding.ASCII.GetBytes(new string([.. text.Select(c => c < 0x80 ? c : '_')]));

    /// <summary>Tampon de taille fixe terminé par zéro.</summary>
    private static byte[] Fixed(byte[] value, int length)
    {
        var buffer = new byte[length];
        value.AsSpan(0, Math.Min(value.Length, length - 2)).CopyTo(buffer);
        return buffer;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]+:", RegexOptions.CultureInvariant)]
    private static partial Regex UrlScheme();

    [GeneratedRegex(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();
}
