using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Downloads.Linux;

/// <summary>Ce que dit le nom d'un fichier de distribution : extension, architecture, version.</summary>
public static partial class LinuxFileNames
{
    /// <summary>Extensions de compression, précédées de celle du contenu (<c>.img.xz</c>).</summary>
    private static readonly string[] Compressions = [".gz", ".xz", ".zst", ".bz2"];

    /// <summary>Contenus qui gardent leur extension devant celle de la compression.</summary>
    private static readonly string[] Contents = [".tar", ".img", ".raw", ".iso", ".qcow2", ".vhd", ".vhdx", ".vhdfixed", ".squashfs", ".wsl"];

    private static readonly (Regex Pattern, string Name)[] Architectures =
    [
        (Token("amd64v3|x86[_-]64[_-]v3"), "amd64v3"),
        (Token("amd64|x86[_-]64(?:[_-]v2)?|x64|64-?bits?"), "amd64"),
        (Token("arm64|aarch64|aarch64_?raspi"), "arm64"),
        (Token("armhf|armhfp|armv7l?|armv7hl"), "armhf"),
        (Token("armel|armv5|armv6"), "armel"),
        (Token("ppc64el|ppc64le"), "ppc64el"),
        (Token("ppc64"), "ppc64"),
        (Token("powerpc|ppc"), "powerpc"),
        (Token("s390x"), "s390x"),
        (Token("riscv64"), "riscv64"),
        (Token("loongarch64|loong64"), "loong64"),
        (Token("mips64el"), "mips64el"),
        (Token("mipsel"), "mipsel"),
        (Token("mips"), "mips"),
        (Token("ia64"), "ia64"),
        (Token("sparc(?:64)?"), "sparc"),
        (Token("hppa"), "hppa"),
        (Token("lpia"), "lpia"),
        (Token("i[3-6]86|x86|32-?bits?"), "i386"),
    ];

    /// <summary>Extension complète, en minuscules : <c>.iso</c>, <c>.img.xz</c>, <c>.tar.gz</c>.</summary>
    public static string ExtensionOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var last = Path.GetExtension(fileName).ToLowerInvariant();
        if (Compressions.Contains(last))
        {
            var inner = Path.GetExtension(fileName[..^last.Length]).ToLowerInvariant();
            if (inner == ".tar" && Path.GetExtension(fileName[..^(last.Length + inner.Length)]).ToLowerInvariant() is ".vhd" or ".vhdx" or ".img")
            {
                return Path.GetExtension(fileName[..^(last.Length + inner.Length)]).ToLowerInvariant() + inner + last;
            }

            return Contents.Contains(inner) ? inner + last : last;
        }

        return last;
    }

    /// <summary>Le nom est celui d'une image, d'un disque ou d'un système racine.</summary>
    public static bool IsImage(string fileName)
    {
        var extension = ExtensionOf(fileName);
        return extension == ".ova" || (extension.Length > 1 && LinuxImageProbe.Extensions.Contains(Path.GetExtension(extension)) && !Compressions.Contains(extension));
    }

    /// <summary>
    /// Extension qui convient au contenu d'un disque, d'un système racine ou d'une archive, lue dans ses premiers octets ; null si rien n'est
    /// reconnu. Une image ISO n'est pas de ce ressort.
    /// </summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static string? ExtensionOfContent(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> head = stackalloc byte[2048];
        var count = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        head = head[..count];
        return head.StartsWith((ReadOnlySpan<byte>)[0x51, 0x46, 0x49, 0xFB]) ? ".qcow2"
            : head.StartsWith("hsqs"u8) ? ".squashfs"
            : head.StartsWith("KDMV"u8) || head.StartsWith("# Disk DescriptorFile"u8) ? ".vmdk"
            : head.StartsWith("<<< "u8) && count > 68 && head[64..68].SequenceEqual((ReadOnlySpan<byte>)[0x7F, 0x10, 0xDA, 0xBE]) ? ".vdi"
            : head.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A]) ? ".tar.xz"
            : head.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]) ? ".tar.gz"
            : head.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD]) ? ".tar.zst"
            : count >= 262 && head[257..262].SequenceEqual("ustar"u8) ? ".tar"
            : count >= 1028 && head[1024..1028].SequenceEqual((ReadOnlySpan<byte>)[0xE2, 0xE1, 0xF5, 0xE0]) ? ".erofs"
            : count >= 512 && head[510] == 0x55 && head[511] == 0xAA ? ".img"
            : null;
    }

    /// <summary>Architecture nommée, avec les noms de Debian ; null si rien ne la nomme.</summary>
    public static string? ArchitectureIn(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Architectures.FirstOrDefault(a => a.Pattern.IsMatch(text)).Name;
    }

    /// <summary>Rang d'une architecture : les plus courantes d'abord.</summary>
    internal static int RankOf(string? architecture) =>
        Array.IndexOf(["amd64", "amd64v3", "arm64", "i386"], architecture) is >= 0 and var rank ? rank : int.MaxValue;

    /// <summary>Rang d'un format : ISO, puis disque d'une machine virtuelle, WSL, et le reste.</summary>
    internal static int RankOfFormat(string fileName) => ExtensionOf(fileName) switch
    {
        ".iso" => 0,
        ".qcow2" or ".img" or ".raw" => 1,
        ".img.xz" or ".img.gz" or ".img.zst" or ".raw.xz" or ".raw.gz" => 2,
        ".wsl" => 3,
        ".vhdx" or ".vhd" or ".vmdk" => 4,
        _ => 5,
    };

    /// <summary>Nombres du nom, sans ceux de l'architecture ni du disque (<c>DVD-2</c>), pour ranger les versions d'une même image.</summary>
    internal static string NumbersOf(string fileName)
    {
        var name = Architectures.FirstOrDefault(a => a.Pattern.IsMatch(fileName)).Pattern?.Replace(fileName, string.Empty) ?? fileName;
        return string.Join('.', Digits().Matches(Disc().Replace(name[..^ExtensionOf(name).Length], string.Empty)).Select(m => m.Value));
    }

    /// <summary>Compare deux noms ou deux versions en lisant leurs nombres ; une version finale suit ses bêtas.</summary>
    public static int Compare(string? left, string? right)
    {
        var a = Parts().Matches(left ?? string.Empty);
        var b = Parts().Matches(right ?? string.Empty);
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            var (x, y) = (a[i].Value, b[i].Value);
            var order = char.IsAsciiDigit(x[0]) && char.IsAsciiDigit(y[0])
                ? CompareNumbers(x, y)
                : IsPreview(x) != IsPreview(y) ? (IsPreview(x) ? -1 : 1)
                : char.IsAsciiDigit(x[0]) != char.IsAsciiDigit(y[0]) ? (char.IsAsciiDigit(x[0]) ? 1 : -1)
                : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (order != 0)
            {
                return order;
            }
        }

        if (a.Count == b.Count)
        {
            return 0;
        }

        var (rest, sign) = a.Count > b.Count ? (a[b.Count].Value, 1) : (b[a.Count].Value, -1);
        return IsPreview(rest) ? -sign : sign;
    }

    /// <summary>Le nom annonce une version d'essai.</summary>
    public static bool IsPreviewName(string fileName) => Parts().Matches(fileName).Any(p => IsPreview(p.Value));

    private static bool IsPreview(string part) => part.ToLowerInvariant() is "alpha" or "beta" or "rc" or "preview" or "snapshot";

    private static int CompareNumbers(string left, string right)
    {
        var (x, y) = (left.TrimStart('0'), right.TrimStart('0'));
        return x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
    }

    private static Regex Token(string pattern) => new($"(?<![a-z0-9])(?:{pattern})(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    [GeneratedRegex("(?<![a-z])(?:dlbd|dvd|cd|bd|disc|disk)-?[0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex Disc();

    [GeneratedRegex("[0-9]+|[A-Za-z]+")]
    private static partial Regex Parts();
}
