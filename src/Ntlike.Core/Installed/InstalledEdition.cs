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
    /// <summary><c>EditionID</c> voulu ; null : seulement la clé. L'édition d'une clé publique passe avant celle que le preset écrit : c'est elle que Windows prend.</summary>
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
        var id = Asked(settings);
        var key = KeyOf(settings);
        if (id is null && key is null)
        {
            return null;
        }

        var known = ProductKeyCatalog.FindByKey(key);
        var isPublic = known is not null;
        if (key is not null && !isPublic)
        {
            secrets[SecretId] = key;
        }

        return new ReferenceEdition
        {
            Id = known is { EditionIds.Count: > 0 } && !Fits(known, id) ? known.EditionIds[0] : id,
            Key = isPublic ? key : key is null ? ProductKeyCatalog.FindGvlk(id, context.Target?.Build ?? context.Target?.Info?.Build)?.Key : null,
            Hidden = key is not null && !isPublic,
            Installs = key is not null,
            ControlKey = ProductKeyCatalog.FindGvlk("ServerDatacenter", 20348)!.Key,
        };
    }

    /// <summary>
    /// Nom de l'édition que prend un ordinateur où passe le script du preset, sans secret ; null s'il n'en change pas. Pour ce qui n'a pas de
    /// confirmation : la description d'un snapin.
    /// </summary>
    public static string? DescribeChange(Preset preset)
    {
        var settings = preset.Settings;
        var id = Asked(settings);
        if (HasPrivateKey(settings))
        {
            return null;
        }

        var known = ProductKeyCatalog.FindByKey(KeyOf(settings));
        var taken = known is { EditionIds.Count: > 0 } && !Fits(known, id) ? known.EditionIds[0] : id;
        return taken is null || (known is null && ProductKeyCatalog.FindGvlk(taken, null) is null) ? null : ShortName(taken);
    }

    /// <summary>Preset d'une image, pour comparer l'ordinateur qui en vient : la clé de son fichier de réponses remplace celle de l'image.</summary>
    public static Preset ForImage(Preset preset)
    {
        if (KeyOf(preset.Settings) is not { } key || preset.Unattend is not { Enabled: true } unattend || !string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
            || string.IsNullOrWhiteSpace(unattend.ProductKey) || UnattendValidation.CheckProductKey(unattend.ProductKey) is not null || UnattendValidation.NormalizeProductKey(unattend.ProductKey) == key)
        {
            return preset;
        }

        var copy = Serialization.NtlikeJson.Clone(preset);
        copy.Settings.ProductKey = null;
        return copy;
    }

    private static string? Asked(SystemSettingsOptions? settings) => string.IsNullOrWhiteSpace(settings?.Edition) ? null : settings.Edition.Trim();

    private static bool Fits(ProductKeyEntry key, string? edition) => edition is not null && key.EditionIds.Contains(edition, StringComparer.OrdinalIgnoreCase);

    private static string? KeyOf(SystemSettingsOptions? settings) =>
        string.IsNullOrWhiteSpace(settings?.ProductKey) || UnattendValidation.CheckProductKey(settings.ProductKey) is not null ? null : UnattendValidation.NormalizeProductKey(settings.ProductKey);

    /// <summary>Le preset a une clé que NTLike n'écrit pas dans un script.</summary>
    public static bool HasPrivateKey(SystemSettingsOptions? settings) => KeyOf(settings) is { } key && ProductKeyCatalog.FindByKey(key) is null;

    private static bool Changes(string? edition, InstalledWindows windows) => edition is not null && !edition.Equals(windows.EditionId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Étape d'un Windows démarré demandée au script ; faux quand rien n'est à faire, ou à la main. Les remarques vont dans le plan.</summary>
    public static bool Check(PlanContext context, InstalledWindows windows, ReferenceEdition edition)
    {
        void Add(IssueSeverity severity, string code, string message, string path, string? detail = null) => Tell(context, severity, code, message, path, detail);
        var asked = Asked(context.Preset.Settings);
        CheckKey(context, windows, edition, asked);
        if (!Changes(edition.Id, windows))
        {
            return edition.Installs;
        }

        if (IsServerDowngrade(context, windows, edition.Id!))
        {
            return false;
        }

        var name = Name(windows);
        var id = ProductName(edition.Id!, windows);
        if (windows.IsServer)
        {
            // DISM écrit sa ligne de commande dans son journal, et tout compte peut la lire pendant qu'il travaille.
            Add(IssueSeverity.Warning, InstalledIssueCodes.EditionByHand, $"{name} reste en {ProductName(windows.EditionId, windows)} : passez-le vous-même en {id}.", "settings.edition",
                $"Windows Server démarré ne change d'édition que par une commande qui contient la clé. Dans une console administrateur :\n{ServerCommand(edition.Id!)}\nSans retour ; un contrôleur de domaine doit d'abord cesser de l'être.");
            return false;
        }

        if (edition is { Key: null, Hidden: false })
        {
            Add(IssueSeverity.Warning, InstalledIssueCodes.EditionKeyMissing, $"Passer en {id} demande une clé de cette édition.", "settings.productKey", "Aucune clé publique de Microsoft ne correspond à cette édition et à cette version.");
            return false;
        }

        const string Restart = " : Windows redémarre seul dans les deux heures.";
        Add(IssueSeverity.Warning, InstalledIssueCodes.EditionChange, Change(windows, edition.Id!, Restart), asked is null ? "settings.productKey" : "settings.edition",
            "Windows dit d'abord si la clé convient ; sinon, rien n'est changé. Ne le redémarrez pas pendant le changement ; ensuite, quand vous voulez." + (CanReturn(windows, edition.Id!) ? string.Empty : " " + Reinstall));
        if (!edition.Installs)
        {
            Add(IssueSeverity.Info, InstalledIssueCodes.EditionPublicKey, $"{id} vient d'une clé KMS publique, qui n'active pas Windows.", "settings.productKey", "L'activation demande un serveur KMS, l'activation par Active Directory ou une autre clé.");
        }

        return true;
    }

    /// <summary>Un Windows éteint change d'édition par DISM, sans revenir en arrière. Faux quand le changement ne peut pas se faire éteint.</summary>
    public static bool CheckOffline(PlanContext context, InstalledWindows windows, ReferenceEdition edition)
    {
        // DISM change l'édition demandée, puis écrit la clé : une clé seule n'y change pas l'édition.
        var asked = Asked(context.Preset.Settings);
        CheckKey(context, windows, edition, asked ?? windows.EditionId);
        if (!Changes(asked, windows))
        {
            return edition.Installs;
        }

        if (IsServerDowngrade(context, windows, asked!))
        {
            return false;
        }

        if (ImagePlanner.IsEvaluationServer(windows.EditionId))
        {
            Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionByHand, $"{Name(windows)} : une évaluation ne passe en {ProductName(asked!, windows)} qu'une fois démarrée.", "settings.edition", $"Dans une console administrateur :\n{ServerCommand(asked!)}");
            return false;
        }

        Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionChange, Change(windows, asked!, "."), "settings.edition", CanReturn(windows, asked!) ? null : Reinstall);
        return true;
    }

    /// <summary>Microsoft : de Standard à Datacenter, jamais l'inverse. DISM n'y propose alors aucune édition ; aucune commande n'est donc donnée.</summary>
    private static bool IsServerDowngrade(PlanContext context, InstalledWindows windows, string edition)
    {
        if (!windows.EditionId.StartsWith("ServerDatacenter", StringComparison.OrdinalIgnoreCase) || !edition.StartsWith("ServerStandard", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionByHand, $"{Name(windows)} : passer de Datacenter à Standard demande une réinstallation.", "settings.edition", "Windows Server passe de Standard à Datacenter, jamais l'inverse.");
        return true;
    }

    /// <summary>Une clé publique dit son édition : le preset ne doit pas en écrire une autre.</summary>
    private static void CheckKey(PlanContext context, InstalledWindows windows, ReferenceEdition edition, string? wanted)
    {
        if (edition.Installs && !string.IsNullOrEmpty(wanted) && ProductKeyCatalog.FindByKey(edition.Key) is { EditionIds.Count: > 0 } known && !Fits(known, wanted))
        {
            Tell(context, IssueSeverity.Warning, InstalledIssueCodes.EditionOtherKey, $"La clé est celle de {ProductName(known.EditionIds[0], windows)}, pas de {ProductName(wanted, windows)}.", "settings.productKey",
                windows.Online ? "Windows prend l'édition de la clé." : $"Pour changer l'édition d'un Windows éteint, indiquez {known.EditionIds[0]} comme édition.");
        }
    }

    private const string Reinstall = "Revenir à l'édition précédente demande une réinstallation.";

    /// <summary>Phrase qui nomme les deux éditions, et ce qui est sans retour ; elle sert aussi à la confirmation.</summary>
    private static string Change(InstalledWindows windows, string edition, string end)
    {
        string Text(string from, string to) => $"{Name(windows)} passe de {from} à {to}{(CanReturn(windows, edition) ? string.Empty : ", sans retour")}{end}";
        var text = Text(ProductName(windows.EditionId, windows), ProductName(edition, windows));

        // Les deux noms restent entiers dans la confirmation.
        return text.Length <= ShortText.MaxMessageLength ? text : Text(ShortName(windows.EditionId), ShortName(edition));
    }

    private static bool CanReturn(InstalledWindows windows, string edition) => WindowsEditions.CanReturn(windows.EditionId, edition);

    private static string ProductName(string edition, InstalledWindows windows) => ShortText.Cut(WindowsEditions.ProductName(edition, windows.Build), 60);

    private static string ShortName(string edition) => WindowsEditions.Describe(edition) ?? ShortText.Cut(edition, 40);

    private static void Tell(PlanContext context, IssueSeverity severity, string code, string message, string path, string? detail)
    {
        (message, detail) = ShortText.Fit(message, detail);
        context.AddIssue(severity, code, message, path, detail);
    }

    /// <summary>Commande de Microsoft, avec une clé à remplacer.</summary>
    internal static string ServerCommand(string edition) => $"DISM /Online /Set-Edition:{edition} /ProductKey:XXXXX-XXXXX-XXXXX-XXXXX-XXXXX /AcceptEula";

    private static string Name(InstalledWindows windows) => InstalledPlanBuilder.Name(windows);
}
