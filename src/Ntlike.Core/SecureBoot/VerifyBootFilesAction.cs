using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.Core.SecureBoot;

/// <summary>Relit les chargeurs UEFI d'un support produit et inscrit au rapport qui les a signés et les PC qui les refusent.</summary>
/// <param name="Path">ISO, dossier de support ou clé.</param>
/// <param name="Image">Nom dans le rapport.</param>
/// <param name="Expected">Certificat demandé ; null si ce n'est pas un choix de NTLike.</param>
public sealed record VerifyBootFilesAction(string Path, string Image, IsoBootCertificate? Expected = null) : HostedAction
{
    public override string Summary => $"Signature des fichiers de démarrage de {Image}";

    public override IReadOnlyList<string> Details => [Path];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    /// <summary>Le support n'est que lu.</summary>
    public override bool CanRepeat => true;

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.Files.FileExists(Path) && !context.Files.DirectoryExists(Path))
        {
            context.Report($"{Image} : absent, rien à relire.");
            return;
        }

        BootAudit audit;
        try
        {
            audit = await (context.GetService<BootAuditor>() ?? new BootAuditor()).ReadAsync(Path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Warn($"Fichiers de démarrage de {Image} non relus : {ex.Message}");
            return;
        }

        var entries = audit.Rows.Where(r => r.IsEntry).ToList();
        foreach (var row in entries)
        {
            var refused = audit.Families.Where((_, i) => !row.Results[i].Starts).Select(f => f.Name).ToList();
            context.Contribute(new ReportEntry(ReportSections.SecureBoot, ReportStatus.Info, $"{row.Place} : {row.Names}")
            {
                Image = Image,
                Detail = string.Join(" ; ", new[] { row.File.SignedBy, row.File.Level, refused.Count == 0 ? "accepté partout" : "refusé par : " + string.Join(", ", refused) }.Where(t => t.Length > 0)),
            });
        }

        if (entries.FirstOrDefault(r => r.File.Signatures.Any(s => !s.IsValid)) is { } broken)
        {
            context.Warn($"{broken.Names} : {broken.File.Signatures.First(s => !s.IsValid).Problem}. Secure Boot le refusera.");
        }

        var expected = Expected switch
        {
            IsoBootCertificate.Pca2011 => BootAuthority.WindowsPca2011,
            IsoBootCertificate.UefiCa2023 or IsoBootCertificate.Both => BootAuthority.WindowsUefiCa2023,
            _ => BootAuthority.None,
        };
        if (expected != BootAuthority.None && entries.Find(r => !r.File.Authorities.Contains(expected)) is { } other)
        {
            context.Warn($"{Image} démarre avec {other.Names} signé {other.File.SignedBy}, et non {BootAuthorities.Name(expected)}.");
        }
    }
}
