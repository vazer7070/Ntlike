using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Updates;

/// <summary>Identité d'un paquet du magasin de composants : <c>nom~jeton~architecture~langue~version</c>.</summary>
/// <param name="Name">Nom (<c>Package_for_RollupFix</c>).</param>
/// <param name="Token">Jeton de clé publique.</param>
/// <param name="Architecture">Architecture, telle que le magasin l'écrit (<c>amd64</c>).</param>
/// <param name="Language">Langue ; vide pour un paquet neutre.</param>
/// <param name="Version">Version (<c>26100.6584.1.20</c>).</param>
public sealed partial record CbsIdentity(string Name, string Token, string Architecture, string Language, Version Version)
{
    /// <summary>Nom des mises à jour cumulatives de Windows.</summary>
    public const string Cumulative = "Package_for_RollupFix";

    private const string ServicingStack = "Package_for_ServicingStack";

    private const string DotNet = "Package_for_DotNetRollup";

    private const string SafeOS = "Package_for_SafeOSDU";

    /// <summary>Lit une identité ; null si le texte n'en est pas une.</summary>
    public static CbsIdentity? TryParse(string? text)
    {
        var parts = text?.Trim().Split('~');
        return parts is { Length: 5 } && parts[0].Length > 0 && Version.TryParse(parts[4], out var version)
            ? new CbsIdentity(parts[0], parts[1], parts[2], parts[3], version)
            : null;
    }

    /// <summary>Paquet d'une mise à jour, et non une partie de Windows, une langue ou une fonctionnalité.</summary>
    public bool IsUpdate => Name.StartsWith("Package_for_", StringComparison.OrdinalIgnoreCase);

    /// <summary>Type de mise à jour que le nom annonce ; <see cref="UpdateKind.Other"/> s'il ne le dit pas.</summary>
    public UpdateKind Kind =>
        Is(Cumulative) ? UpdateKind.Cumulative
        : Is(ServicingStack) ? UpdateKind.ServicingStack
        : Is(DotNet) ? UpdateKind.DotNet
        : Is(SafeOS) ? UpdateKind.SafeOS
        : Kb is { } kb && UpdateClassifier.IsEnablement(kb) ? UpdateKind.Enablement
        : UpdateKind.Other;

    /// <summary>
    /// Numéro KB porté par le nom. Celui d'un paquet interne (<c>Package_for_KB5066613_GM</c>) n'est celui d'aucun article, et les paquets
    /// cumulatifs n'en portent pas : leur manifeste le donne (<see cref="CbsManifest"/>).
    /// </summary>
    public int? Kb => KbName().Match(Name) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kb) ? kb : null;

    /// <summary>Révision de Windows qu'une mise à jour cumulative installe (<c>6584</c> pour <c>26100.6584.1.20</c>) ; null pour un autre paquet.</summary>
    public int? Revision => Kind == UpdateKind.Cumulative && Version.Major >= 10240 ? Version.Minor : null;

    /// <summary>
    /// Ce qui reste le même d'une version à l'autre du même paquet : la pile de maintenance porte sa révision dans son nom
    /// (<c>Package_for_ServicingStack_5074</c>).
    /// </summary>
    public string Lineage => string.Join('~', Kind == UpdateKind.ServicingStack ? ServicingStack : Name, Architecture, Language).ToUpperInvariant();

    /// <summary>L'image a déjà ce paquet, ou une version plus récente.</summary>
    public bool Covers(CbsIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Lineage == other.Lineage && Version >= other.Version;
    }

    /// <summary>Le paquet est celui d'une image de cette architecture.</summary>
    public bool IsFor(ImageArchitecture architecture) =>
        architecture == ImageArchitecture.Unknown || Architecture.Equals(architecture.ToString(), StringComparison.OrdinalIgnoreCase);

    public override string ToString() => string.Join('~', Name, Token, Architecture, Language, Version);

    private bool Is(string name) => Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)
        && (Name.Length == name.Length || Name[name.Length] == '_');

    [GeneratedRegex(@"^Package(?:_\d+)?_for_KB(\d{6,8})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KbName();
}
