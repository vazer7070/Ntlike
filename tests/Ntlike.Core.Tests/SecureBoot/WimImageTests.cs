using System.Security.Cryptography;
using Ntlike.Core.Linux.Images.FileSystems;
using Ntlike.Core.SecureBoot.Sources;
using MemorySource = Ntlike.Core.Tests.Linux.Images.ImageFileSystemTests.MemorySource;

namespace Ntlike.Core.Tests.SecureBoot;

public class WimImageTests
{
    public static TheoryData<string> Samples() =>
        [.. (Environment.GetEnvironmentVariable("NTLIKE_WIM_FILES") ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Concat(new[] { "lzx", "lzx-100", "lzx-1M", "xpress", "none" }.Select(n => Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", n + ".wim")))];

    /// <summary>Images écrites par wimlib : chaque fichier est contrôlé par l'empreinte que l'image en garde.</summary>
    [Theory]
    [MemberData(nameof(Samples))]
    public void Every_file_is_read_whole(string path)
    {
        using var image = new WimImage(new FileSource(path));
        var count = 0;
        for (var index = 1; index <= image.Count; index++)
        {
            foreach (var file in image.Files(index))
            {
                using var content = image.Open(file);
#pragma warning disable CA5350 // SHA-1 : empreinte des fichiers d'un WIM.
                var hash = SHA1.HashData(content.OpenRead());
#pragma warning restore CA5350
                Assert.Equal(file.Size == 0 ? "DA39A3EE5E6B4B0D3255BFEF95601890AFD80709" : Convert.ToHexString(file.Hash), Convert.ToHexString(hash));
                count++;
            }
        }

        Assert.True(count > 3);
    }

    [Fact]
    public void Folders_are_filtered_and_an_image_inside_another_is_read()
    {
        using var image = new WimImage(new FileSource(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "nested.wim")));

        Assert.Empty(image.Files(1, p => p != "Windows"));
        var recovery = Assert.Single(image.Files(1), f => f.Path == "Windows/System32/Recovery/Winre.wim");
        using var inner = new WimImage(image.Open(recovery));
        Assert.Contains(inner.Files(1), f => f.Path == "Windows/Boot/EFI/bootmgfw.efi");
    }

    [Fact]
    public void Damaged_images_are_refused_without_a_crash()
    {
        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "lzx.wim"));
        var random = new Random(3);
        for (var i = 0; i < 300; i++)
        {
            var changed = content.ToArray();
            for (var n = 0; n < 3; n++)
            {
                changed[random.Next(changed.Length)] = (byte)random.Next(256);
            }

            try
            {
                using var image = new WimImage(new MemorySource(changed));
                foreach (var file in image.Files(1))
                {
                    using var source = image.Open(file);
                    source.Read(0, (int)Math.Min(source.Length, 1 << 20));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException)
            {
                // Refus attendu.
            }
        }
    }

    [Fact]
    public void Solid_images_are_named_as_such()
    {
        var content = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "lzx.wim"));
        content[18] = 8;

        Assert.Contains("compression solide", Assert.Throws<NotSupportedException>(() => new WimImage(new MemorySource(content))).Message, StringComparison.Ordinal);
    }
}
