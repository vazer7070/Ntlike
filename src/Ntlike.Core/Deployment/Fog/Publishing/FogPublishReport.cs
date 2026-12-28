namespace Ntlike.Core.Deployment.Fog.Publishing;

/// <summary>Élément publié sur le serveur FOG.</summary>
public enum FogPublishKind
{
    Image,
    Snapin,
    Group,

    /// <summary>Valeurs Active Directory par défaut du serveur.</summary>
    ActiveDirectory,

    /// <summary>Fichiers du WinPE du kit réseau.</summary>
    WinPE,

    MenuEntry,

    /// <summary>Inscription des postes inconnus.</summary>
    Registration,

    MenuSettings,

    /// <summary>Extension du serveur qui finit l'inscription.</summary>
    Plugin,
}

/// <summary>Sort d'un élément.</summary>
public enum FogPublishOutcome
{
    Unchanged,
    Created,
    Updated,

    /// <summary>Laissé de côté ; <see cref="FogPublishItem.Warnings"/> dit pourquoi.</summary>
    Skipped,

    Failed,
}

/// <summary>Différence entre le serveur et le preset. Une valeur null n'est pas montrée (absente, ou secrète).</summary>
public sealed record FogPublishChange(string Label, string? Before = null, string? After = null)
{
    public override string ToString() => (Before, After) switch
    {
        (null, null) => Label,
        (null or "", _) => $"{Label} : {After}",
        (_, null or "") => $"{Label} : {Before} → vide",
        _ => $"{Label} : {Before} → {After}",
    };
}

/// <summary>Élément de l'aperçu ou du compte rendu d'une publication.</summary>
public sealed record FogPublishItem
{
    public required FogPublishKind Kind { get; init; }

    /// <summary>Nom de l'objet ; vide pour un ensemble de réglages.</summary>
    public required string Name { get; init; }

    public required FogPublishOutcome Outcome { get; init; }

    /// <summary>Aperçu : rien n'a été écrit.</summary>
    public required bool IsPreview { get; init; }

    /// <summary>Identifiant FOG, s'il est connu.</summary>
    public int? Id { get; init; }

    public IReadOnlyList<FogPublishChange> Changes { get; init; } = [];

    /// <summary>Précisions sans gravité.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Motif d'un échec.</summary>
    public string? Error { get; init; }

    private bool IsFeminine => Kind is FogPublishKind.Image or FogPublishKind.MenuEntry or FogPublishKind.Registration or FogPublishKind.Plugin;

    private bool IsPlural => Kind is FogPublishKind.ActiveDirectory or FogPublishKind.MenuSettings;

    /// <summary>Nature et nom de l'élément.</summary>
    public string Title => Kind switch
    {
        FogPublishKind.Image => $"Image « {Name} »",
        FogPublishKind.Snapin => $"Snapin « {Name} »",
        FogPublishKind.Group => $"Groupe « {Name} »",
        FogPublishKind.ActiveDirectory => "Réglages Active Directory",
        FogPublishKind.WinPE => $"WinPE « {Name} »",
        FogPublishKind.MenuEntry => $"Entrée de menu « {Name} »",
        FogPublishKind.Registration => $"Inscription « {Name} »",
        FogPublishKind.Plugin => "Extension d'inscription",
        _ => "Réglages du menu PXE",
    };

    /// <summary>Ligne montrée à l'utilisateur.</summary>
    public override string ToString()
    {
        var text = Title + " : " + Agree(Outcome switch
        {
            FogPublishOutcome.Created => IsPreview ? "à créer" : "créé",
            FogPublishOutcome.Updated => IsPreview ? "à mettre à jour" : "mis à jour",
            FogPublishOutcome.Skipped => "laissé de côté",
            FogPublishOutcome.Failed => "échec",
            _ => "inchangé",
        });
        if (Outcome == FogPublishOutcome.Failed)
        {
            return text + " : " + Error;
        }

        if (Outcome == FogPublishOutcome.Skipped && Warnings.Count > 0)
        {
            return text + " : " + Warnings[0];
        }

        var details = (Outcome == FogPublishOutcome.Created ? [] : Changes.Select(c => c.ToString())).Concat(Notes).ToList();
        return details.Count == 0 ? text : $"{text} ({string.Join(" ; ", details)})";
    }

    private string Agree(string word)
    {
        var suffix = (IsFeminine ? "e" : string.Empty) + (IsPlural ? "s" : string.Empty);
        return word switch
        {
            "créé" or "inchangé" => word + suffix,
            "mis à jour" => IsFeminine ? "mise à jour" : word,
            "laissé de côté" => "laissé" + suffix + " de côté",
            _ => word,
        };
    }
}

/// <summary>Aperçu ou compte rendu d'une publication.</summary>
public sealed record FogPublishReport(bool IsPreview, IReadOnlyList<FogPublishItem> Items)
{
    /// <summary>Au moins un élément est à créer ou à mettre à jour (ou l'a été).</summary>
    public bool HasChanges => Items.Any(i => i.Outcome is FogPublishOutcome.Created or FogPublishOutcome.Updated);

    public bool HasFailures => Items.Any(i => i.Outcome == FogPublishOutcome.Failed);

    /// <summary>Bilan d'une ligne.</summary>
    public string Summary
    {
        get
        {
            int Count(FogPublishOutcome outcome) => Items.Count(i => i.Outcome == outcome);
            var parts = new List<string>
            {
                $"{Count(FogPublishOutcome.Created)} {(IsPreview ? "à créer" : "créé(s)")}",
                $"{Count(FogPublishOutcome.Updated)} {(IsPreview ? "à mettre à jour" : "mis à jour")}",
                $"{Count(FogPublishOutcome.Unchanged)} inchangé(s)",
            };
            if (Count(FogPublishOutcome.Skipped) is > 0 and var skipped)
            {
                parts.Add($"{skipped} laissé(s) de côté");
            }

            if (Count(FogPublishOutcome.Failed) is > 0 and var failed)
            {
                parts.Add($"{failed} en échec");
            }

            return string.Join(", ", parts);
        }
    }
}

/// <summary>Avancement d'une publication.</summary>
/// <param name="Percent">De 0 à 100.</param>
/// <param name="Current">Élément en cours, ou null.</param>
/// <param name="Finished">Élément qui vient de se terminer, ou null.</param>
public sealed record FogPublishProgress(double Percent, string? Current, FogPublishItem? Finished);
