using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Catalogues simulés : aucun accès au réseau.</summary>
public sealed class FakeDownloadCatalogs : IDownloadCatalogs
{
    public const string Page11 = "https://www.microsoft.com/fr-fr/software-download/windows11";
    public const string Page25H2 = "https://www.microsoft.com/download/details.aspx?id=1";
    public const string EvaluationPage = "https://www.microsoft.com/fr-fr/evalcenter/evaluate-windows-server-2025";

    public List<DownloadableImage> Images { get; } = Samples();

    public List<MediaCatalogState> States { get; } =
    [
        new("current", null, new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), null),
        new("25h2", "25H2", null, "Catalogue à récupérer sur la page Microsoft, puis à importer.", Page25H2),
    ];

    /// <summary>Lectures demandées, « + » pour une relecture chez Microsoft.</summary>
    public List<string> Reads { get; } = [];

    public List<string> Imports { get; } = [];

    /// <summary>Exécuté à chaque lecture ou import (attente, panne).</summary>
    public Func<CancellationToken, Task> Before { get; set; } = static _ => Task.CompletedTask;

    public async Task<DownloadCatalog> LoadAsync(WindowsFamily family, bool refresh, CancellationToken cancellationToken)
    {
        Reads.Add(family + (refresh ? "+" : string.Empty));
        await Before(cancellationToken);
        return new DownloadCatalog(family, Images.Where(i => i.Family == family).ToList(), family == WindowsFamily.Windows11 ? States.ToList() : []);
    }

    public async Task<IReadOnlyList<DownloadableImage>> ImportAsync(string addressOrFile, CancellationToken cancellationToken)
    {
        Imports.Add(addressOrFile);
        await Before(cancellationToken);
        var image = Image("25H2", "26200.6584", "fr-FR", DownloadEditionFamily.Consumer);
        Images.Add(image);
        return [image];
    }

    public string? PageOf(WindowsFamily family) => Page11;

    public static DownloadableImage Image(
        string version,
        string? build,
        string language,
        DownloadEditionFamily editions,
        ImageArchitecture architecture = ImageArchitecture.Amd64,
        long size = 7_100_000_000) => new()
        {
            Id = $"{version}-{build}-{language}-{architecture}-{editions}",
            Family = WindowsFamily.Windows11,
            Version = version,
            Build = build,
            Language = language,
            Architecture = architecture,
            EditionFamily = editions,
            EditionLabel = editions == DownloadEditionFamily.Consumer ? "Famille, Professionnel, Éducation" : "Entreprise, Professionnel, Éducation",
            Address = $"http://dl.example/{build}_{language}_{architecture}_{editions}.esd",
            Size = size,
            Sha1 = new string('a', 40),
        };

    private static List<DownloadableImage> Samples()
    {
        var images = new List<DownloadableImage>();
        foreach (var (version, build) in new[] { ("26H2", "26300.1234"), ("24H2", "26100.4349") })
        {
            foreach (var language in new[] { "de-DE", "en-US", "fr-CA", "fr-FR" })
            {
                images.Add(Image(version, build, language, DownloadEditionFamily.Consumer));
                images.Add(Image(version, build, language, DownloadEditionFamily.Business, size: 6_900_000_000));
                images.Add(Image(version, build, language, DownloadEditionFamily.Consumer, ImageArchitecture.Arm64));
            }
        }

        images.Add(Image("22H2", "22621.1702", "en-US", DownloadEditionFamily.Consumer) with { IsEncrypted = true });
        images.Add(new DownloadableImage
        {
            Id = "win10",
            Family = WindowsFamily.Windows10,
            Version = "22H2",
            Build = "19045.3803",
            Language = "fr-FR",
            EditionFamily = DownloadEditionFamily.Consumer,
            EditionLabel = "Famille, Professionnel, Éducation",
            Address = "http://dl.example/win10.esd",
            Size = 4_700_000_000,
            Sha1 = new string('b', 40),
        });
        images.Add(new DownloadableImage
        {
            Id = "server",
            Family = WindowsFamily.Server,
            Version = "2025",
            Language = "fr-FR",
            EditionFamily = DownloadEditionFamily.Server,
            EditionLabel = "Standard, Datacenter",
            EvaluationDays = 180,
            Format = DownloadFormat.Iso,
            PageAddress = EvaluationPage,
        });
        return images;
    }
}
