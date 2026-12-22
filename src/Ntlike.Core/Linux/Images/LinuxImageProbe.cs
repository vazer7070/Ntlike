using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Linux.Images;

/// <summary>
/// Reconnaît une image Linux en lisant quelques secteurs, sans montage, sans programme externe et sans droits. Rend null pour tout le
/// reste : une ISO de Windows, dont l'arborescence ISO 9660 ne montre qu'un README.TXT, suit son chemin habituel.
/// </summary>
/// <remarks>Lecteur réduit au prototype ; le lecteur complet (Rock Ridge, Joliet, El Torito) est celui de l'équipe « disk ».</remarks>
public static class LinuxImageProbe
{
    private const int Sector = 2048;

    /// <summary>Image reconnue dans le fichier, ou null.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static LinuxImageInfo? Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, Sector, FileOptions.RandomAccess);
        Span<byte> head = stackalloc byte[4];
        if (file.Length < 4)
        {
            return null;
        }

        file.ReadExactly(head);
        if (head.SequenceEqual("hsqs"u8))
        {
            return new LinuxImageInfo { Kind = LinuxImageKind.RootFileSystem, Layers = [new LinuxLayer(Path.GetFileNameWithoutExtension(path), 0, file.Length)] };
        }

        return Volume.Open(file) is { } volume ? Identify(volume) : null;
    }

    private static LinuxImageInfo? Identify(Volume volume)
    {
        var info = volume.ReadText(".disk/info");
        var (name, version) = Parse(info);
        if (volume.List("casper") is { Count: > 0 } casper)
        {
            var layers = casper
                .Where(e => e.Name.EndsWith(".squashfs", StringComparison.OrdinalIgnoreCase))
                .Select(e => new LinuxLayer(Path.GetFileNameWithoutExtension(e.Name), (long)e.Extent * Sector, e.Size))
                .OrderBy(l => l.Name, StringComparer.Ordinal)
                .ToList();
            return new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Debian, Name = name, Version = version, Label = volume.Label, Layers = layers };
        }

        if (volume.List("live") is { Count: > 0 } live && live.Any(e => e.Name.StartsWith("filesystem", StringComparison.OrdinalIgnoreCase)))
        {
            return new LinuxImageInfo { Kind = LinuxImageKind.DebianLive, Family = LinuxFamily.Debian, Name = name, Version = version, Label = volume.Label };
        }

        if (volume.List("images").Any(e => string.Equals(e.Name, "install.img", StringComparison.OrdinalIgnoreCase)))
        {
            return new LinuxImageInfo { Kind = LinuxImageKind.Anaconda, Family = LinuxFamily.RedHat, Label = volume.Label };
        }

        if (volume.List("LiveOS").Count > 0)
        {
            return new LinuxImageInfo { Kind = LinuxImageKind.LiveOs, Family = LinuxFamily.RedHat, Label = volume.Label };
        }

        if (volume.List("arch").Count > 0)
        {
            return new LinuxImageInfo { Kind = LinuxImageKind.Archiso, Family = LinuxFamily.Arch, Label = volume.Label };
        }

        return info is not null && volume.List("dists").Count > 0
            ? new LinuxImageInfo { Kind = LinuxImageKind.DebianInstaller, Family = LinuxFamily.Debian, Name = name, Version = version, Label = volume.Label }
            : null;
    }

    /// <summary><c>Ubuntu-Server 26.04.1 LTS "Resolute Raccoon" - Release amd64 (20260826)</c>.</summary>
    private static (string? Name, string? Version) Parse(string? info)
    {
        if (string.IsNullOrWhiteSpace(info))
        {
            return (null, null);
        }

        var text = info.Split('"')[0].Trim();
        return (text, text.Split(' ').FirstOrDefault(w => w.Length > 0 && char.IsAsciiDigit(w[0])));
    }

    private sealed record Entry(string Name, uint Extent, long Size, bool IsDirectory);

    /// <summary>Volume ISO 9660, noms Joliet s'il y en a.</summary>
    private sealed class Volume
    {
        private readonly FileStream _file;
        private readonly Entry _root;
        private readonly bool _joliet;

        private Volume(FileStream file, Entry root, string label, bool joliet)
        {
            (_file, _root, Label, _joliet) = (file, root, label, joliet);
        }

        public string Label { get; }

        public static Volume? Open(FileStream file)
        {
            var sector = new byte[Sector];
            byte[]? primary = null, joliet = null;
            for (var number = 16; number < 64; number++)
            {
                if ((number + 1L) * Sector > file.Length)
                {
                    break;
                }

                file.Position = (long)number * Sector;
                file.ReadExactly(sector);
                if (!sector.AsSpan(1, 5).SequenceEqual("CD001"u8) || sector[0] == 255)
                {
                    break;
                }

                if (sector[0] == 1)
                {
                    primary ??= (byte[])sector.Clone();
                }
                else if (sector[0] == 2 && sector[88] == '%' && sector[89] == '/')
                {
                    joliet ??= (byte[])sector.Clone();
                }
            }

            if (primary is null)
            {
                return null;
            }

            var label = Encoding.ASCII.GetString(primary, 40, 32).Trim();
            var descriptor = joliet ?? primary;
            return new Volume(file, ReadEntry(descriptor.AsSpan(156, 34), joliet is not null), label, joliet is not null);
        }

        public IReadOnlyList<Entry> List(string path) => Find(path) is { IsDirectory: true } directory ? Children(directory) : [];

        public string? ReadText(string path)
        {
            if (Find(path) is not { IsDirectory: false } entry)
            {
                return null;
            }

            var data = new byte[Math.Min(entry.Size, 4096)];
            _file.Position = (long)entry.Extent * Sector;
            _file.ReadExactly(data);
            return Encoding.UTF8.GetString(data).Trim();
        }

        private Entry? Find(string path)
        {
            var entry = _root;
            foreach (var part in path.Split('/'))
            {
                if (!entry.IsDirectory || Children(entry).FirstOrDefault(e => string.Equals(e.Name, part, StringComparison.OrdinalIgnoreCase)) is not { } child)
                {
                    return null;
                }

                entry = child;
            }

            return entry;
        }

        private List<Entry> Children(Entry directory)
        {
            var data = new byte[Math.Min(directory.Size, 4 * 1024 * 1024)];
            _file.Position = (long)directory.Extent * Sector;
            _file.ReadExactly(data);
            var entries = new List<Entry>();
            for (var offset = 0; offset < data.Length;)
            {
                int length = data[offset];
                if (length == 0)
                {
                    // Aucun enregistrement ne chevauche deux secteurs.
                    offset = ((offset / Sector) + 1) * Sector;
                    continue;
                }

                var entry = ReadEntry(data.AsSpan(offset, length), _joliet);
                offset += length;
                if (entry.Name.Length > 0)
                {
                    // Un fichier de plus de 4 Gio occupe plusieurs enregistrements consécutifs de même nom.
                    if (entries.Count > 0 && entries[^1] is { IsDirectory: false } last && last.Name == entry.Name)
                    {
                        entries[^1] = last with { Size = last.Size + entry.Size };
                    }
                    else
                    {
                        entries.Add(entry);
                    }
                }
            }

            return entries;
        }

        private static Entry ReadEntry(ReadOnlySpan<byte> record, bool joliet)
        {
            var nameLength = record[32];
            var raw = record.Slice(33, nameLength);
            var name = nameLength == 1 && raw[0] <= 1
                ? string.Empty
                : (joliet ? Encoding.BigEndianUnicode : Encoding.ASCII).GetString(raw).Split(';')[0].TrimEnd('.');
            return new Entry(name, BinaryPrimitives.ReadUInt32LittleEndian(record[2..]), BinaryPrimitives.ReadUInt32LittleEndian(record[10..]), (record[25] & 2) != 0);
        }
    }
}
