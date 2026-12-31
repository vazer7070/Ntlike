using System.Security.Cryptography;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.SecureBoot;

/// <summary>
/// Change le chargeur UEFI d'une clé ou d'un dossier de support avec les fichiers de son propre <c>boot.wim</c>, lu sans montage : 2011
/// (<c>Windows\Boot\EFI</c>), 2023 (<c>Windows\Boot\EFI_EX</c>) ou les deux (2023, et 2011 dans <c>efi\boot2011</c>).
/// </summary>
public static class BootLoaderSwitch
{
    /// <summary>Dossier du chargeur de 2011 quand le support a les deux.</summary>
    public const string OtherFolder = "efi/boot2011";

    private const string Boot = "Windows/Boot/";

    /// <summary>Images qu'une ISO fait démarrer ; celles de 2023 ont le même nom, suivi de <c>_EX</c>.</summary>
    private static readonly string[] ElTorito = ["efi/microsoft/boot/efisys.bin", "efi/microsoft/boot/efisys_noprompt.bin"];

    /// <summary>Écrit les fichiers ; ceux qui sont déjà les bons ne sont pas réécrits.</summary>
    /// <param name="root">Racine de la clé ou du support.</param>
    /// <param name="choice">Chargeur ; <see cref="IsoBootCertificate.Auto"/> : 2023 si boot.wim l'a, sinon 2011.</param>
    /// <param name="image">boot.wim ; null : <c>sources\boot.wim</c> du support.</param>
    /// <returns>Fichiers changés, relatifs au support.</returns>
    /// <exception cref="IOException">boot.wim absent, illisible ou sans ce chargeur : rien n'est changé.</exception>
    public static IReadOnlyList<string> Apply(string root, IsoBootCertificate choice, string? image = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        image ??= Find(root, "sources/boot.wim") ?? throw new FileNotFoundException(@"sources\boot.wim est absent de ce support.");
        List<(string Name, byte[] Content)> files;
        try
        {
            files = Collect(image, choice);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException)
        {
            throw new IOException($"{image} : {ex.Message}", ex);
        }

        var changed = new List<string>();
        foreach (var (name, content) in files)
        {
            var path = Resolve(root, name);
            if (File.Exists(path) && SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(SHA256.HashData(content)))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.Write(path, content);
            changed.Add(name.Replace('/', '\\'));
        }

        // Une ISO démarrerait par une image de 2023 laissée là.
        if (!files.Exists(f => f.Name.EndsWith("_EX.bin", StringComparison.Ordinal)) && ElTorito.Any(n => Find(root, n) is not null))
        {
            foreach (var name in ElTorito.Select(n => n.Replace(".bin", "_EX.bin", StringComparison.Ordinal)))
            {
                if (Find(root, name) is { } image2023)
                {
                    File.Delete(image2023);
                    changed.Add(name.Replace('/', '\\'));
                }
            }
        }

        // L'autre chargeur reste seulement si les deux sont demandés.
        if (choice != IsoBootCertificate.Both && Find(root, OtherFolder) is { } other)
        {
            Directory.Delete(other, recursive: true);
            changed.Add(OtherFolder.Replace('/', '\\'));
        }

        return changed;
    }

    private static List<(string Name, byte[] Content)> Collect(string imagePath, IsoBootCertificate choice)
    {
        using var image = new WimImage(new FileSource(imagePath));
        var files = image.Files(1, p => p is "Windows" || p.StartsWith("Windows/Boot", StringComparison.OrdinalIgnoreCase))
            .Where(f => f.Path.StartsWith(Boot, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(f => f.Path[Boot.Length..], StringComparer.OrdinalIgnoreCase);
        byte[]? Read(string name)
        {
            if (!files.TryGetValue(name, out var file))
            {
                return null;
            }

            using var content = image.Open(file);
            return content.Read(0, checked((int)content.Length));
        }

        var newer = choice == IsoBootCertificate.Pca2011 ? null : Read("EFI_EX/bootmgfw_EX.efi");
        if (newer is null && choice is IsoBootCertificate.UefiCa2023 or IsoBootCertificate.Both)
        {
            throw new IOException("boot.wim n'a pas le chargeur 2023 : il faut une mise à jour cumulative d'avril 2024 ou plus récente.");
        }

        var older = newer is null || choice == IsoBootCertificate.Both ? Read("EFI/bootmgfw.efi") ?? throw new IOException("boot.wim n'a pas de chargeur UEFI.") : null;
        var result = new List<(string, byte[])>();
        void Add(string name, byte[]? content)
        {
            if (content is not null)
            {
                result.Add((name, content));
            }
        }

        var name = LoaderName(newer ?? older!);
        if (newer is null)
        {
            Add("efi/boot/" + name, older);
            Add("bootmgr.efi", Read("EFI/bootmgr.efi"));
            foreach (var font in files.Keys.Where(IsFont("Fonts/")))
            {
                Add("efi/microsoft/boot/fonts/" + font["Fonts/".Length..].ToLowerInvariant(), Read(font));
            }

            Add("efi/microsoft/boot/efisys.bin", Read("DVD/EFI/en-US/efisys.bin"));
            Add("efi/microsoft/boot/efisys_noprompt.bin", Read("DVD/EFI/en-US/efisys_noprompt.bin"));
            return result;
        }

        if (choice == IsoBootCertificate.Both)
        {
            Add($"{OtherFolder}/{name}", older);
        }

        Add("efi/boot/" + name, newer);
        Add("bootmgr.efi", Read("EFI_EX/bootmgr_EX.efi"));
        foreach (var font in files.Keys.Where(IsFont("Fonts_EX/")))
        {
            Add("efi/microsoft/boot/fonts/" + font["Fonts_EX/".Length..].Replace("_EX.", ".", StringComparison.OrdinalIgnoreCase).ToLowerInvariant(), Read(font));
        }

        Add("efi/microsoft/boot/boot.stl", Read("EFI/boot.stl"));
        Add("efi/microsoft/boot/efisys_EX.bin", Read("DVD_EX/EFI/en-US/efisys_EX.bin"));
        Add("efi/microsoft/boot/efisys_noprompt_EX.bin", Read("DVD_EX/EFI/en-US/efisys_noprompt_EX.bin"));
        return result;
    }

    private static Func<string, bool> IsFont(string folder) =>
        p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) && p.IndexOf('/', folder.Length) < 0;

    private static string LoaderName(byte[] loader) => new BootFileReader().Read(loader, "bootmgfw.efi")?.Architecture switch
    {
        ImageArchitecture.Arm64 => "bootaa64.efi",
        ImageArchitecture.X86 => "bootia32.efi",
        _ => "bootx64.efi",
    };

    /// <summary>Le premier chargeur du support est celui de 2023, que les PC restés à 2011 refusent.</summary>
    internal static bool Has2023Only(string root, BootFileReader reader) =>
        Find(root, "efi/boot") is { } folder
        && Directory.EnumerateFiles(folder, "boot*.efi", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
            .Any(f => reader.Read(f)?.Authorities is { } signers && signers.Contains(BootAuthority.WindowsUefiCa2023) && !signers.Contains(BootAuthority.WindowsPca2011));

    /// <summary>Chemin existant ; null s'il manque.</summary>
    private static string? Find(string root, string name) => Resolve(root, name) is var path && Path.Exists(path) ? path : null;

    /// <summary>Chemin avec la casse de ce qui existe déjà ; une ISO copiée sous Linux garde la sienne.</summary>
    private static string Resolve(string root, string name)
    {
        var path = root;
        foreach (var part in name.Split('/'))
        {
            path = (Directory.Exists(path) ? Directory.EnumerateFileSystemEntries(path).FirstOrDefault(e => Path.GetFileName(e).Equals(part, StringComparison.OrdinalIgnoreCase)) : null)
                ?? Path.Combine(path, part);
        }

        return path;
    }
}
