using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Sources;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.WimFormat;

namespace Ntlike.Core.Conversion;

/// <summary>Source illisible ou absente ; le message est montré tel quel.</summary>
public sealed class ConversionSourceException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>
/// Lit une source de conversion directement dans ses fichiers : ni DISM, ni montage, ni droits d'administrateur. La source n'est jamais
/// modifiée ; elle peut être sur un DVD ou un partage en lecture seule.
/// </summary>
public static class ConversionSourceReader
{
    /// <summary>Images d'installation d'un support, la première trouvée l'emporte.</summary>
    internal static readonly string[] InstallImages = ["install.wim", "install.esd", "install.swm"];

    /// <param name="path">ISO, dossier du support, WIM, ESD, partie quelconque d'un jeu SWM, VHD ou VHDX.</param>
    /// <exception cref="ConversionSourceException">Source absente, illisible ou sans image Windows.</exception>
    public static ConversionSource Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            if (Directory.Exists(path))
            {
                return ReadFolder(path);
            }

            if (!File.Exists(path))
            {
                throw new ConversionSourceException("Source introuvable : " + path + AsideOf(path));
            }

            return WindowsImageFile.Identify(path) switch
            {
                WindowsImageFileKind.Iso => ReadIso(path),
                WindowsImageFileKind.VirtualDisk => ReadDisk(path),
                WindowsImageFileKind.EncryptedEsd => throw new ConversionSourceException("Image ESD chiffrée par Microsoft : " + WinPath.GetFileName(path)),
                WindowsImageFileKind.Wim => ReadFile(path),
                _ => throw new ConversionSourceException("Ni ISO, ni image, ni disque virtuel : " + WinPath.GetFileName(path)),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException && ex is not ConversionSourceException)
        {
            throw new ConversionSourceException($"Lecture impossible : {WinPath.GetFileName(path)}. {ex.Message}", ex);
        }
    }

    /// <summary>Le chemin désigne un disque virtuel, d'après son extension.</summary>
    public static bool IsVirtualDisk(string path) => WinPath.GetExtension(path).ToLowerInvariant() is ".vhd" or ".vhdx";

    private static ConversionSource ReadFile(string path)
    {
        var full = Path.GetFullPath(path);
        var wim = WimContainer.Read(full);
        var parts = wim.IsSplit ? FindParts(full, wim) : [full];
        return new ConversionSource
        {
            Path = parts[0],
            Kind = ConversionSourceKind.Image,
            Format = FormatOf(wim),
            Parts = parts,
            ImageId = wim.Id,
            Images = WimDescription.Parse(wim.Xml),
            ImageBytes = parts.Sum(p => new FileInfo(p).Length),
            LargestPartBytes = parts.Max(p => new FileInfo(p).Length),
            HasIntegrity = wim.HasIntegrity,
            BootIndex = wim.BootIndex,
        };
    }

    private static InstallImageFormat FormatOf(WimContainer wim) => wim.IsSplit ? InstallImageFormat.Swm : wim.IsSolid ? InstallImageFormat.Esd : InstallImageFormat.Wim;

    /// <summary>
    /// Toutes les parties du jeu, dans l'ordre : même identifiant, dans le même dossier. Une copie garde l'identifiant : les parties qui portent
    /// le nom de <paramref name="path"/> l'emportent, les autres ne comblent que les numéros manquants.
    /// </summary>
    private static List<string> FindParts(string path, WimContainer wim)
    {
        var parts = new SortedDictionary<int, string> { [wim.Part] = path };
        var stem = Path.GetFileNameWithoutExtension(path);
        var number = wim.Part.ToString(CultureInfo.InvariantCulture);
        stem = wim.Part > 1 && stem.EndsWith(number, StringComparison.Ordinal) ? stem[..^number.Length] : stem;
        foreach (var other in Directory.EnumerateFiles(Path.GetDirectoryName(path)!).Where(f => f != path && f.EndsWith(".swm", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            try
            {
                var part = WimContainer.Read(other);
                if (part.Id == wim.Id && part.Parts == wim.Parts && part.Part != wim.Part)
                {
                    Keep(parts, part.Part, other, stem);
                }
            }
            catch (InvalidDataException)
            {
                // Une autre image du dossier ne concerne pas ce jeu.
            }
        }

        return CheckParts(parts, wim.Parts);
    }

    private static void Keep(SortedDictionary<int, string> parts, int number, string file, string stem)
    {
        if (!parts.ContainsKey(number) || Path.GetFileName(file).Equals(ConversionNames.PartName(stem, number), StringComparison.OrdinalIgnoreCase))
        {
            parts[number] = file;
        }
    }

    private static List<string> CheckParts(SortedDictionary<int, string> parts, int count)
    {
        var missing = Enumerable.Range(1, count).Where(n => !parts.ContainsKey(n)).ToList();
        if (missing.Count > 0)
        {
            throw new ConversionSourceException(
                $"Image découpée incomplète : partie{(missing.Count > 1 ? "s" : string.Empty)} {string.Join(", ", missing.Select(m => m.ToString(CultureInfo.InvariantCulture)))} sur {count} absente{(missing.Count > 1 ? "s" : string.Empty)}.");
        }

        return [.. parts.Values];
    }

    private static ConversionSource ReadDisk(string path) => new()
    {
        Path = Path.GetFullPath(path),
        Kind = ConversionSourceKind.VirtualDisk,
        Parts = [Path.GetFullPath(path)],
        Images = [new ConversionImage(new WimImageInfo { Index = 1 })],
        ImageBytes = new FileInfo(path).Length,
    };

    private static ConversionSource ReadFolder(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var isSources = Path.GetFileName(root).Equals("sources", StringComparison.OrdinalIgnoreCase) && InstallImages.Any(n => Child(root, n) is not null);
        if (isSources && Path.GetDirectoryName(root) is { Length: > 0 } parent)
        {
            root = parent;
        }

        var files = new List<(string Name, long Size, string Path)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        if (Child(root, "sources") is null)
        {
            throw NotMedia(root);
        }

        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", options))
        {
            files.Add((Path.GetRelativePath(root, file.FullName).Replace('/', '\\'), file.Length, file.FullName));
        }

        return ReadMedia(root, ConversionSourceKind.MediaFolder, files.Select(f => (f.Name, f.Size)).ToList(), name =>
        {
            var file = files.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Path;
            return file is null ? null : new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        });
    }

    private static string? Child(string directory, string name) =>
        Directory.EnumerateFileSystemEntries(directory).FirstOrDefault(e => Path.GetFileName(e).Equals(name, StringComparison.OrdinalIgnoreCase));

    private static ConversionSource ReadIso(string path)
    {
        using var disc = DiscImage.Open(path);
        return ReadMedia(Path.GetFullPath(path), ConversionSourceKind.Iso, disc.Files.Select(f => (f.Path, f.Size)).ToList(), disc.OpenRead) with { Label = disc.Label };
    }

    private static ConversionSourceException NotMedia(string path) =>
        new($"{WinPath.GetFileName(path)} n'est pas un support de Windows : ni install.wim, ni install.esd, ni install.swm.{AsideOf(path)}");

    /// <summary>Une mise en place coupée a laissé l'original à côté (<c>Templates/Conversion/Aside.ps1</c>).</summary>
    private static string AsideOf(string path)
    {
        var aside = Path.TrimEndingDirectorySeparator(path) + ".ntlike-ancien";
        return File.Exists(Path.Combine(aside, "ntlike-liste.json")) ? $" L'original est dans {aside}." : string.Empty;
    }

    private static ConversionSource ReadMedia(string path, ConversionSourceKind kind, List<(string Name, long Size)> files, Func<string, Stream?> open)
    {
        var name = InstallImages.FirstOrDefault(n => files.Any(f => Is(f.Name, n))) ?? throw NotMedia(path);
        WimContainer wim;
        using (var stream = open(@"sources\" + name) ?? throw NotMedia(path))
        {
            wim = WimContainer.Read(stream);
        }

        var parts = new SortedDictionary<int, string> { [1] = name };
        if (wim.IsSplit)
        {
            foreach (var other in files.Where(f => f.Name.StartsWith(@"sources\", StringComparison.OrdinalIgnoreCase) && !Is(f.Name, name) && f.Name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase)).Select(f => f.Name[8..]))
            {
                using var stream = open(@"sources\" + other);
                if (stream is not null && WimContainer.Read(stream) is var part && part.Id == wim.Id && part.Part != 1)
                {
                    Keep(parts, part.Part, other, "install");
                }
            }
        }

        var found = CheckParts(parts, Math.Max(1, wim.Parts));
        var sizes = files.Where(f => found.Any(p => Is(f.Name, p))).Select(f => f.Size).ToList();
        var image = sizes.Sum();
        return new ConversionSource
        {
            Path = path,
            Kind = kind,
            Format = FormatOf(wim),
            MediaImage = name,
            Parts = found,
            ImageId = wim.Id,
            Images = WimDescription.Parse(wim.Xml),
            ImageBytes = image,
            LargestPartBytes = sizes.Max(),
            OtherBytes = files.Sum(f => f.Size) - image,
            HasIntegrity = wim.HasIntegrity,
            BootIndex = wim.BootIndex,
            EditionConfig = Text(@"sources\ei.cfg"),
            HasProductKeyFile = files.Any(f => Is(f.Name, "PID.txt")),
            AnswerFile = Text("autounattend.xml"),
            Setup = ReadSetup(open),
        };

        static bool Is(string file, string name) => file.Equals(@"sources\" + name, StringComparison.OrdinalIgnoreCase);

        string? Text(string file)
        {
            using var stream = files.Any(f => f.Name.Equals(file, StringComparison.OrdinalIgnoreCase) && f.Size < 4 << 20) ? open(file) : null;
            if (stream is null)
            {
                return null;
            }

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return PlanInputText.Decode(buffer.ToArray());
        }
    }

    /// <summary>Le programme d'installation est dans la dernière image de boot.wim.</summary>
    private static SetupVersion? ReadSetup(Func<string, Stream?> open)
    {
        using var stream = open(@"sources\boot.wim");
        if (stream is null)
        {
            return null;
        }

        try
        {
            return WimDescription.Parse(WimContainer.Read(stream).Xml).LastOrDefault() is { Info: var info } ? new SetupVersion(info.Architecture, info.Build, info.ServicePackBuild) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }
}
