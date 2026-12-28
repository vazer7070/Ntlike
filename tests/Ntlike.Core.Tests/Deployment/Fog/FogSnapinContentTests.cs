using System.IO.Compression;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Contenu réel des paquets zip des snapins.</summary>
public sealed class FogSnapinContentTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public async Task WholeFolder_IsPacked_WithTheNamesTheAgentReads()
    {
        var installer = Write("Outil/setup.exe", "programme");
        Write("Outil/données/langue.txt", "fr");
        Directory.CreateDirectory(_temp.Combine("Outil", "vide"));
        var package = Package(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = installer, CopyWholeFolder = true });

        using var content = Find(package, installer)!;
        await content.SaveAsync(_temp.Combine("outil.zip"), null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(_temp.Combine("outil.zip"));
        Assert.Equal(["Files/données/langue.txt", "Files/setup.exe", "Files/vide/", "ntlike-install.cmd", "ntlike-install.ps1"], zip.Entries.Select(e => e.FullName));
        Assert.Equal("programme", Text(zip, "Files/setup.exe"));
        Assert.All(zip.Entries, e => Assert.Equal(new DateTime(2020, 1, 1), e.LastWriteTime.DateTime));
    }

    [Fact]
    public async Task SameContent_GivesTheSameFile()
    {
        var installer = Write("setup.exe", "version 1");
        var item = new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = installer };
        var names = new List<string>();
        foreach (var (text, arguments) in new[] { ("version 1", "/S"), ("version 1", "/S"), ("version 2", "/S"), ("version 2", "/Q") })
        {
            Write("setup.exe", text);
            item.Arguments = arguments;
            using var content = Find(Package(item), installer)!;
            names.Add(content.FileName);
            await content.SaveAsync(_temp.Combine(names.Count + ".zip"), null, CancellationToken.None);
        }

        Assert.Equal(names[0], names[1]);
        Assert.Equal(3, names.Distinct().Count());
        Assert.All(names, n => Assert.Matches("^Outil-[0-9a-f]{12}\\.zip$", n));
        Assert.Equal(File.ReadAllBytes(_temp.Combine("1.zip")), File.ReadAllBytes(_temp.Combine("2.zip")));
    }

    [Fact]
    public async Task ExistingPackage_IsKeptOrCompleted()
    {
        var installer = Write("setup.exe", "programme");
        var item = new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = installer, Arguments = "/S" };
        var path = _temp.Combine("Snapins", "Outil.zip");
        await SaveAsync(Package(item), installer, path);
        File.SetLastWriteTimeUtc(path, new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // Même contenu : le fichier n'est pas réécrit.
        await SaveAsync(Package(item), installer, path);
        Assert.Equal(2001, File.GetLastWriteTimeUtc(path).Year);

        // Installateur disparu : il est repris du paquet, avec les nouveaux arguments.
        File.Delete(installer);
        item.Arguments = "/Q";
        await SaveAsync(Package(item), installer, path);
        using (var zip = ZipFile.OpenRead(path))
        {
            Assert.Equal("programme", Text(zip, "Files/setup.exe"));
            Assert.Contains("'/Q'", Text(zip, "ntlike-install.ps1"), StringComparison.Ordinal);
        }

        // Le paquet d'un autre fichier d'installation ne sert pas.
        item.Source = _temp.Combine("autre.exe");
        Assert.Null(Find(Package(item), item.Source, previous: path));
        Assert.Empty(Directory.GetFiles(_temp.Combine("Snapins"), "*.tmp"));
    }

    [Fact]
    public async Task BrokenPackage_IsMadeAgain()
    {
        var installer = Write("setup.exe", "programme");
        var path = Write("Outil.zip", "PK coupé");

        await SaveAsync(Package(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = installer }), installer, path);

        using var zip = ZipFile.OpenRead(path);
        Assert.Equal(3, zip.Entries.Count);
    }

    [Fact]
    public async Task Secrets_AreInAFileOfTheOwnerOnly()
    {
        var installer = Write("setup.exe", "programme");
        var package = Package(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = installer, SecretArguments = SecretValue.FromPlain("/cle=1234") });
        var path = _temp.Combine("Outil.zip");

        using (var content = Find(package, installer, secret: "/cle=1234")!)
        {
            await content.SaveAsync(path, null, CancellationToken.None);
        }

        using (var zip = ZipFile.OpenRead(path))
        {
            Assert.Equal("/cle=1234", Text(zip, Assert.Single(zip.Entries, e => e.FullName.StartsWith("Scripts/Secrets/", StringComparison.Ordinal)).FullName));
        }

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Fact]
    public async Task MissingInstaller_StopsALocalFileOnly()
    {
        var absent = _temp.Combine("absent.exe");
        Assert.Null(Find(Package(new SoftwareItem { Name = "Local", Kind = SoftwareKind.Exe, Source = absent }), absent));

        var online = Package(new SoftwareItem { Name = "En ligne", Kind = SoftwareKind.Exe, Source = "https://exemple.invalid/outil.exe", Embed = true });
        var lines = new List<string>();
        await new FogSnapinPackAction(new FogSnapinPackJob(online, null), "x").WriteAsync(static _ => null, _temp.Combine("En-ligne.zip"), lines.Add);
        Assert.Equal("« En ligne » : installateur non récupéré, le poste le téléchargera.", Assert.Single(lines));

        // Une commande seule n'a pas d'installateur.
        using var command = Find(Package(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command, Arguments = "ipconfig /flushdns" }), null)!;
        Assert.False(command.IsMissingInstaller);
    }

    [Fact]
    public async Task DamagedDownload_IsNotPacked_ButAPreviewOnlyLooksAtItsSize()
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("programme"u8));
        var online = Package(new SoftwareItem { Name = "En ligne", Kind = SoftwareKind.Exe, Source = "https://exemple.invalid/outil.exe", Embed = true, Sha256 = hash });
        var folder = _temp.Combine("cache");
        var installer = Write("cache/outil.exe", "abîmé");
        Write("cache.pret", "1");
        var lines = new List<string>();

        Assert.Equal(new FileInfo(installer).Length, FogSnapinContent.InstallerSize(online, new FogSnapinSources(null, folder, null)));
        await PackAsync();
        Assert.Contains("installateur non récupéré", Assert.Single(lines));

        File.WriteAllText(installer, "programme");
        await PackAsync();
        Assert.Single(lines);

        Task PackAsync() => new FogSnapinPackAction(new FogSnapinPackJob(online, null), "x").WriteAsync(_ => folder, _temp.Combine("En-ligne.zip"), lines.Add);
    }

    private static FogSnapinPackage Package(SoftwareItem item) => Assert.Single(FogSnapinPackage.List(Deploy.Global(Deploy.Preset(p => p.PostSetup.Software.Add(item)))));

    private static FogSnapinContent? Find(FogSnapinPackage package, string? source, string? secret = null, string? previous = null) =>
        FogSnapinContent.Find(package, secret, new FogSnapinSources(source, null, previous), CancellationToken.None);

    private static async Task SaveAsync(FogSnapinPackage package, string source, string path)
    {
        using var content = Find(package, source, previous: path)!;
        await content.SaveAsync(path, null, CancellationToken.None);
    }

    private static string Text(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private string Write(string path, string content)
    {
        var file = _temp.Combine(path.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }
}
