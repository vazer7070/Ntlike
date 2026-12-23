using System.Text;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Fichier à servir.</summary>
/// <param name="Path">Chemin sous l'adresse servie, séparé par <c>/</c>.</param>
/// <param name="Length">Taille en octets.</param>
/// <param name="ModifiedUtc">Date ; un fichier du serveur de même taille et de même date n'est pas renvoyé.</param>
/// <param name="Open">Ouvre le contenu.</param>
public sealed record LinuxNetworkFile(string Path, long Length, DateTime ModifiedUtc, Func<Stream> Open);

/// <summary>Contenu d'un dossier du serveur.</summary>
/// <param name="Files">Fichiers.</param>
/// <param name="Links">Liens symboliques : chemin, cible relative.</param>
public sealed record LinuxNetworkFolder(IReadOnlyList<LinuxNetworkFile> Files, IReadOnlyList<(string Path, string Target)> Links)
{
    public static LinuxNetworkFolder Empty { get; } = new([], []);

    public long Length => Files.Sum(f => f.Length);
}

/// <summary>Image Linux ouverte pour être servie par le réseau : ce qu'il faut envoyer, et le script iPXE qui la démarre.</summary>
public sealed class LinuxNetworkMedia : IDisposable
{
    /// <summary>Mémoire du système d'installation lui-même, en plus de ce qu'il télécharge.</summary>
    private const long SystemMemory = 1536L << 20;

    private readonly Iso9660Image _iso;
    private readonly string _path;
    private readonly DateTime _date;

    private LinuxNetworkMedia(string path, Iso9660Image iso, LinuxImageInfo image)
    {
        (_path, _iso, Image) = (path, iso, image);
        _date = File.GetLastWriteTimeUtc(path);
    }

    public LinuxImageInfo Image { get; }

    /// <summary>Taille de l'ISO.</summary>
    public long Length => new FileInfo(_path).Length;

    /// <summary>Chargeur signé de l'image, celui que Secure Boot reconnaît ; null s'il n'y en a pas.</summary>
    public string? Shim => new[] { "EFI/BOOT/BOOTX64.EFI", "EFI/BOOT/BOOTAA64.EFI" }.Select(Find).FirstOrDefault(p => p is not null);

    /// <summary>Ouvre une ISO.</summary>
    /// <exception cref="InvalidDataException">Le fichier n'est pas une ISO de Linux qui démarre par le réseau.</exception>
    public static LinuxNetworkMedia Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"ISO introuvable : {path}");
        }

        if (!Iso9660Image.IsIso(path) || LinuxImageProbe.Read(path) is not { } image)
        {
            throw new InvalidDataException("Ce fichier n'est pas l'ISO d'un système Linux.");
        }

        if (!LinuxNetworkBoot.IsSupported(image))
        {
            throw new InvalidDataException("Cette image ne démarre pas par le réseau.");
        }

        return Open(path, image);
    }

    /// <summary>Ouvre une ISO déjà reconnue.</summary>
    internal static LinuxNetworkMedia Open(string path, LinuxImageInfo image) => new(path, Iso9660Image.Open(path), image);

    /// <summary>Entrées du menu, prêtes pour iPXE.</summary>
    /// <exception cref="InvalidDataException">Aucun menu lisible.</exception>
    public IReadOnlyList<LinuxNetworkEntry> Entries(LinuxNetworkOptions options, string? nfs, LinuxNetworkMirror? mirror = null) =>
        LinuxNetworkBoot.Entries(Image, options, nfs, mirror) is { Count: > 0 } entries ? entries : throw new InvalidDataException("Aucune entrée du menu de l'image ne démarre un noyau.");

    /// <summary>Script iPXE de l'image.</summary>
    public string Script(string url, LinuxNetworkOptions options, string? nfs, LinuxNetworkMirror? mirror = null) =>
        LinuxNetworkScript.Write(Image.Name ?? "Linux", url, Entries(options, nfs, mirror), Shim, options);

    /// <summary>Mémoire à prévoir sur le poste, en octets.</summary>
    public long Memory(LinuxNetworkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var loaded = LinuxNetworkBoot.UsesNfs(Image, options.Source)
            ? 0
            : LinuxNetworkBoot.FilesOf(Image, options.Source) switch
            {
                LinuxNetworkFiles.WholeImage => Length,
                LinuxNetworkFiles.None => 0,
                _ => Image.Layers.Sum(l => l.Size),
            };
        return SystemMemory + loaded + (loaded / 10);
    }

    /// <summary>Vrai si le noyau et l'initrd du réseau sont à prendre ailleurs que dans l'image.</summary>
    public bool NeedsBootFiles => Image.Kind == LinuxImageKind.DebianInstaller && DebianBoot() is null;

    /// <summary>Fichiers servis par le web.</summary>
    /// <param name="url">Adresse servie, sans barre finale.</param>
    /// <param name="options">Choix de <c>deployment.pxe.linux</c>.</param>
    /// <param name="nfs">Partage <c>serveur:/dossier</c>, avec NFS.</param>
    /// <param name="bootFiles">Noyau et initrd du réseau de l'installeur Debian, quand <see cref="NeedsBootFiles"/>.</param>
    /// <param name="mirror">Miroir et proxy du preset, pour l'installeur Debian.</param>
    public LinuxNetworkFolder WebFolder(string url, LinuxNetworkOptions options, string? nfs, (string Kernel, string Initrd)? bootFiles = null, LinuxNetworkMirror? mirror = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var files = new Dictionary<string, LinuxNetworkFile>(StringComparer.Ordinal);
        void Add(LinuxNetworkFile file) => files.TryAdd(file.Path, file);

        IReadOnlyList<(string, string)> links = [];
        var kind = LinuxNetworkBoot.FilesOf(Image, options.Source);
        if (kind == LinuxNetworkFiles.WholeImage)
        {
            Add(new LinuxNetworkFile(LinuxNetworkBoot.ImageName, Length, _date, () => File.OpenRead(_path)));
        }
        else if (kind == LinuxNetworkFiles.Tree && !LinuxNetworkBoot.UsesNfs(Image, options.Source))
        {
            var tree = Tree();
            links = tree.Links;
            foreach (var file in tree.Files)
            {
                Add(file);
            }
        }

        if (Image.Kind == LinuxImageKind.DebianInstaller)
        {
            var (kernel, initrd) = bootFiles is { } given
                ? (Local(LinuxNetworkBoot.BootFolder + "/linux", given.Kernel), Local(LinuxNetworkBoot.BootFolder + "/initrd.gz", given.Initrd))
                : DebianBoot() is { } own
                    ? (FromImage(LinuxNetworkBoot.BootFolder + "/linux", own.Kernel), FromImage(LinuxNetworkBoot.BootFolder + "/initrd.gz", own.Initrd))
                    : throw new InvalidDataException("Noyau et initrd du réseau absents de l'image.");
            Add(kernel);
            Add(initrd);
            Add(Bytes(LinuxNetworkBoot.BootFolder + "/" + LinuxNetworkBoot.PayloadName, Payload()));
        }

        var entries = Entries(options, nfs, mirror);
        foreach (var path in entries.SelectMany(e => e.Initrds.Prepend(e.Kernel)).Append(Shim).OfType<string>().Where(p => !p.StartsWith(LinuxNetworkBoot.BootFolder + "/", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal))
        {
            if (!files.ContainsKey(path))
            {
                Add(FromImage(path, _iso.Find("/" + path) ?? throw new InvalidDataException($"{path}, que le menu de l'image nomme, est absent.")));
            }
        }

        files[LinuxNetworkScript.FileName] = Bytes(LinuxNetworkScript.FileName, Encoding.UTF8.GetBytes(LinuxNetworkScript.Write(Image.Name ?? "Linux", url, entries, Shim, options)));
        return new LinuxNetworkFolder(files.Values.OrderBy(f => f.Path, StringComparer.Ordinal).ToList(), links);
    }

    /// <summary>Tous les fichiers de l'image, pour un partage NFS ; vide si elle n'en a pas l'emploi.</summary>
    public LinuxNetworkFolder NfsFolder(LinuxNetworkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return LinuxNetworkBoot.UsesNfs(Image, options.Source) ? Tree() : LinuxNetworkFolder.Empty;
    }

    public void Dispose() => _iso.Dispose();

    private LinuxNetworkFolder Tree()
    {
        var files = new List<LinuxNetworkFile>();
        var links = new List<(string, string)>();
        foreach (var entry in _iso.Walk())
        {
            var path = entry.Path.TrimStart('/');
            if (entry.Kind == IsoEntryKind.File)
            {
                files.Add(FromImage(path, entry));
            }
            else if (entry.LinkTarget is { Length: > 0 } target && !target.StartsWith('/') && !Escapes(path, target))
            {
                links.Add((path, target));
            }
        }

        return new LinuxNetworkFolder(files, links);
    }

    /// <summary>Vrai si un lien sort de l'image.</summary>
    private static bool Escapes(string path, string target)
    {
        var depth = path.Count(c => c == '/');
        foreach (var part in target.Split('/'))
        {
            depth += part switch { ".." => -1, "." or "" => 0, _ => 1 };
            if (depth < 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Étapes jointes au support, à la place où l'installeur Debian les cherche, et le crochet qui les lance : sur le support, il est dans le
    /// premier initrd, que celui du réseau remplace.
    /// </summary>
    private byte[] Payload()
    {
        var files = _iso.Walk()
            .Where(e => e.Kind == IsoEntryKind.File && e.Path.TrimStart('/').StartsWith(LinuxMedia.PayloadFolder + "/", StringComparison.Ordinal))
            .Select(e =>
            {
                using var stream = _iso.OpenRead(e);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                return (Path: "cdrom/" + e.Path.TrimStart('/'), Content: copy.ToArray(), Mode: (e.Mode ?? 0x1A4) & 0xFFF);
            }).ToList();
        if (files.Any(f => f.Path == $"cdrom/{LinuxMedia.PayloadFolder}/{LinuxInstallPayload.Launcher}"))
        {
            files.Add((LinuxInstallPayload.DebianHook, Encoding.UTF8.GetBytes(LinuxShell.Template("install/hook.sh")), 0x1ED));
        }

        return InitrdArchive.Write(files);
    }

    /// <summary>Noyau et initrd du réseau livrés par certaines images (<c>install/netboot</c>).</summary>
    private (IsoEntry Kernel, IsoEntry Initrd)? DebianBoot()
    {
        var files = _iso.Walk().Where(e => e.Kind == IsoEntryKind.File && LinuxBootFolder(e.Path)).ToList();
        var kernel = files.FirstOrDefault(e => e.Name is "linux" or "vmlinuz");
        return kernel is not null && files.FirstOrDefault(e => e.Name == "initrd.gz" && Folder(e) == Folder(kernel)) is { } initrd ? (kernel, initrd) : null;

        static bool LinuxBootFolder(string path) => path.Contains("/netboot/", StringComparison.Ordinal) && !path.Contains("/gtk/", StringComparison.Ordinal) && !path.Contains("/xen/", StringComparison.Ordinal);
        static string Folder(IsoEntry entry) => entry.Path[..entry.Path.LastIndexOf('/')];
    }

    private string? Find(string path)
    {
        // Les noms de ce dossier changent de casse d'une distribution à l'autre.
        var current = string.Empty;
        foreach (var part in path.Split('/'))
        {
            if (_iso.Find("/" + current) is not { Kind: IsoEntryKind.Directory } || _iso.List("/" + current).FirstOrDefault(e => e.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } next)
            {
                return null;
            }

            current = next.Path.TrimStart('/');
        }

        return current;
    }

    private LinuxNetworkFile FromImage(string path, IsoEntry entry) => new(path, entry.Size, _date, () => _iso.OpenRead(entry));

    private static LinuxNetworkFile Local(string path, string file) => new(path, new FileInfo(file).Length, File.GetLastWriteTimeUtc(file), () => File.OpenRead(file));

    /// <summary>Petit fichier calculé : toujours renvoyé.</summary>
    private static LinuxNetworkFile Bytes(string path, byte[] content) => new(path, content.Length, DateTime.UtcNow, () => new MemoryStream(content, writable: false));
}
