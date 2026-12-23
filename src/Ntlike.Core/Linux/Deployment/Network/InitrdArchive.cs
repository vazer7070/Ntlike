using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>Archive cpio (« newc ») ajoutée à un initrd : le noyau la déplie par-dessus la précédente.</summary>
public static class InitrdArchive
{
    /// <summary>Écrit une archive compressée ; les dossiers parents sont ajoutés, tout appartient à root.</summary>
    /// <param name="files">Chemin sans barre initiale, contenu, droits.</param>
    public static byte[] Write(IEnumerable<(string Path, byte[] Content, uint Mode)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            var position = 0L;
            var number = 1;
            var folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, content, mode) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                for (var at = path.IndexOf('/', StringComparison.Ordinal); at > 0; at = path.IndexOf('/', at + 1))
                {
                    if (folders.Add(path[..at]))
                    {
                        Entry(path[..at], [], 0x41ED);
                    }
                }

                Entry(path, content, 0x8000 | (mode & 0xFFF));
            }

            number = 0;
            Entry("TRAILER!!!", [], 0);

            void Entry(string name, byte[] content, uint mode)
            {
                var bytes = Encoding.UTF8.GetBytes(name + "\0");
                var header = string.Concat(new[] { (uint)number++, mode, 0u, 0u, 1u, 0u, (uint)content.Length, 0u, 0u, 0u, 0u, (uint)bytes.Length, 0u }
                    .Select(v => v.ToString("X8", CultureInfo.InvariantCulture)));
                Put(Encoding.ASCII.GetBytes("070701" + header));
                Put(bytes);
                Pad();
                Put(content);
                Pad();
            }

            void Put(byte[] data)
            {
                gzip.Write(data);
                position += data.Length;
            }

            void Pad() => Put(new byte[(4 - (position % 4)) % 4]);
        }

        return output.ToArray();
    }
}
