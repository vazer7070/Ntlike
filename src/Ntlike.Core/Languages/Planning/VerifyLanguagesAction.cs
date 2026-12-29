using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Languages.Planning;

/// <summary>Relit les langues d'une image montée et dit celles qui manquent ou qui restent.</summary>
/// <param name="Image">Nom de l'image.</param>
/// <param name="MountDirectory">Dossier où elle est montée.</param>
/// <param name="Expected">Langues ajoutées par paquet.</param>
/// <param name="Removed">Motifs des langues retirées.</param>
/// <param name="Kept">Motifs des langues gardées.</param>
public sealed record VerifyLanguagesAction(string Image, string MountDirectory, IReadOnlyList<string> Expected, IReadOnlyList<string> Removed, IReadOnlyList<string> Kept) : HostedAction
{
    /// <summary>Nom de la ligne du rapport qui donne les langues de l'image.</summary>
    public const string ContentName = "Langues de l'image";

    public override string Summary => $"Langues présentes dans {Image}";

    public override IReadOnlyList<string> Details => Expected.Count > 0 ? [string.Join(", ", Expected)] : [];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    /// <summary>L'image n'est que lue.</summary>
    public override bool CanRepeat => true;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        IReadOnlyList<ImageLanguage> languages;
        try
        {
            languages = ImageLanguage.Of(await (context.GetService<IImageInventory>() ?? new OfflineImageInventory(context.Files)).GetPackagesAsync(MountDirectory, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            context.Warn("Langues non relues : " + ex.Message);
            return;
        }

        var installed = languages.Where(l => l.HasInterface).Select(l => l.Tag).ToList();
        context.Contribute(new ReportEntry(ReportSections.Features, ReportStatus.Info, ContentName) { Detail = installed.Count == 0 ? "aucune" : string.Join('\n', languages.Select(l => l.Display)) });
        foreach (var tag in Expected.Where(t => !installed.Contains(t, StringComparer.OrdinalIgnoreCase)))
        {
            context.Warn($"{LanguageCatalog.NameOf(tag)} : absent de l'image après l'intégration.");
            context.Contribute(new ReportEntry(ReportSections.Features, ReportStatus.NotFound, $"{LanguageCatalog.NameOf(tag)} ({tag})") { Detail = "Absent de l'image après l'intégration" });
        }

        foreach (var tag in installed.Where(t => Removed.Any(r => Wildcard.IsMatch(t, r)) && !Kept.Any(k => Wildcard.IsMatch(t, k)) && !Expected.Contains(t, StringComparer.OrdinalIgnoreCase)))
        {
            context.Contribute(new ReportEntry(ReportSections.Features, ReportStatus.Kept, $"{LanguageCatalog.NameOf(tag)} ({tag})") { Detail = "Toujours dans l'image" });
        }
    }
}
