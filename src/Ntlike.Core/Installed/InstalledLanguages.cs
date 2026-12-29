using System.Globalization;
using System.Security;
using Ntlike.Core.Components;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>Langue que le preset ajoute.</summary>
/// <param name="Tag">Langue.</param>
/// <param name="Name">« allemand (Allemagne) (de-DE) ».</param>
/// <param name="Interface">Module d'interface, livré en application sous Windows client.</param>
/// <param name="PackageFrom">Première build où ce module d'interface est un paquet .cab.</param>
public sealed record ReferenceLanguage(string Tag, string Name, bool Interface, int? PackageFrom);

/// <summary>Composant de langue que le preset ajoute.</summary>
/// <param name="Identity">Capacité.</param>
/// <param name="Name">« allemand (Allemagne) : saisie et orthographe ».</param>
public sealed record ReferenceLanguageFeature(string Identity, string Name);

/// <summary>Langue par défaut voulue.</summary>
public sealed record ReferenceDefaultLanguage
{
    /// <summary>
    /// Interface : la langue elle-même, ou celle dont dépend un module livré en application ; null pour une région (fr-BE), qui n'a pas la sienne et ne règle
    /// que les formats et le clavier.
    /// </summary>
    public string? Interface { get; init; }

    /// <summary>Formats et clavier.</summary>
    public required string Locale { get; init; }

    /// <summary>Programmes non Unicode ; null pour une langue que Windows refuse là.</summary>
    public string? SystemLocale { get; init; }

    /// <summary>Script de chaque compte : interface, formats et clavier.</summary>
    public required string AccountScript { get; init; }

    /// <summary>Même demande pour <c>intl.cpl</c>, là où Windows n'a pas les commandes de Windows 11.</summary>
    public required string AccountXml { get; init; }
}

/// <summary>Langues qu'un preset demande à un Windows installé.</summary>
public sealed record ReferenceLanguages
{
    /// <summary>Interfaces ajoutées, langues de base d'abord.</summary>
    public IReadOnlyList<ReferenceLanguage> Add { get; init; } = [];

    /// <summary>Composants, dans l'ordre où ils s'ajoutent.</summary>
    public IReadOnlyList<ReferenceLanguageFeature> Features { get; init; } = [];

    /// <summary>Motifs des langues retirées.</summary>
    public IReadOnlyList<string> Remove { get; init; } = [];

    /// <summary>Langues qu'un motif ne retire pas.</summary>
    public IReadOnlyList<string> Keep { get; init; } = [];

    /// <summary>Noms des langues que <see cref="Remove"/> peut retirer, par étiquette.</summary>
    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();

    public ReferenceDefaultLanguage? Default { get; init; }

    /// <summary>Langue de secours de l'interface.</summary>
    public string? Fallback { get; init; }

    /// <summary>Dossiers et ISO.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>Le preset réserve les ajouts à ses sources, même si l'une d'elles manque : Windows Update ne les remplace pas.</summary>
    public bool Limited { get; init; }
}

/// <summary>Langues d'un Windows installé : ce que le preset en demande, et leurs étapes.</summary>
/// <remarks>
/// Démarré : une section du script (<c>Templates/Installed/Languages.ps1</c>). Éteint : les étapes d'une image (<see cref="LanguagePlanner"/>).
/// </remarks>
internal static class InstalledLanguages
{
    /// <summary>Tâches de Windows qui retirent les langues inutilisées.</summary>
    internal static readonly string[] CleanupTasks =
    [
        @"\Microsoft\Windows\AppxDeploymentClient\Pre-staged app cleanup",
        @"\Microsoft\Windows\MUI\LPRemove",
        @"\Microsoft\Windows\LanguageComponentsInstaller\Uninstallation",
    ];

    /// <summary>Stratégies qui les gardent.</summary>
    internal static IReadOnlyList<RegistryOperation> KeepUnused { get; } =
    [
        new() { Key = @"HKLM\SOFTWARE\Policies\Microsoft\Control Panel\International", Name = "BlockCleanupOfUnusedPreinstalledLangPacks", Type = RegistryValueType.DWord, Data = "1" },
        new() { Key = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\TextInput", Name = "AllowLanguageFeaturesUninstall", Type = RegistryValueType.DWord, Data = "0" },
    ];

    /// <summary>Langues demandées ; null s'il n'y en a pas.</summary>
    public static ReferenceLanguages? Reference(PlanContext context)
    {
        if (context.Preset.Languages is not { } options)
        {
            return null;
        }

        var request = RequestOf(context);
        if (!request.ChangesLanguages && request.Features.Count == 0 && string.IsNullOrWhiteSpace(options.Fallback))
        {
            return null;
        }

        var adds = request.AddsPackages || request.Add.Count > 0;
        return new ReferenceLanguages
        {
            Add = [.. request.Add.Select(t => LanguageCatalog.Find(t) is var known ? new ReferenceLanguage(t, NameOf(t), known?.Kind == LanguageKind.Interface, known?.PackageFrom) : null!)],
            Features = [.. request.Features.Select(f => new ReferenceLanguageFeature(f.Identity, $"{(f.Feature == LanguageFeature.Fonts ? f.Tag : LanguageCatalog.NameOf(f.Tag))} : {LanguageCapability.LabelOf(f.Feature)}"))],
            Remove = request.Remove,
            Keep = request.Keep,
            Names = LanguageCatalog.All.Where(l => request.Remove.Any(r => Wildcard.IsMatch(l.Tag, r))).ToDictionary(l => l.Tag, l => l.Name),
            Default = Default(request, options),
            Fallback = string.IsNullOrWhiteSpace(options.Fallback) ? null : LanguageCatalog.Normalize(options.Fallback),
            Sources = adds ? [.. context.LanguageNeeds.Sources.Where(s => s.IsUnusable || s.Suits(context.Target?.Info)).Select(s => s.Path)] : [],
            Limited = adds && context.Preset.Features?.LimitAccess != false && context.LanguageNeeds.Sources.Count > 0,
        };
    }

    /// <summary>
    /// Preset d'une image, pour comparer l'ordinateur qui en vient : le fichier de réponses et les réglages régionaux l'emportent sur la langue par
    /// défaut, et la langue de secours y est déjà. Un retrait ne les atteint pas davantage. Quand chaque édition n'a qu'une langue, l'ordinateur ne dit pas
    /// laquelle il a reçue : elles ne sont pas comparées.
    /// </summary>
    public static Preset ForImage(Preset preset)
    {
        if (preset.Languages is { Layout: LanguageLayout.ImagePerLanguage })
        {
            var single = Serialization.NtlikeJson.Clone(preset);
            (single.Languages.Add, single.Languages.Remove, single.Languages.Default, single.Languages.Fallback) = ([], [], null, null);
            return single;
        }

        if (preset.Languages is not { } options || (string.IsNullOrWhiteSpace(options.Default) && string.IsNullOrWhiteSpace(options.Fallback)))
        {
            return preset;
        }

        var copy = Serialization.NtlikeJson.Clone(preset);
        var settings = preset.Settings;
        var others = new[] { settings?.AllIntl, settings?.UILanguage, settings?.UserLocale, settings?.SystemLocale }
            .Concat(preset.Unattend is { Enabled: true } u ? [u.UILanguage, u.UserLocale, u.SystemLocale] : [])
            .Where(t => !string.IsNullOrWhiteSpace(t));
        if (!string.IsNullOrWhiteSpace(options.Default) && others.Any(t => !LanguageCatalog.Normalize(t!).Equals(LanguageCatalog.Normalize(options.Default), StringComparison.OrdinalIgnoreCase)))
        {
            Forget(options.Default);
            copy.Languages.Default = null;
        }

        if (!string.IsNullOrWhiteSpace(options.Fallback))
        {
            Forget(options.Fallback);
            copy.Languages.Fallback = null;
        }

        return copy;

        void Forget(string tag)
        {
            if (copy.Languages.Remove.Count > 0)
            {
                copy.Languages.Remove.Add("!" + LanguageCatalog.Normalize(tag));
            }
        }
    }

    /// <summary>Un Windows installé reçoit toutes les langues : la répartition par édition ne concerne qu'une image.</summary>
    private static LanguageRequest RequestOf(PlanContext context)
    {
        var info = context.Target?.Info;
        return LanguageRequest.Of(context.Preset.Languages, info?.Languages ?? [], info?.Build, info?.IsServer == true);
    }

    private static string NameOf(string tag) => $"{LanguageCatalog.NameOf(tag)} ({tag})";

    private static ReferenceDefaultLanguage? Default(LanguageRequest request, LanguageOptions options)
    {
        if (request.Default is not { } tag)
        {
            return null;
        }

        var main = InterfaceOf(request, tag);
        var system = LanguagePlanner.IsUnicodeOnly(tag) ? null : tag;
        return new ReferenceDefaultLanguage
        {
            Interface = main,
            Locale = tag,
            SystemLocale = system,
            AccountScript = AccountScript(main, tag),
            AccountXml = AccountXml(main, tag, string.IsNullOrWhiteSpace(options.Fallback) ? null : LanguageCatalog.Normalize(options.Fallback)),
        };
    }

    /// <summary>Langue du système pour cette langue par défaut : une application a celle dont elle dépend ; une simple région n'en a pas.</summary>
    private static string? InterfaceOf(LanguageRequest request, string tag) => LanguageCatalog.Find(tag) switch
    {
        { Kind: LanguageKind.Region } => null,
        { } language when language.IsApp(request.Build) => LanguageRequest.BaseOf(tag, [.. request.Installed, .. request.Add]) ?? tag,
        _ => tag,
    };

    /// <summary>Commandes documentées du module International, dans la session d'un compte ; ses autres langues restent, après celle-ci.</summary>
    private static string AccountScript(string? main, string locale) => InstalledScript.Template("AccountLanguage").TrimStart('\uFEFF')
        .Replace("'@INTERFACE@'", PowerShellLiteral.Quote(main ?? string.Empty), StringComparison.Ordinal)
        .Replace("'@LOCALE@'", PowerShellLiteral.Quote(locale), StringComparison.Ordinal);

    /// <summary>
    /// Fichier d'<c>intl.cpl</c> : le compte qui le lit, copié dans l'écran d'accueil et les prochains comptes. Sans langue du système : elle se règle à
    /// part.
    /// </summary>
    private static string AccountXml(string? main, string locale, string? fallback)
    {
        static string E(string text) => SecurityElement.Escape(text);
        var keyboard = LocaleCatalog.DefaultInputLocale(locale) is { } id && id.Contains(':', StringComparison.Ordinal) ? id : null;
        return "<gs:GlobalizationServices xmlns:gs=\"urn:longhornGlobalizationUnattend\">"
            + "<gs:UserList><gs:User UserID=\"Current\" CopySettingsToDefaultUserAcct=\"true\" CopySettingsToSystemAcct=\"true\"/></gs:UserList>"
            + (main is null ? string.Empty : $"<gs:MUILanguagePreferences><gs:MUILanguage Value=\"{E(main)}\"/>{(fallback is null ? string.Empty : $"<gs:MUIFallback Value=\"{E(fallback)}\"/>")}</gs:MUILanguagePreferences>")
            + (keyboard is null ? string.Empty : $"<gs:InputPreferences><gs:InputLanguageID Action=\"add\" ID=\"{E(keyboard)}\" Default=\"true\"/></gs:InputPreferences>")
            + $"<gs:UserLocale><gs:Locale Name=\"{E(locale)}\" SetAsCurrent=\"true\"/></gs:UserLocale>"
            + "</gs:GlobalizationServices>";
    }

    /// <summary>Remarques d'un Windows démarré : d'où viendra chaque langue, et ce qui ne changera pas.</summary>
    /// <returns>Vrai si une langue ou un composant vient d'un fichier, donc sans les derniers correctifs.</returns>
    public static bool Check(PlanContext context, InstalledRequest options)
    {
        var windows = options.Windows;
        var request = RequestOf(context);
        var needs = context.LanguageNeeds;
        void Add(IssueSeverity severity, string code, string message, string path, string? detail = null) =>
            PlanningSupport.AddIssuesOnce(context, [ShortText.Fit(new ValidationIssue(severity, code, message) { Path = path, Detail = detail })]);
        var waiting = request.Add.Where(t => !request.Installed.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        if (waiting.Count + request.Features.Count > 0)
        {
            PlanningSupport.AddIssuesOnce(context, needs.Issues.Select(ShortText.Fit));
        }

        foreach (var (main, tag) in request.Bases)
        {
            Add(IssueSeverity.Info, LanguageIssueCodes.BaseAdded, $"{main} est ajouté : le module d'interface {tag} en dépend.", "languages.add");
        }

        if (waiting.Count > 0 && (windows.EditionId.Contains("SingleLanguage", StringComparison.OrdinalIgnoreCase) || windows.EditionId.Contains("CountrySpecific", StringComparison.OrdinalIgnoreCase)))
        {
            Add(IssueSeverity.Warning, LanguageIssueCodes.SingleLanguageEdition, $"{windows.EditionId} n'accepte pas d'autre langue d'affichage.", "languages.add", "La licence de cette édition est limitée à sa langue d'origine.");
        }

        var next = request.Default is { } asked ? InterfaceOf(request, asked) : null;
        if (next is null && !request.Remove.Any(Wildcard.HasWildcards))
        {
            foreach (var (tag, role) in new[] { (windows.Language, "d'installation"), (windows.DisplayLanguage, "du système") }.DistinctBy(l => l.Item1, StringComparer.OrdinalIgnoreCase))
            {
                if (request.IsRemoved(LanguageCatalog.Normalize(tag)))
                {
                    Add(IssueSeverity.Warning, LanguageIssueCodes.DefaultRemoved, $"{tag} est retiré alors que c'est la langue {role}.", "languages.remove", "Choisissez une autre langue par défaut, sinon Windows peut refuser le retrait.");
                }
            }
        }

        var usesUpdate = LanguageNeeds.UsesWindowsUpdate(context.Preset, windows, needs.Sources) && !windows.IsServer;
        var unread = needs.Sources.Any(s => s is { Content: null, IsUnusable: false });
        bool InSources(string tag) => needs.Sources.Any(s => s.Content is { } content && s.Suits(context.Target?.Info)
            && (request.Apps.Contains(tag) ? content.FindApp(tag) : content.FindPack(LanguageCatalog.Find(tag) ?? new LanguageInfo { Tag = tag }, windows.IsServer, windows.Architecture)) is not null);
        var absent = waiting.Where(t => !InSources(t)).ToList();
        var updated = usesUpdate ? absent.Where(t => LanguageCatalog.Find(t)?.Kind == LanguageKind.Pack).ToList() : [];
        if (updated.Count > 0)
        {
            Add(IssueSeverity.Info, InstalledIssueCodes.LanguagesFromUpdate, $"{(unread ? "Prises dans Windows Update si les sources ne les ont pas" : "Prises dans Windows Update")} : {PlanningSupport.FormatList(updated, 4)}.", "languages.add");
        }

        var lost = unread ? [] : absent.Except(updated).ToList();
        if (lost.Count > 0)
        {
            Add(IssueSeverity.Warning, InstalledIssueCodes.LanguagesNotFound, $"Aucune source pour {PlanningSupport.FormatList(lost, 4)}.", "languages.sources",
                windows.IsServer ? "Windows Update n'a pas les langues de Windows Server : prenez l'ISO de langues de sa version."
                : "Ajoutez l'ISO « Languages and Optional Features » de cette version" + (context.Preset.Features?.LimitAccess != false ? ", ou permettez Windows Update (features.limitAccess)." : ". Windows Update n'a pas les modules d'interface livrés en application."));
        }

        if (request.Default is not null)
        {
            if (next is { } main && windows.Languages.Count > 0 && !request.Final.Contains(main, StringComparer.OrdinalIgnoreCase))
            {
                Add(IssueSeverity.Warning, LanguageIssueCodes.DefaultMissing, $"La langue par défaut {main} n'est pas installée : ajoutez-la.", "languages.default", $"Langues installées : {string.Join(", ", request.Installed)}.");
            }

            if (!options.Users)
            {
                Add(IssueSeverity.Info, InstalledIssueCodes.LanguageOfAccounts, "Les comptes existants gardent leur langue.", "languages.default", "Cochez « Comptes existants » (--users) pour la changer à leur prochaine session.");
            }
        }

        return unread || waiting.Exists(InSources) || request.Features.Any(f => needs.Sources.Any(s => s.Content?.Find(f, windows.Architecture) is not null));
    }

    /// <summary>
    /// Preset d'un Windows éteint : ses langues et ses mises à jour, sans ce qui ne concerne qu'un support, ni les stratégies que le script écrit.
    /// </summary>
    public static LanguageOptions ForOffline(LanguageOptions options)
    {
        var copy = Serialization.NtlikeJson.Clone(options);
        (copy.Recovery, copy.Setup, copy.KeepUnused, copy.Layout) = (false, false, false, LanguageLayout.Multilingual);
        return copy;
    }

    /// <summary>Parties de <c>languages</c> qui n'existent que dans une image.</summary>
    public static IEnumerable<string> IgnoredParts(LanguageOptions? options, bool online)
    {
        if (options is null)
        {
            yield break;
        }

        if (options.Setup)
        {
            yield return "langues du programme d'installation";
        }

        if (options.Recovery)
        {
            yield return "langues de WinRE";
        }

        if (options.Layout == LanguageLayout.ImagePerLanguage)
        {
            yield return "une édition par langue";
        }

        if (online && options.RetailDefaults && !string.IsNullOrWhiteSpace(options.Default))
        {
            yield return "fuseau horaire de la langue par défaut";
        }
    }
}
