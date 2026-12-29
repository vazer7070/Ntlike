using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Installed;

/// <summary>Édition et clé qu'un preset demande à un Windows installé.</summary>
public sealed record ReferenceEdition
{
    /// <summary><c>EditionID</c> voulu ; null : seulement la clé.</summary>
    public string? Id { get; init; }

    /// <summary>Clé publiée par Microsoft : celle du preset, ou celle de l'édition. Une autre clé n'est jamais ici (<see cref="Hidden"/>).</summary>
    public string? Key { get; init; }

    /// <summary>Le preset a une clé propre à l'organisation : le script la reçoit à part, ou s'en passe.</summary>
    public bool Hidden { get; init; }

    /// <summary>Le preset demande lui-même cette clé : elle est installée même si l'édition est la bonne.</summary>
    public bool Installs { get; init; }

    /// <summary>
    /// Clé publique d'une autre famille de Windows, qu'aucun Windows client n'accepte : elle dit ce que répond <c>CheckApplicability</c> pour un refus.
    /// </summary>
    public string ControlKey { get; init; } = string.Empty;
}

/// <summary>Édition d'un Windows installé : ce que le preset en demande, et son étape.</summary>
/// <remarks>
/// Client démarré : pont WMI de la gestion des appareils (<c>Templates/Installed/Edition.ps1</c>), sans clé sur une ligne de commande. Éteint :
/// <c>DISM /Image /Set-Edition</c>, comme pour une image. Windows Server démarré : DISM veut la clé sur sa ligne de commande, l'administrateur la lance.
/// </remarks>
internal static class InstalledEdition
{
    /// <summary>Clé propre à l'organisation, dans le fichier de secrets du script.</summary>
    internal const string SecretId = "productKey";

    /// <summary>Édition demandée ; null si le preset n'en dit rien. La clé d'une organisation va dans <paramref name="secrets"/>.</summary>
    public static ReferenceEdition? Reference(PlanContext context, IDictionary<string, string> secrets)
    {
        var settings = context.Preset.Settings;
        var id = string.IsNullOrWhiteSpace(settings?.Edition) ? null : settings.Edition.Trim();
        var key = KeyOf(settings);
        if (id is null && key is null)
        {
            return null;
        }

        var isPublic = ProductKeyCatalog.FindByKey(key) is not null;
        if (key is not null && !isPublic)
        {
            secrets[SecretId] = key;
        }

        return new ReferenceEdition
        {
            Id = id,
            Key = isPublic ? key : key is null ? ProductKeyCatalog.FindGvlk(id, context.Target?.Build ?? context.Target?.Info?.Build)?.Key : null,
            Hidden = key is not null && !isPublic,
            Installs = key is not null,
            ControlKey = ProductKeyCatalog.FindGvlk("ServerDatacenter", 20348)!.Key,
        };
    }

    private static string? KeyOf(SystemSettingsOptions? settings) =>
        string.IsNullOrWhiteSpace(settings?.ProductKey) || UnattendValidation.CheckProductKey(settings.ProductKey) is not null ? null : UnattendValidation.NormalizeProductKey(settings.ProductKey);

    /// <summary>Le preset a une clé que NTLike n'écrit pas dans un script.</summary>
    public static bool HasPrivateKey(SystemSettingsOptions? settings) => KeyOf(settings) is { } key && ProductKeyCatalog.FindByKey(key) is null;

    private static bool Changes(ReferenceEdition edition, InstalledWindows windows) => edition.Id is { } id && !id.Equals(windows.EditionId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Étape d'un Windows démarré demandée au script ; faux quand rien n'est à faire, ou à la main. Les remarques vont dans le plan.</summary>
    public static bool Check(PlanContext context, InstalledWindows windows, ReferenceEdition edition)
    {
        void Add(IssueSeverity severity, string code, string message, string path, string? detail = null) => Tell(context, severity, code, message, path, detail);
        CheckKey(context, windows, edition);
        if (!Changes(edition, windows))
        {
            return edition.Installs;
        }

        var name = Name(windows);
        var id = ShortText.Cut(edition.Id!, 40);
        if (windows.IsServer)
        {
            // DISM écrit sa ligne de commande dans son journal, et tout compte peut la lire pendant qu'il travaille.
            Add(IssueSeverity.Warning, InstalledIssueCodes.EditionByHand, $"{name} reste en {windows.EditionId} : passez-le vous-même en {id}.", "settings.edition",
                $"Windows Server démarré ne change d'édition que par une commande qui contient la clé. Dans une console administrateur :\n{ServerCommand(edition.Id!)}\nSans retour ; un contrôleur de domaine doit d'abord cesser de l'être.");
            return false;
        }

        if (edition is { Key: null, Hidden: false })
        {
            Add(IssueSeverity.Warning, InstalledIssueCodes.EditionKeyMissing, $"Passer en {id} demande une clé de cette édition.", "settings.productKey", "Aucune clé publique de Microsoft ne correspond à cette édition et à cette version.");
            return false;
        }

        Add(IssueSeverity.Warning, InstalledIssueCodes.EditionChange, $"{name} passe de {windows.EditionId} à {id}, sans retour : Windows redémarre seul dans les deux heures.", "settings.edition",
            "Windows dit d'abord si la clé convient ; sinon, rien n'est changé. Il affiche l'heure du redémarrage dix minutes avant. Revenir à l'édition précédente demande une réinstallation.");
        if (!edition.Installs)
        {
            Add(IssueSeverity.Info, InstalledIssueCodes.EditionPublicKey, $"{id} vient d'une clé KMS publique, qui n'active pas Windows.", "settings.productKey", "L'activation demande un serveur KMS, l'activation par Active Directory ou une autre clé.");
        }

        return true;
    }

    /// <summary>Un Windows éteint change d'édition par DISM, sans revenir en arrière. Faux quand le changement ne peut pas se faire éteint.</summary>
    public static bool CheckOffline(PlanContext context, InstalledWindows windows, ReferenceEdition edition)
    {
        CheckKey(context, windows, edition);
        if (!Changes(edition, windows))
        {
            return edition.Installs;
        }

        var id = ShortText.Cut(edition.Id!, 40);
        if (ImagePlanner.IsEvaluationServer(windows.EditionId))
        {
            Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionByHand, $"{Name(windows)} : une évaluation ne passe en {id} qu'une fois démarrée.", "settings.edition", $"Dans une console administrateur :\n{ServerCommand(edition.Id!)}");
            return false;
        }

        Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionChange, $"{Name(windows)} passe de {windows.EditionId} à {id}, sans retour.", "settings.edition", "Revenir à l'édition précédente demande une réinstallation.");
        return true;
    }

    /// <summary>Une clé publique dit son édition : celle du preset, ou à défaut celle de Windows, doit être la même.</summary>
    private static void CheckKey(PlanContext context, InstalledWindows windows, ReferenceEdition edition)
    {
        if (edition.Installs && ProductKeyCatalog.FindByKey(edition.Key) is { EditionIds.Count: > 0 } known
            && (edition.Id ?? windows.EditionId) is { Length: > 0 } wanted && !known.EditionIds.Contains(wanted, StringComparer.OrdinalIgnoreCase))
        {
            Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionOtherKey, $"La clé est celle de {known.EditionIds[0]}, pas de {ShortText.Cut(wanted, 40)}.", "settings.productKey",
                edition.Id is null ? $"Pour changer d'édition, indiquez aussi {known.EditionIds[0]} (settings.edition)." : null);
        }
    }

    private static void Tell(PlanContext context, IssueSeverity severity, string code, string message, string path, string? detail)
    {
        (message, detail) = ShortText.Fit(message, detail);
        context.AddIssue(severity, code, message, path, detail);
    }

    /// <summary>Commande de Microsoft, avec une clé à remplacer.</summary>
    internal static string ServerCommand(string edition) => $"DISM /Online /Set-Edition:{edition} /ProductKey:XXXXX-XXXXX-XXXXX-XXXXX-XXXXX /AcceptEula";

    private static string Name(InstalledWindows windows) => InstalledPlanBuilder.Name(windows);
}
