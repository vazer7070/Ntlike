using System.Text.RegularExpressions;
using Ntlike.Core.Dism;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Registry;

/// <summary>Contrôle d'un paramètre système : problèmes que signalerait la planification et effet attendu dans l'image.</summary>
/// <param name="Issues">Problèmes, dans l'ordre de la planification.</param>
/// <param name="Effect">Ce qui sera fait (ex. « Copié vers Windows\Web\Wallpaper\fond.jpg »), ou null si rien n'est prévu.</param>
public sealed record SettingCheck(IReadOnlyList<ValidationIssue> Issues, string? Effect)
{
    /// <summary>Rien à contrôler (champ vide).</summary>
    public static SettingCheck None { get; } = new([], null);
}

/// <summary>
/// Contrôle les paramètres système un par un en interrogeant les planificateurs de NTLike : les messages affichés près des
/// champs sont ceux qu'aurait le plan, et l'effet annoncé est celui des étapes produites. Les fichiers d'entrée sont lus en
/// arrière-plan ; rien n'est modifié.
/// </summary>
public sealed partial class SystemSettingsInspector
{
    private const string UiLanguageMissing = "NTL-DISM-015";

    /// <summary>Règles présentes à la fois dans la planification (clé) et dans la validation du preset (valeur).</summary>
    private static readonly Dictionary<string, string> SameRules = new(StringComparer.Ordinal)
    {
        ["NTL-DISM-014"] = "NTL-DISM-104",
        [RegistryIssueCodes.FileDestinationInvalid] = "NTL-FILE-102",
        [RegistryIssueCodes.FileDestinationCritical] = "NTL-FILE-106",
        [RegistryIssueCodes.StartLayoutInvalid] = "NTL-FILE-103",
        [RegistryIssueCodes.StartLayoutMismatch] = "NTL-FILE-103",
        [RegistryIssueCodes.OemLogoFormat] = "NTL-FILE-105",
    };

    private readonly ProjectSession _session;
    private readonly IPlanInputs _inputs;
    private readonly PresetPathResolver _paths;

    public SystemSettingsInspector(ProjectSession session, IPlanInputs inputs, PresetPathResolver paths)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>
    /// Vérifie qu'une langue d'interface est installée dans l'édition visée : DISM refuse sinon de la définir. Sans édition
    /// connue, rien n'est signalé. Aucun accès au disque.
    /// </summary>
    public IReadOnlyList<ValidationIssue> CheckInstalledLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return [];
        }

        var context = CreateContext(new SystemSettingsOptions { UILanguage = language });
        _ = ImagePlanner.ApplySettings(context).ToList();
        return context.Issues.Where(i => i.Code == UiLanguageMissing).ToList();
    }

    /// <summary>Contrôle le fichier d'associations d'applications par défaut.</summary>
    public Task<SettingCheck> CheckAssociationsAsync(string? path, CancellationToken cancellationToken = default) =>
        CheckAsync(path, p => new SystemSettingsOptions { DefaultAppAssociations = p }, ImagePlanner.ApplySettings, (context, _) =>
        {
            var file = FilesPlanner.ResolveInputPath(context, path!);
            var count = _inputs.TryReadText(file) is { } text ? AssociationRegex().Count(text) : 0;
            return count switch
            {
                0 => null,
                1 => "1 association, appliquée aux comptes créés après l'installation.",
                _ => $"{count} associations, appliquées aux comptes créés après l'installation.",
            };
        }, cancellationToken);

    /// <summary>Contrôle la disposition du menu Démarrer.</summary>
    public Task<SettingCheck> CheckStartLayoutAsync(string? path, CancellationToken cancellationToken = default) =>
        CheckAsync(path, p => new SystemSettingsOptions { StartLayout = p }, FilesPlanner.CopyFiles, (_, copies) =>
            $"Copiée dans le profil par défaut sous le nom {WinPath.GetFileName(copies[0].Destination)}.{Unverified(path)}", cancellationToken);

    /// <summary>Contrôle le logo du fabricant.</summary>
    public Task<SettingCheck> CheckOemLogoAsync(string? path, CancellationToken cancellationToken = default) =>
        CheckAsync(path, p => new SystemSettingsOptions { Oem = new OemInformation { LogoPath = p } }, FilesPlanner.CopyFiles, (context, copies) =>
            $"Copié vers {InImage(context, copies[0])}.{Unverified(path)}", cancellationToken);

    /// <summary>Contrôle le dossier <c>$OEM$</c>.</summary>
    public Task<SettingCheck> CheckOemFolderAsync(string? path, CancellationToken cancellationToken = default) =>
        CheckAsync(path, p => new SystemSettingsOptions { OemFolder = p }, FilesPlanner.CopyFiles, (context, copies) =>
        {
            var targets = copies.Select(c => WinPath.GetFileName(c.Source) + (InImage(context, c) is { Length: > 0 } folder
                ? $" dans le dossier {folder}"
                : " à la racine du lecteur système"));
            return $"Fusionné dans l'image : {string.Join(", ", targets)}.";
        }, cancellationToken);

    /// <summary>Contrôle une copie de fichier ou de dossier.</summary>
    public Task<SettingCheck> CheckCopyAsync(string source, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        var settings = new SystemSettingsOptions { Files = { new FileCopy { Source = source, Destination = destination } } };
        return PlanAsync(settings, FilesPlanner.CopyFiles, (context, copies) =>
        {
            var target = InImage(context, copies[0]);
            return (_inputs.DirectoryExists(copies[0].Source) ? $"Contenu copié dans le dossier {target}." : $"Copié vers {target}.") + Unverified(source);
        }, cancellationToken);
    }

    /// <summary>
    /// Réunit les problèmes de la validation du preset et ceux de la planification sans dire deux fois la même chose : pour une
    /// même règle, le plus grave est gardé.
    /// </summary>
    public static IReadOnlyList<ValidationIssue> Merge(IEnumerable<ValidationIssue> presetIssues, IEnumerable<ValidationIssue> planIssues)
    {
        ArgumentNullException.ThrowIfNull(presetIssues);
        ArgumentNullException.ThrowIfNull(planIssues);
        var merged = presetIssues.ToList();
        foreach (var issue in planIssues)
        {
            var twin = SameRules.TryGetValue(issue.Code, out var code) ? merged.Find(i => i.Code == code) : null;
            if (twin is not null && twin.Severity >= issue.Severity)
            {
                continue;
            }

            if (twin is not null)
            {
                merged.Remove(twin);
            }

            merged.Add(issue);
        }

        return merged.OrderByDescending(i => i.Severity).ToList();
    }

    private Task<SettingCheck> CheckAsync(
        string? path,
        Func<string, SystemSettingsOptions> settings,
        Func<PlanContext, IEnumerable<PlanStep>> plan,
        Func<PlanContext, IReadOnlyList<CopyAction>, string?> describe,
        CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(path)
            ? Task.FromResult(SettingCheck.None)
            : PlanAsync(settings(path), plan, describe, cancellationToken);

    private Task<SettingCheck> PlanAsync(
        SystemSettingsOptions settings,
        Func<PlanContext, IEnumerable<PlanStep>> plan,
        Func<PlanContext, IReadOnlyList<CopyAction>, string?> describe,
        CancellationToken cancellationToken)
    {
        // L'état du projet est lu sur le fil appelant ; le preset du contexte n'est partagé avec personne.
        var context = CreateContext(settings);
        return Task.Run(() => Plan(context, plan, describe), cancellationToken);
    }

    private static SettingCheck Plan(
        PlanContext context,
        Func<PlanContext, IEnumerable<PlanStep>> plan,
        Func<PlanContext, IReadOnlyList<CopyAction>, string?> describe)
    {
        string? effect = null;
        try
        {
            var steps = plan(context).ToList();
            if (steps.Count > 0)
            {
                var copies = steps.SelectMany(s => s.Actions).OfType<CopyAction>().ToList();
                effect = copies.Count > 0 || context.Preset.Settings.DefaultAppAssociations is not null ? describe(context, copies) : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            context.AddIssue(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Lecture impossible : {ex.Message}");
        }

        // Sans édition choisie, « build inconnue » n'apprend rien : l'effet annoncé donne déjà le nom du fichier copié.
        var issues = context.Issues.Where(i => i.Code != RegistryIssueCodes.StartLayoutBuildUnknown).ToList();
        return new SettingCheck(issues, effect);
    }

    private PlanContext CreateContext(SystemSettingsOptions settings)
    {
        var context = _paths.CreateContext(new Preset { Settings = settings }, _inputs);
        var edition = TargetEdition.Of(_session);
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = _session.Mounted?.ImageFile ?? context.InstallImagePath,
            Index = edition?.Index ?? 1,
            MountDirectory = _session.Mounted?.MountDirectory ?? context.Layout.MountDirectoryFor(ImageTargetKind.Install),
            Name = edition?.Name,
            Build = edition?.Build,
            Info = edition,
        });
        return context;
    }

    /// <summary>Précision pour une source créée pendant la construction (support extrait, dossier temporaire…).</summary>
    private static string Unverified(string? source) =>
        PresetPathResolver.IsKnownAtRunTimeOnly(source) ? " La source sera vérifiée pendant la construction." : string.Empty;

    /// <summary>Destination relative à la racine de l'image (vide pour la racine).</summary>
    private static string InImage(PlanContext context, CopyAction copy)
    {
        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(context.RequireTarget().MountDirectory));
        var full = WinPath.Normalize(copy.Destination);
        return WinPath.IsUnder(full, root) ? full[root.Length..].Trim(WinPath.Separator) : full;
    }

    [GeneratedRegex(@"<Association\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AssociationRegex();
}
