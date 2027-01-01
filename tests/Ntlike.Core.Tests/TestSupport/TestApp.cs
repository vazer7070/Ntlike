using System.IO.Compression;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Paquets d'applications réduits à leur manifeste.</summary>
internal static class TestApp
{
    /// <param name="manifest">Chemin du manifeste dans le paquet.</param>
    /// <param name="name">Nom écrit dans <c>Identity</c>.</param>
    public static byte[] Package(string manifest, string name)
    {
        using var file = new MemoryStream();
        using (var package = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(package.CreateEntry(manifest).Open());
            writer.Write($"<?xml version=\"1.0\" encoding=\"utf-8\"?><P xmlns=\"http://schemas.microsoft.com/appx\"><Identity Name=\"{name}\" Publisher=\"CN=Essai\" Version=\"1.0.0.0\" /></P>");
        }

        return file.ToArray();
    }
}
