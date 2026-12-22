using System.Globalization;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Utilities;

/// <summary>Nombres et dates affichés en français sur un Windows d'une autre langue.</summary>
public sealed class FrenchFormatTests
{
    [Theory]
    [InlineData(512, "512 o")]
    [InlineData(8_493_466, "8,1 Mo")]
    [InlineData(4_509_715_661, "4,2 Go")]
    [InlineData(-1536, "-1,5 Ko")]
    public void Size_IsFrench(double bytes, string expected) => InEnglish(() => Assert.Equal(expected, FrenchFormat.Size(bytes)));

    [Fact]
    public void Dates_AreFrench() => InEnglish(() =>
    {
        var date = new DateTimeOffset(new DateTime(2026, 12, 22, 14, 5, 0, DateTimeKind.Local));

        Assert.Equal("22/12/2026 14:05", FrenchFormat.DateAndTime(date));
        Assert.Equal("22/12/2026 14:05", new FogScheduledTask { ScheduleTime = date.ToUnixTimeSeconds() }.Schedule);
    });

    /// <summary>La langue de Windows ne sert qu'à lire la sortie de DISM et des consoles, jamais à écrire un texte.</summary>
    [Fact]
    public void Sources_DoNotFormatWithTheLanguageOfWindows()
    {
        var source = Path.Combine(Presets.PresetTestFiles.Root, "src");
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal) && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("CultureInfo.CurrentCulture", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["DismService.cs", "ProcessRunner.cs"], files);
    }

    private static void InEnglish(Action check)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            check();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
