using Ntlike.Core.Inventory;

namespace Ntlike.Core.Tests.Inventory;

public sealed class IndirectStringResolverTests : IDisposable
{
    private const int French = 0x040C;
    private const int English = 0x0409;

    private readonly TemporaryFolder _image = new();

    public void Dispose() => _image.Dispose();

    [Fact]
    public void String_IsLookedForInTheLanguagesOfTheImage_ThenInEnglish_ThenInTheFile()
    {
        _image.Write(@"Windows\System32\x.dll", PeBuilder.Build(true, (English, 1, "file 1"), (English, 2, "file 2"), (English, 300, "file 300")));
        _image.Write(@"Windows\System32\fr-FR\x.dll.mui", PeBuilder.Build(true, (French, 1, "texte 1")));
        _image.Write(@"Windows\System32\en-US\x.dll.mui", PeBuilder.Build(false, (English, 1, "text 1"), (English, 2, "text 2")));
        using var resolver = Create("fr-FR");

        Assert.Equal("texte 1", resolver.Resolve(@"@%SystemRoot%\System32\x.dll,-1"));
        Assert.Equal("text 2", resolver.Resolve(@"@%systemroot%\system32\X.DLL,-2"));
        Assert.Equal("file 300", resolver.Resolve(@"@C:\Windows\System32\x.dll,-300"));
        Assert.Equal("texte 1", resolver.Resolve("@x.dll,-1"));
        Assert.Null(resolver.Resolve("@x.dll,-4"));
        Assert.Null(resolver.Resolve("@absent.dll,-1"));
        Assert.Equal("par défaut", resolver.Resolve("@absent.dll,-1;par défaut"));
    }

    [Fact]
    public void File_WithSeveralLanguages_GivesThatOfTheImage()
    {
        _image.Write(@"Windows\System32\x.dll", PeBuilder.Build(true, (English, 1, "text"), (French, 1, "texte")));
        using var french = Create("fr-FR");
        using var german = Create("de-DE");

        Assert.Equal("texte", french.Resolve("@x.dll,-1"));
        Assert.Equal("text", german.Resolve("@x.dll,-1"));
    }

    [Fact]
    public void TaskText_MayContainSeveralReferences()
    {
        _image.Write(@"Windows\System32\x.dll", PeBuilder.Build(true, (English, 1, "Un"), (English, 2, "Deux")));
        using var resolver = Create("fr-FR");

        Assert.Equal("Un et Deux", resolver.Resolve(@"$(@%SystemRoot%\system32\x.dll,-1) et $(@%systemroot%\system32\x.dll, -2)"));
        Assert.Null(resolver.Resolve(@"$(@%SystemRoot%\system32\x.dll,-9)"));
    }

    [Fact]
    public void DriverText_ComesFromTheLanguageFileThenTheInfThenTheDefault()
    {
        _image.Write(@"Windows\System32\DriverStore\fr-FR\acpi.inf_loc", "[Strings]\r\nACPI.SvcDesc=\"Pilote ACPI Microsoft\"\r\n");
        _image.Write(@"Windows\INF\acpi.inf", "[Strings]\r\nACPI.SvcDesc=\"Microsoft ACPI Driver\"\r\nAutre=\"Other; text, two\"\r\n");
        using var resolver = Create("fr-FR");

        Assert.Equal("Pilote ACPI Microsoft", resolver.Resolve("@acpi.inf,%ACPI.SvcDesc%;défaut"));
        Assert.Equal("Other; text, two", resolver.Resolve("@acpi.inf,%autre%;défaut"));
        Assert.Equal("défaut", resolver.Resolve("@acpi.inf,%absent%;défaut"));
    }

    [Theory]
    [InlineData("Texte ordinaire", "Texte ordinaire")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    [InlineData("@", null)]
    [InlineData("@x.dll", null)]
    [InlineData(@"@..\..\etc\passwd,-1", null)]
    public void OtherTexts(string? text, string? expected)
    {
        using var resolver = Create("fr-FR");

        Assert.Equal(expected, resolver.Resolve(text));
    }

    [Fact]
    public void DamagedFile_GivesNothing()
    {
        var file = PeBuilder.Build(true, (English, 1, "texte"), (English, 40, "autre"));
        var random = new Random(42);
        for (var run = 0; run < 300; run++)
        {
            var damaged = (byte[])file.Clone();
            for (var i = 0; i < 12; i++)
            {
                damaged[2 + random.Next(damaged.Length - 2)] = (byte)random.Next(256);
            }

            _image.Write(@"Windows\System32\x.dll", run % 3 == 0 ? damaged[..random.Next(damaged.Length)] : damaged);
            using var resolver = Create("fr-FR");
            _ = resolver.Resolve("@x.dll,-1");
            _ = resolver.Resolve("@x.dll,-40");
        }
    }

    [Theory]
    [InlineData(@"%SystemRoot%\System32\x.dll", @"Windows\System32\x.dll")]
    [InlineData(@"%ProgramFiles%\A\b.dll", @"Program Files\A\b.dll")]
    [InlineData(@"%ProgramFiles(x86)%\A\b.dll", @"Program Files (x86)\A\b.dll")]
    [InlineData(@"\SystemRoot\System32\drivers\x.sys", @"Windows\System32\drivers\x.sys")]
    [InlineData(@"\??\C:\Outils\x.sys", @"Outils\x.sys")]
    [InlineData(@"X:\Windows\SystemApps\A\AppxManifest.xml", @"Windows\SystemApps\A\AppxManifest.xml")]
    [InlineData(@"%APPDATA%\x.dll", null)]
    [InlineData(@"C:\..\x.dll", null)]
    public void WindowsPath_BecomesAPathOfTheImage(string path, string? expected) =>
        Assert.Equal(expected, IndirectStringResolver.ToImagePath(path));

    private IndirectStringResolver Create(params string[] languages) => new(new ImageFileTree(_image.Path), languages);
}
