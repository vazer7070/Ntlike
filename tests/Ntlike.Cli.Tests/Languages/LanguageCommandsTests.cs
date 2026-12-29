using System.Text.Json;
using Ntlike.Cli.Tests.TestSupport;
using Xunit;

namespace Ntlike.Cli.Tests.Languages;

/// <summary><c>ntlike languages</c> : listes, sources reconnues et téléchargement.</summary>
public sealed class LanguageCommandsTests : IDisposable
{
    private readonly CliTestHost _host = new() { Width = 400 };
    private readonly TemporaryDirectory _folder = new();

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void List_GivesNameKindAndFeatures()
    {
        var languages = Json("languages", "list", "--build", "26100", "--json");

        var french = languages.Single(l => l.GetProperty("tag").GetString() == "fr-FR");
        Assert.Equal("pack", french.GetProperty("kind").GetString());
        Assert.Contains("basic", french.GetProperty("features").EnumerateArray().Select(f => f.GetString()));
        Assert.Contains(languages, l => l.GetProperty("kind").GetString() == "interface" && l.GetProperty("bases").GetArrayLength() > 0);
    }

    [Fact]
    public void List_ForAServer_HasNoInterfacePack()
    {
        var languages = Json("languages", "list", "--build", "26100", "--windows-server", "--json");

        Assert.Equal(18, languages.Count);
        Assert.DoesNotContain(languages, l => l.GetProperty("kind").GetString() == "interface");
    }

    [Fact]
    public void List_WritesATable()
    {
        var result = _host.Run("languages", "list", "--build", "26100");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("fr-FR", result.Output);
    }

    [Fact]
    public void Features_GivesSizeAndDependencies()
    {
        var features = Json("languages", "features", "--build", "26100", "--json");

        Assert.Contains(features, f => f.GetProperty("identity").GetString()!.StartsWith("Rsat.ActiveDirectory", StringComparison.Ordinal) && f.GetProperty("size").GetInt64() > 0);
        Assert.Contains(features, f => f.GetProperty("requires").GetArrayLength() > 0);
        Assert.Contains("Rsat.ActiveDirectory", _host.Run("languages", "features", "--build", "26100").Output);
    }

    [Theory]
    [InlineData("26100", "windows-11-24h2")]
    [InlineData("19045", "windows-10-2004-langues")]
    [InlineData("17763", "windows-server-2019-langues")]
    public void Media_AreThoseOfTheBuild(string build, string expected)
    {
        var media = Json("languages", "media", "--build", build, "--json");

        Assert.Contains(expected, media.Select(m => m.GetProperty("id").GetString()));
        Assert.All(media, m => Assert.StartsWith("https://", m.GetProperty("address").GetString()));
        Assert.Contains(expected, _host.Run("languages", "media", "--build", build).Output);
    }

    [Fact]
    public void Sources_AreRecognisedRememberedAndForgotten()
    {
        var path = Pack();

        var source = Assert.Single(Json("languages", "sources", path, "--json"));
        var known = Assert.Single(Json("languages", "sources", "--json"));
        var forgotten = _host.Run("languages", "sources", path, "--forget");

        Assert.Equal("fr-FR", Assert.Single(source.GetProperty("languages").EnumerateArray()).GetString());
        Assert.Equal(path, known.GetProperty("path").GetString());
        Assert.Equal(ExitCodes.Success, forgotten.ExitCode);
        Assert.Empty(Json("languages", "sources", "--json"));
    }

    [Fact]
    public void Sources_RefusesAFolderWithoutLanguage()
    {
        var result = _host.Run("languages", "sources", _folder.Path);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("aucune langue ni fonctionnalité", result.Errors);
    }

    [Fact]
    public void Image_NeedsAMountedWindows()
    {
        var result = _host.Run("languages", "image", _folder.Path);

        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains("ntlike image mount", result.Errors);
    }

    [Theory]
    [InlineData("languages", "get", "windows-11-24h2")]
    [InlineData("languages", "get", "inconnu", "--output", "x")]
    [InlineData("languages", "list", "--build", "0")]
    [InlineData("languages", "sources", "--forget")]
    public void BadArguments_AreRefused(params string[] arguments) => Assert.Equal(ExitCodes.InvalidArguments, _host.Run(arguments).ExitCode);

    private string Pack()
    {
        var folder = Path.Combine(_folder.Path, "LanguagesAndOptionalFeatures");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab"), [1, 2, 3]);
        return folder;
    }

    private List<JsonElement> Json(params string[] arguments)
    {
        var result = _host.Run(arguments);
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        return [.. JsonDocument.Parse(result.Output).RootElement.EnumerateArray()];
    }
}
