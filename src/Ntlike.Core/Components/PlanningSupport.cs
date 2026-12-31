using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Components;

/// <summary>Aides communes aux planificateurs du module Composants (composants, pilotes, mises à jour).</summary>
internal static class PlanningSupport
{
    /// <summary>Ajoute un problème s'il n'a pas déjà été signalé (même gravité, code, message et chemin) : évite les doublons entre éditions.</summary>
    public static void AddIssueOnce(PlanContext context, IssueSeverity severity, string code, string message, string? path = null, string? detail = null)
    {
        if (context.Issues.Any(i => i.Severity == severity && i.Code == code && i.Message == message && i.Path == path))
        {
            return;
        }

        context.Issues.Add(new ValidationIssue(severity, code, message) { Path = path, Detail = detail });
    }

    /// <summary>Ajoute des problèmes calculés à l'avance, sans doublon.</summary>
    public static void AddIssuesOnce(PlanContext context, IEnumerable<ValidationIssue> issues)
    {
        foreach (var issue in issues)
        {
            AddIssueOnce(context, issue.Severity, issue.Code, issue.Message, issue.Path, issue.Detail);
        }
    }

    /// <summary>
    /// Vrai si le chemin désigne une entrée fournie par l'utilisateur sur l'ordinateur de construction (vérifiable par
    /// <see cref="IPlanInputs"/>) : ni l'espace de travail, ni le support, qui sont produits pendant l'exécution. Les dossiers
    /// <c>Updates</c> et <c>Drivers</c> de l'espace de travail sont remplis avant la planification : ils sont vérifiables.
    /// </summary>
    public static bool IsUserInput(PlanContext context, string path)
    {
        if (!WinPath.IsRooted(path))
        {
            return false;
        }

        if (WinPath.IsUnder(path, context.Layout.Root)
            && !WinPath.IsUnder(path, WinPath.Combine(context.Layout.Root, "Updates"))
            && !WinPath.IsUnder(path, WinPath.Combine(context.Layout.Root, "Drivers")))
        {
            return false;
        }

        return context.MediaRoot is null || !WinPath.IsUnder(path, context.MediaRoot);
    }

    /// <summary>Vrai si les entrées sont lisibles et que le chemin doit être vérifié à la planification.</summary>
    public static bool CanVerify(PlanContext context, string path) => context.Inputs.IsAvailable && IsUserInput(context, path);

    /// <summary>
    /// Développe les jetons d'un chemin fourni par l'utilisateur et le normalise ; un chemin relatif est résolu par rapport
    /// au dossier du preset (<c>{preset}</c>), comme pour les autres fichiers d'entrée. Retourne null (et
    /// <paramref name="mediaUnavailable"/> vrai) si le chemin utilise <c>{media}</c> alors que la source n'a pas de support.
    /// </summary>
    public static string? ExpandPath(PlanContext context, string? raw, out bool mediaUnavailable)
    {
        mediaUnavailable = false;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim();
        if (context.MediaRoot is null && value.Contains("{media}", StringComparison.OrdinalIgnoreCase))
        {
            mediaUnavailable = true;
            return null;
        }

        var expanded = WinPath.Normalize(context.ExpandTokens(value));
        if (!WinPath.IsRooted(expanded))
        {
            expanded = WinPath.Combine(context.ExpandTokens("{preset}"), expanded);
        }

        return WinPath.TrimTrailingSeparator(expanded);
    }

    /// <summary>Build de l'image courante, ou celle d'une édition connue de la demande (boot.wim, dont la build n'est pas lue).</summary>
    public static int? ResolveBuild(PlanContext context) =>
        context.Target?.Build ?? context.Request.KnownImages.Select(i => i.Build).FirstOrDefault(b => b is not null);

    /// <summary>Première build qui a des fonctionnalités à la demande : Windows 10.</summary>
    public const int FirstCapabilityBuild = 10240;

    /// <summary>L'image a des fonctionnalités à la demande ; DISM refuse d'en faire la liste sur une autre.</summary>
    public static bool HasCapabilities(PlanContext context) => !(ResolveBuild(context) < FirstCapabilityBuild);

    /// <summary>L'image a des applications : Windows 8 et suivants, jamais Server Core. DISM refuse d'en faire la liste sur une autre.</summary>
    public static bool HasApps(PlanContext context) => context.Target?.Info?.IsServerCore != true && !(ResolveBuild(context) < 9200);

    /// <summary>
    /// Architecture connue de l'image courante : celle de l'édition lue par <c>Get-ImageInfo</c>, sinon celle d'une
    /// édition connue de la demande (WinRE, boot.wim) ; Unknown si aucune n'est connue (l'architecture par défaut x64 de
    /// la cible n'est alors qu'une supposition et ne doit pas servir à écarter des fichiers).
    /// </summary>
    public static ImageArchitecture KnownArchitecture(PlanContext context)
    {
        if (context.Target?.Info?.Architecture is { } own && own != ImageArchitecture.Unknown)
        {
            return own;
        }

        return context.Request.KnownImages.Select(i => i.Architecture).FirstOrDefault(a => a != ImageArchitecture.Unknown);
    }

    /// <summary>Assemble un script PowerShell ligne par ligne avec des fins de ligne CRLF (sortie identique sur tout système).</summary>
    public static string Script(IEnumerable<string> lines) => string.Concat(lines.Select(l => l + "\r\n"));

    /// <summary>Libellé français d'une architecture.</summary>
    public static string ArchitectureLabel(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Amd64 => "x64",
        ImageArchitecture.Arm64 => "ARM64",
        _ => "inconnue",
    };

    /// <summary>Liste « a, b, c » tronquée (« … et 3 autres »).</summary>
    public static string FormatList(IEnumerable<string> items, int max = 5)
    {
        var list = items.ToList();
        if (list.Count <= max)
        {
            return string.Join(", ", list);
        }

        var rest = list.Count - max;
        return string.Join(", ", list.Take(max)) + $" … et {rest} autre{(rest > 1 ? "s" : string.Empty)}";
    }

    /// <summary>Précision des messages sur un chemin <c>{media}</c> sans support.</summary>
    public const string NoMedia = "« {media} » n'existe que si la source a un support (ISO ou dossier).";

    /// <summary>Précision des messages sur un dossier vide à son premier niveau.</summary>
    public const string NotRecursive = "Les sous-dossiers ne sont pas parcourus (« recurse »).";

    private const int ShortLength = 44;

    /// <summary>Texte entre guillemets français.</summary>
    public static string Quote(string? value) => $"« {value} »";

    /// <summary>Texte entre guillemets, dont la fin est coupée pour tenir dans une phrase.</summary>
    public static string QuoteShort(string value) => Quote(value.Length <= ShortLength ? value : value[..(ShortLength - 1)] + "…");

    /// <summary>Chemin entre guillemets, dont le début est coupé pour tenir dans une phrase.</summary>
    public static string QuotePath(string value) => Quote(value.Length <= ShortLength ? value : "…" + value[^(ShortLength - 1)..]);

    /// <summary>
    /// Littéral PowerShell entre apostrophes. PowerShell ferme aussi une chaîne avec une apostrophe typographique
    /// (‘ ’ ‚ ‛), fréquente dans les noms de fichiers français : elles sont doublées elles aussi.
    /// </summary>
    public static string PowerShellLiteral(string value) => ImagePlanner.PowerShellLiteral(value);

    /// <summary>Libellé court d'une cible pour les messages (ex. « install.wim #6 »).</summary>
    public static string TargetLabel(ImageTarget target) => target.Kind switch
    {
        ImageTargetKind.WinRE => "WinRE",
        ImageTargetKind.BootWinPE => "boot.wim #1 (WinPE)",
        ImageTargetKind.BootSetup => "boot.wim #2 (installation)",
        ImageTargetKind.Kit => "WinPE du kit de déploiement",
        _ => target.Label,
    };
}
