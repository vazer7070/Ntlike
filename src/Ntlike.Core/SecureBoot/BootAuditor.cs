using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.SecureBoot.Sources;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.SecureBoot;

/// <summary>
/// Cherche les fichiers de démarrage d'un fichier, d'un dossier, d'une clé, d'une ISO, d'un WIM ou d'un serveur (tftp://, http://), sans montage ni
/// droits, images contenues comprises.
/// </summary>
public sealed partial class BootAuditor(BootFileReader? reader = null, IReadOnlyList<FirmwareTrust>? families = null)
{
    /// <summary>Un serveur donné sans fichier : noms que FOG et WDS servent.</summary>
    private static readonly string[] ServedFiles =
    [
        .. PxeBootFiles.FogAlternatives(PxeClientKind.UefiX64), "secureboot/snponly.efi", "secureboot/ipxe.efi", "secureboot-local/snponly.efi",
        .. PxeBootFiles.FogAlternatives(PxeClientKind.UefiArm64), "secureboot/arm64-efi/snponly.efi",
        @"boot\x64\wdsmgfw.efi", @"boot\x64\bootmgfw.efi",
    ];

    private readonly BootFileReader _reader = reader ?? new BootFileReader();

    internal BootFileReader Reader => _reader;

    public IReadOnlyList<FirmwareTrust> Families { get; } = families ?? FirmwareTrust.Families;

    /// <summary>Contrôle avec les certificats et les révocations d'un site, dont les PC font confiance à ces certificats.</summary>
    /// <param name="certificates">Fichiers .cer, .pem ou .esl.</param>
    /// <param name="revocations">Fichier dbx appliqué en plus, ou null.</param>
    /// <exception cref="IOException">Fichier absent ou illisible.</exception>
    public static BootAuditor Create(IEnumerable<string> certificates, string? revocations = null)
    {
        ArgumentNullException.ThrowIfNull(certificates);
        var forbidden = string.IsNullOrWhiteSpace(revocations) ? SignatureDatabase.Empty : SignatureDatabase.Read(File.ReadAllBytes(revocations));
        return new BootAuditor(new BootFileReader([.. certificates.SelectMany(SecureBoot.SiteCertificates.Read)]), [.. FirmwareTrust.Families.Select(f => f with { Trusted = [.. f.Trusted, BootAuthority.Site], Forbidden = f.Forbidden.With(forbidden) })]);
    }

    /// <summary>Lit une source.</summary>
    /// <param name="source">Chemin, ou adresse <c>http://</c>, <c>https://</c>, <c>tftp://</c>.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="IOException">Source absente ou illisible.</exception>
    public Task<BootAudit> ReadAsync(string source, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return Uri.TryCreate(source, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "tftp"
            ? ReadAddressAsync(new Uri(source), cancellationToken)
            : Task.Run(() => ReadPath(source, cancellationToken), cancellationToken);
    }

    /// <summary>Lit un fichier ou un dossier.</summary>
    /// <exception cref="IOException">Source absente ou illisible.</exception>
    public BootAudit ReadPath(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var scan = new Scan(this, cancellationToken);
        if (Directory.Exists(path))
        {
            scan.Folder(path);
        }
        else if (File.Exists(path))
        {
            scan.File(new FileSource(path), Path.GetFileName(path), null, isAsked: true);
        }
        else
        {
            throw new FileNotFoundException($"Introuvable : {path}", path);
        }

        return scan.Result(path);
    }

    private async Task<BootAudit> ReadAddressAsync(Uri address, CancellationToken cancellationToken)
    {
        var scan = new Scan(this, cancellationToken);
        var file = Uri.UnescapeDataString(address.AbsolutePath).TrimStart('/');
        if (address.Scheme != "tftp")
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new IOException(string.Create(CultureInfo.InvariantCulture, $"{address} : réponse {(int)response.StatusCode}."));
            }

            await using var content = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            scan.Add(null, file, content, isAsked: true);
            return scan.Result(address.ToString());
        }

        var network = new PxeProbeNetwork { TftpPort = address.Port > 0 ? address.Port : 69 };
        var error = string.Empty;
        foreach (var name in file.Length > 0 ? [file] : ServedFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var content = new MemoryStream();
            var result = await network.ReadTftpAsync(address.Host, name, content, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            if (result.Succeeded)
            {
                content.Position = 0;
                scan.Add(null, name, content, isAsked: file.Length > 0);
            }
            else if (result.TimedOut)
            {
                throw new IOException($"Aucune réponse TFTP de {address.Host}.");
            }
            else
            {
                error = result.Error!;
            }
        }

        return scan.IsEmpty && error.Length > 0 ? throw new IOException($"{address.Host} : {error}") : scan.Result(address.ToString());
    }

    private static bool IsLoader(string name) => LoaderName().IsMatch(name) && !IgnoredName().IsMatch(name);

    /// <summary>Fichier que le micrologiciel ouvre lui-même : chemin de secours d'un support, shim, chargeurs du réseau.</summary>
    private static bool IsFirst(string directory, BootFile file) =>
        file.IsShim
        || (directory.EndsWith("efi/boot", StringComparison.OrdinalIgnoreCase) ? FallbackName().IsMatch(file.Name) : NetworkName().IsMatch(file.Name));

    [GeneratedRegex(@"\.efi(\.|$)|^(vmlinuz|vmlinux|bzImage|linux|kernel|arm_Image|Image|wimboot)([-._].*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LoaderName();

    [GeneratedRegex(@"^(memtest|bootfix)|\.(cfg|conf|sig|sha256|txt|mui)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IgnoredName();

    [GeneratedRegex(@"^boot(x64|ia32|aa64|arm)\.efi$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FallbackName();

    [GeneratedRegex(@"^(wdsmgfw|bootmgfw)\.efi$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NetworkName();

    [GeneratedRegex(@"^(efisys.*\.bin|efi(boot)?\.img|efi)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FatName();

    [GeneratedRegex(@"\.(wim|esd|swm)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WimName();

    /// <summary>Image de démarrage d'une ISO de Windows, dans l'ISO ou dans son dossier.</summary>
    [GeneratedRegex(@"^(El Torito|efisys.*\.bin)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscImageName();

    /// <summary>« #1-3, 6 ».</summary>
    private static string Ranges(IEnumerable<int> indexes)
    {
        var parts = new List<string>();
        var start = 0;
        var last = 0;
        foreach (var index in indexes.Append(int.MaxValue))
        {
            if (index != last + 1 || start == 0)
            {
                if (start > 0)
                {
                    parts.Add(start == last ? Text(start) : $"{Text(start)}-{Text(last)}");
                }

                start = index;
            }

            last = index;
        }

        return "#" + string.Join(", ", parts);

        static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Lecture en cours d'une source.</summary>
    private sealed class Scan(BootAuditor owner, CancellationToken cancellationToken)
    {
        private const int MaxDepth = 3;

        private readonly List<Item> _items = [];
        private readonly List<string> _problems = [];
        private readonly HashSet<string> _unread = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Numéros des images où chaque contenu a déjà été lu : les éditions d'une image partagent leurs fichiers.</summary>
        private readonly Dictionary<string, List<int>> _shared = new(StringComparer.Ordinal);

        public bool IsEmpty => _items.Count == 0;

        /// <summary>Lit un fichier d'après son contenu ; <paramref name="source"/> est fermé.</summary>
        /// <param name="source">Contenu.</param>
        /// <param name="path">Nom ou chemin dans son contenant.</param>
        /// <param name="container">Contenant ; null à la racine.</param>
        /// <param name="isAsked">Fichier désigné par l'utilisateur : ne rien y trouver se dit.</param>
        /// <param name="depth">Images traversées.</param>
        /// <param name="isSpare">Image posée dans un dossier : elle attend de servir à une ISO, le micrologiciel ne l'ouvre pas.</param>
        public void File(ImageSource source, string path, Container? container, bool isAsked = false, int depth = 0, bool isSpare = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (source)
            {
                var name = FileName(path);
                var here = new Container(name, container) { IsSpare = isSpare };
                try
                {
                    var head = source.Read(0, (int)Math.Min(8, source.Length)).AsSpan();
                    if (head.StartsWith("MZ"u8))
                    {
                        Add(container, path, source.OpenRead(), isAsked);
                    }
                    else if (head.StartsWith("MSWIM"u8))
                    {
                        // Une image en plusieurs parties se dit une fois, par la première.
                        if (isAsked || !WimImage.IsLaterPart(source))
                        {
                            Wim(source, here, depth);
                        }
                    }
                    else if (Iso9660Image.IsIso(source) || UdfImage.Open(source) is not null)
                    {
                        Iso(source, isAsked ? null : here, depth);
                    }
                    else if (FatImage.Open(source) is { } fat)
                    {
                        foreach (var (inner, _, read) in fat.Files().Where(f => IsLoader(FileName(f.Path))))
                        {
                            using var content = new MemoryStream(read());
                            Add(here, inner, content, isInDiscImage: DiscImageName().IsMatch(name));
                        }
                    }
                    else if (isAsked)
                    {
                        throw new IOException($"{name} : ni fichier EFI, ni ISO, ni WIM.");
                    }
                }
                catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or EndOfStreamException)
                {
                    if (isAsked && depth == 0 && IsEmpty)
                    {
                        throw new IOException(ex.Message, ex);
                    }

                    Problem(here.Label, ex);
                }
            }
        }

        /// <summary>Dossier, clé ou volume de l'ordinateur ; un Windows installé ou monté n'est lu que là où sont ses fichiers de démarrage.</summary>
        public void Folder(string root)
        {
            if (Directory.Exists(Path.Combine(root, "Windows", "System32")))
            {
                foreach (var file in FileTree.Files(Path.Combine(root, "Windows", "Boot"), "*", recurse: true))
                {
                    One(root, file);
                }

                if (Path.Combine(root, "Windows", "System32", "Recovery", "Winre.wim") is var recovery && System.IO.File.Exists(recovery))
                {
                    One(root, recovery);
                }

                return;
            }

            foreach (var file in FileTree.Files(root, "*", recurse: true))
            {
                One(root, file);
            }
        }

        /// <summary>Ajoute un exécutable ; rien si le contenu n'en est pas un.</summary>
        public void Add(Container? container, string path, Stream content, bool isAsked = false, bool isInDiscImage = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            path = path.Replace('\\', '/');
            if (owner._reader.Read(content, path) is { } file && (file.IsEfi || isAsked))
            {
                var directory = path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : string.Empty;
                _items.Add(new Item(container, directory, file with { IsInDiscImage = isInDiscImage }, IsEntry(container, directory, file, isAsked)));
            }
            else if (isAsked)
            {
                _problems.Add($"{path} : ce n'est pas un fichier EFI.");
            }
        }

        public BootAudit Result(string source)
        {
            // Sans chargeur au nom connu (dossier d'iPXE ou de GRUB seul), chaque fichier qu'aucun shim n'ouvre est jugé comme le premier.
            if (!_items.Exists(i => i.IsEntry))
            {
                var first = _items.FindAll(i => IsStarted(i.Container, i.Directory) && Shim(i) is null);
                _items.ForEach(i => i.IsEntry = first.Contains(i));
            }

            // Les éditions qui ont les mêmes fichiers font une seule ligne : « install.wim #1-6 ».
            var rows = _items
                .Select(item =>
                {
                    var shim = Shim(item);
                    return new BootAuditRow
                    {
                        Place = Join(item.Container?.Label ?? string.Empty, item.Directory),
                        Files = [item.File],
                        Shim = shim?.Name,
                        IsEntry = item.IsEntry,
                        Results = [.. owner.Families.Select(f => f.Check(item.File, shim))],
                    };
                })
                .GroupBy(r => $"{r.Place}|{r.File.SignedBy}|{r.File.Level}|{r.File.Version}|{r.File.Architecture}|{r.IsEntry}|{string.Join('|', r.Results)}")
                .Select(g => g.First() with { Files = [.. g.Select(r => r.File)] });
            return new BootAudit { Source = source, Families = owner.Families, Rows = [.. rows.GroupBy(r => r.Place).SelectMany(p => p.OrderByDescending(r => r.IsEntry))], Problems = _problems };
        }

        /// <summary>Un fichier désigné seul est toujours jugé comme le premier.</summary>
        private static bool IsEntry(Container? container, string directory, BootFile file, bool isAsked) => isAsked || (IsStarted(container, directory) && IsFirst(directory, file));

        /// <summary>Dans une image de Windows, les fichiers de démarrage attendent d'être copiés : rien n'y démarre.</summary>
        private static bool IsStarted(Container? container, string directory) =>
            container is not { IsInImage: true } and not { IsSpare: true } && !directory.StartsWith("Windows/", StringComparison.OrdinalIgnoreCase);

        private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

        private static string Join(string first, string second) => first.Length == 0 ? second : second.Length == 0 ? first : $"{first} · {second}";

        private void One(string root, string file)
        {
            var name = Path.GetFileName(file);
            if (!WimName().IsMatch(name) && !FatName().IsMatch(name) && !IsLoader(name))
            {
                return;
            }

            try
            {
                File(new FileSource(file), Path.GetRelativePath(root, file).Replace('\\', '/'), null, isSpare: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Problem(name, ex);
            }
        }

        private void Iso(ImageSource source, Container? container, int depth)
        {
            var names = new List<(string Path, Func<ImageSource> Open)>();

            // Avec l'UDF, l'arborescence ISO 9660 ne sert pas : une image amorçable qui n'a que l'UDF peut n'en garder que les descripteurs.
            var udf = UdfImage.Open(source);
            using var iso = udf is null && Iso9660Image.IsIso(source) ? Iso9660Image.Open(source, leaveOpen: true) : null;
            if (udf is not null)
            {
                names.AddRange(udf.Files().Select(f => (f.Path, f.Open)));
            }
            else if (iso is not null)
            {
                names.AddRange(iso.Walk().Where(e => e.Kind == IsoEntryKind.File && !e.IsCompressed).Select(e => (e.Path.TrimStart('/'), (Func<ImageSource>)(() => new StreamImage(iso.OpenRead(e))))));
            }

            // Le micrologiciel démarre un CD par son image El Torito, une clé écrite avec l'ISO par efi\boot : les deux comptent.
            foreach (var boot in Iso9660Image.BootImagesOf(source).Where(b => b is { Platform: 0xEF, Bootable: true } && b.Offset < source.Length))
            {
                File(source.Slice(boot.Offset, source.Length - boot.Offset), "El Torito", container, depth: depth);
            }

            foreach (var (path, open) in names)
            {
                var name = FileName(path);
                if (IsLoader(name))
                {
                    using var file = open();
                    Add(container, path, file.OpenRead());
                }
                else if (depth < MaxDepth && WimName().IsMatch(name))
                {
                    File(open(), name, container, depth: depth + 1);
                }
            }
        }

        private void Wim(ImageSource source, Container container, int depth)
        {
            // La source est fermée par l'appelant : l'image la partage.
            var image = new WimImage(source);
            for (var index = 1; index <= image.Count; index++)
            {
                foreach (var file in image.Files(index, IsBootFolder))
                {
                    var name = FileName(file.Path);
                    var isRecovery = name.Equals("winre.wim", StringComparison.OrdinalIgnoreCase) && depth < MaxDepth;
                    if (!isRecovery && !(IsLoader(name) && file.Path.StartsWith("Windows/Boot/", StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var key = $"{container.Label}|{file.Path}|{Convert.ToHexString(file.Hash)}";
                    if (_shared.TryGetValue(key, out var known))
                    {
                        known.Add(index);
                        continue;
                    }

                    var indexes = _shared[key] = [index];
                    var content = image.Open(file);
                    var edition = container.IsInImage && image.Count == 1 ? container : container with { Indexes = indexes };
                    if (isRecovery)
                    {
                        File(content, "WinRE", edition, depth: depth + 1);
                    }
                    else
                    {
                        Add(edition, file.Path, content.OpenRead());
                    }
                }
            }

            static bool IsBootFolder(string path) =>
                path.Equals("Windows", StringComparison.OrdinalIgnoreCase)
                || path.Equals("Windows/Boot", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("Windows/Boot/", StringComparison.OrdinalIgnoreCase)
                || path.Equals("Windows/System32", StringComparison.OrdinalIgnoreCase)
                || path.Equals("Windows/System32/Recovery", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>shim du même dossier, sinon du même contenant, sinon de la source ; de la même architecture.</summary>
        private BootFile? Shim(Item item)
        {
            if (item.IsEntry || item.File.IsShim)
            {
                return null;
            }

            var shims = _items.Where(i => i.File.IsShim && i.File.Architecture == item.File.Architecture).ToList();
            return (shims.Find(i => ReferenceEquals(i.Container, item.Container) && i.Directory == item.Directory)
                ?? shims.Find(i => ReferenceEquals(i.Container, item.Container)) ?? shims.FirstOrDefault())?.File;
        }

        private void Problem(string label, Exception exception)
        {
            if (_unread.Add(label))
            {
                _problems.Add($"{label} : {exception.Message}");
            }
        }

        private sealed class Item(Container? container, string directory, BootFile file, bool isEntry)
        {
            public Container? Container => container;

            public string Directory => directory;

            public BootFile File => file;

            public bool IsEntry { get; set; } = isEntry;
        }
    }

    /// <summary>Image qui contient les fichiers, elle-même dans une autre.</summary>
    private sealed record Container(string Name, Container? Parent)
    {
        /// <summary>Numéros des images d'un WIM ; complétés pendant la lecture.</summary>
        public List<int>? Indexes { get; init; }

        public bool IsSpare { get; init; }

        public bool IsInImage => Indexes is not null || Parent?.IsInImage == true;

        public string Label => (Parent is null ? string.Empty : Parent.Label + " · ") + Name + (Indexes is null ? string.Empty : " " + Ranges(Indexes));
    }

    /// <summary>Flux où l'on se déplace, vu comme une image.</summary>
    private sealed class StreamImage(Stream stream) : ImageSource
    {
        private readonly Lock _lock = new();

        public override long Length => stream.Length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            lock (_lock)
            {
                stream.Position = offset;
                stream.ReadExactly(buffer);
            }
        }

        protected override void Dispose(bool disposing) => stream.Dispose();
    }
}
