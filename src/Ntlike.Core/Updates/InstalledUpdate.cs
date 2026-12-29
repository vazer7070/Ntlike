using System.Text.Json.Serialization;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Updates;

/// <summary>Mise à jour trouvée dans le magasin de composants d'une image.</summary>
/// <param name="Identity">Identité du paquet.</param>
public sealed record InstalledUpdate(string Identity)
{
    /// <summary>Article, s'il est connu.</summary>
    public int? Kb { get; init; }

    public UpdateKind Kind { get; init; } = UpdateKind.Other;

    public string? Version { get; init; }

    /// <summary>État dans le magasin (<c>CurrentState</c>) : 112 = installé, 96 = installation à finir au démarrage.</summary>
    public int? State { get; init; }

    public DateTimeOffset? InstalledAt { get; init; }

    /// <inheritdoc cref="ImageCbsPackageInfo.IsInstalled"/>
    [JsonIgnore]
    public bool IsInstalled => State is ImageCbsPackageInfo.InstalledState or ImageCbsPackageInfo.InstallPendingState;

    /// <summary>État, en clair.</summary>
    [JsonIgnore]
    public string StateText => State switch
    {
        ImageCbsPackageInfo.InstalledState => "installé",
        101 => "installé en partie",
        ImageCbsPackageInfo.InstallPendingState => "installation en attente",
        80 => "remplacé",
        64 => "présent, non installé",
        5 => "retrait en attente",
        0 => "absent",
        null => "état inconnu",
        { } state => $"état {state}",
    };

    /// <summary>« KB5065426 (mise à jour cumulative) », ou l'identité sans numéro.</summary>
    [JsonIgnore]
    public string Display => (Kb is { } kb ? $"KB{kb}" : CbsIdentity.TryParse(Identity)?.Name ?? Identity)
        + (Kind == UpdateKind.Other ? string.Empty : $" ({UpdateClassifier.KindLabel(Kind)})");

    /// <summary>
    /// Mises à jour parmi les paquets d'une image. Les parties de Windows, langues et fonctionnalités sont laissées de côté, comme les
    /// paquets masqués, que DISM ne montre pas : ils accompagnent une mise à jour qui y est déjà.
    /// </summary>
    public static IReadOnlyList<InstalledUpdate> From(IEnumerable<ImageCbsPackageInfo> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return
        [
            .. packages.Where(p => !p.IsHidden).Select(p => (Package: p, Identity: CbsIdentity.TryParse(p.Identity)))
                .Where(p => p.Identity is { IsUpdate: true })
                .Select(p => new InstalledUpdate(p.Package.Identity)
                {
                    Kb = p.Package.Kb ?? p.Identity!.Kb,
                    Kind = p.Identity!.Kind is UpdateKind.Other && p.Package.Kb is { } kb && UpdateClassifier.IsEnablement(kb) ? UpdateKind.Enablement : p.Identity.Kind,
                    Version = p.Identity.Version.ToString(),
                    State = p.Package.State,
                    InstalledAt = p.Package.InstalledAt,
                })
                .OrderBy(u => u.Kind)
                .ThenBy(u => u.Kb)
                .ThenBy(u => u.Identity, StringComparer.OrdinalIgnoreCase),
        ];
    }
}

/// <summary>Mises à jour qu'une image contient, relues dans son magasin de composants.</summary>
/// <param name="Image">Image, telle que le plan la nomme (« install.wim #6 — Windows 11 Pro », « WinRE », « boot.wim #2 »).</param>
public sealed record ImageUpdates(string Image)
{
    public IReadOnlyList<InstalledUpdate> Updates { get; init; } = [];

    /// <summary>Mises à jour demandées que l'image n'a pas, une ligne chacune.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Magasin illisible, et pourquoi.</summary>
    public string? Error { get; init; }

    /// <summary>Révision que donne la mise à jour cumulative installée (<c>26100.<b>6584</b></c>).</summary>
    public int? Revision => Updates.Where(u => u.IsInstalled).Select(u => CbsIdentity.TryParse(u.Identity)?.Revision).Max();

    /// <summary>Lit une image montée ; un magasin illisible est dit dans <see cref="Error"/>.</summary>
    public static async Task<ImageUpdates> ReadAsync(string image, string mountDirectory, IImageInventory inventory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        try
        {
            return new ImageUpdates(image) { Updates = InstalledUpdate.From(await inventory.GetPackagesAsync(mountDirectory, cancellationToken).ConfigureAwait(false)) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new ImageUpdates(image) { Error = ex.Message };
        }
    }

    /// <summary>
    /// Paquet installé qui dispense d'ajouter celui-ci : le même numéro, ou une version au moins aussi récente du même paquet. Null si rien
    /// ne le prouve.
    /// </summary>
    /// <param name="kind">Type du paquet à ajouter.</param>
    /// <param name="kb">Son article.</param>
    /// <param name="identities">Identités annoncées par son fichier ; vide si elles n'ont pas pu être lues.</param>
    /// <param name="revision">Révision qu'annonce son titre, pour une mise à jour cumulative.</param>
    public InstalledUpdate? Find(UpdateKind kind, int? kb, IReadOnlyList<CbsIdentity> identities, int? revision = null)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var installed = Updates.Where(u => u.IsInstalled).Select(u => (Update: u, Identity: CbsIdentity.TryParse(u.Identity))).Where(u => u.Identity is not null).ToList();

        // Un fichier peut réunir une pile de maintenance et une mise à jour cumulative : la seconde fait foi.
        var main = identities.Where(i => i.Kind == kind).ToList();
        main = main.Count > 0 ? main : [.. identities];
        if (main.Count > 0)
        {
            var found = main.Select(i => installed.Where(u => u.Identity!.Covers(i)).OrderByDescending(u => u.Identity!.Version).FirstOrDefault().Update).ToList();
            return found.TrueForAll(u => u is not null) ? found[0] : null;
        }

        if (kb is { } number && installed.FirstOrDefault(u => u.Update.Kb == number).Update is { } same)
        {
            return same;
        }

        return kind == UpdateKind.Cumulative && revision is { } level
            ? installed.Where(u => u.Identity!.Revision >= level).OrderByDescending(u => u.Identity!.Version).FirstOrDefault().Update
            : null;
    }
}
