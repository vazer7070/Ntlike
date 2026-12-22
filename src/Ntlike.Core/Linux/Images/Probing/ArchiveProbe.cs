using System.Formats.Tar;
using Ntlike.Core.Linux.Images.FileSystems;

namespace Ntlike.Core.Linux.Images.Probing;

/// <summary>Reconnaît l'archive d'un système racine en la parcourant une fois, sans rien écrire.</summary>
internal static class ArchiveProbe
{
    private static readonly string[] Releases = ["/usr/lib/os-release", "/etc/os-release"];

    /// <param name="path">Archive, compressée ou non.</param>
    /// <param name="progress">Avancement, de 0 à 1.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static LinuxImageInfo? Read(string path, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 128 * 1024);
        using var content = TarRoot.Decompress(file);
        if (content is null && !IsTar(file))
        {
            return null;
        }

        var found = new SmallRoot();
        var isRoot = false;
        var isWsl = path.EndsWith(".wsl", StringComparison.OrdinalIgnoreCase);
        using var reader = new TarReader(content ?? file, leaveOpen: true);
        for (var count = 0; ; count++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TarEntry? entry;
            try
            {
                entry = TarEntries.Next(reader);
            }
            catch (Exception ex) when (count == 0 && ex is InvalidDataException or EndOfStreamException)
            {
                // Fichier compressé qui n'est pas une archive.
                return null;
            }

            if (entry is null)
            {
                break;
            }

            if (count % 64 == 0)
            {
                progress?.Report((double)file.Position / Math.Max(1, file.Length));
            }

            if (TarRoot.Normalize(entry.Name) is not { } name)
            {
                continue;
            }

            isRoot |= name is "/etc/passwd" or "/usr/bin" or "/etc/os-release" or "/var/lib/dpkg/status";
            isWsl |= name == "/etc/wsl-distribution.conf";
            if (entry is { EntryType: TarEntryType.RegularFile or TarEntryType.V7RegularFile, DataStream: { } data })
            {
                if (Releases.Contains(name) && entry.Length < 65536)
                {
                    found.Add("/etc/os-release", data, (int)entry.Length);
                }
                else if (!found.HasProgram && entry.Length > 20 && (name.StartsWith("/usr/bin/", StringComparison.Ordinal) || name.StartsWith("/bin/", StringComparison.Ordinal)))
                {
                    found.AddProgram(data);
                }
            }

            if (found.IsComplete)
            {
                break;
            }
        }

        return isRoot || found.IsComplete
            ? RootIdentity.Describe(
                new LinuxImageInfo
                {
                    Kind = LinuxImageKind.RootFileSystem,
                    Edition = isWsl ? "wsl" : null,
                    Layers = [new LinuxLayer(NameOf(path), 0, file.Length) { Format = LinuxLayerFormat.Archive }],
                },
                found)
            : null;
    }

    /// <summary>Nom d'un fichier sans ses extensions.</summary>
    public static string NameOf(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var extension in new[] { ".gz", ".xz", ".zst", ".tgz", ".txz", ".tzst", ".tar", ".wsl", ".squashfs", ".sfs", ".erofs", ".img" })
        {
            name = name.Length > extension.Length && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : name;
        }

        return name;
    }

    private static bool IsTar(Stream file)
    {
        var head = new byte[512];
        var count = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        file.Position = 0;
        return count == head.Length && head.AsSpan(257, 5).SequenceEqual("ustar"u8);
    }

    /// <summary>Les deux fichiers retenus au passage, vus comme un système.</summary>
    private sealed class SmallRoot : LinuxRoot
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        public bool HasProgram => _files.ContainsKey("/bin/sh");

        public bool IsComplete => _files.Count == 2;

        public void Add(string path, Stream data, int length)
        {
            var content = new byte[length];
            data.ReadExactly(content);
            _files[path] = content;
        }

        public void AddProgram(Stream data)
        {
            var head = new byte[21];
            if (data.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && head.AsSpan().StartsWith("\u007fELF"u8))
            {
                _files["/bin/sh"] = head;
            }
        }

        protected override LinuxEntry? FindDirect(string path) =>
            _files.TryGetValue(path, out var data) ? new LinuxEntry(path, LinuxEntryType.File, data.Length) : _files.Keys.Any(k => k.StartsWith(path + "/", StringComparison.Ordinal)) ? new LinuxEntry(path, LinuxEntryType.Directory, 0) : null;

        protected override IReadOnlyList<LinuxEntry> ListDirect(string directory) => [];

        protected override Stream OpenDirect(string path) => new MemoryStream(_files[path], writable: false);
    }
}
