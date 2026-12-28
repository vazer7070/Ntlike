using System.Globalization;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Contexte d'un plan Linux : le contexte commun (preset, espace de travail, secrets, problèmes) et l'image choisie.</summary>
public sealed class LinuxPlanContext(PlanContext common, LinuxImageInfo image)
{
    private int _scripts;
    private LinuxTarget? _target;

    /// <summary>Contexte commun ; <c>FogPublishPlanner</c> et <c>PxePlanner</c> l'emploient tel quel. <c>Target</c> y reste null.</summary>
    public PlanContext Common { get; } = common;

    public Preset Preset => Common.Preset;

    public LinuxOptions Options => Common.Preset.Linux;

    public LinuxImageInfo Image { get; } = image;

    /// <summary>Systèmes modifiés par le plan.</summary>
    public IReadOnlyList<LinuxTarget> Targets { get; } = LinuxTargets.Of(image, common.Preset.Linux.Image);

    /// <summary>Système en cours de planification.</summary>
    public LinuxTarget Target => _target ?? throw new InvalidOperationException("Aucun système en cours (LinuxPlanContext.Target).");

    /// <summary>Le système en cours est le premier du plan : moment de faire ce qui ne doit l'être qu'une fois.</summary>
    public bool IsFirstTarget => _target is not null && ReferenceEquals(_target, Targets[0]);

    /// <summary>Étapes de la fin de l'installation, pour les résultats qui sont un système installé (disque, image FOG).</summary>
    public IReadOnlyList<LinuxStep> InstallSteps { get; internal set; } = [];

    /// <summary>Une ISO est à faire : le preset la produit, ou elle est demandée pour cette construction (<c>--iso</c>).</summary>
    public bool HasIso => Options.Output.Iso.Enabled || !string.IsNullOrWhiteSpace(Common.Request.IsoOutputPath);

    /// <summary>Fichiers https téléchargés avant l'ouverture de l'image.</summary>
    public LinuxDownloads Downloads { get; } = new(common);

    /// <summary>Images de l'ordinateur converties avant l'ouverture de l'image.</summary>
    public LinuxPictures Pictures { get; } = new(common);

    /// <summary>Script exécuté dans l'image ou le système qui construit, numéroté dans l'ordre du plan.</summary>
    public LinuxScript Script(LinuxStep step, LinuxPlace place = LinuxPlace.Root)
    {
        ArgumentNullException.ThrowIfNull(step);
        return new LinuxScript
        {
            Name = Number(step.Name),
            Place = place,
            UsesImageFiles = step.Stage == LinuxStage.Files,
            Body = step.Body,
            Arguments = step.Arguments,
            Inputs = step.Inputs,
            Secrets = step.Secrets,
        };
    }

    /// <summary>Script du système qui construit : montage, paquetage, ISO.</summary>
    /// <param name="name">Nom stable, en minuscules.</param>
    /// <param name="body">Instructions bash : appels des fonctions de <c>Templates/Linux/host</c>.</param>
    /// <param name="hostPaths">Variables dont la valeur est un chemin de l'ordinateur.</param>
    /// <param name="inputs">Fichiers de l'ordinateur, montrés sous <c>$NTL_DIR/inputs/NOM</c>.</param>
    /// <param name="secrets">Secrets, reçus par l'entrée standard.</param>
    public LinuxScript HostScript(
        string name, string body, IReadOnlyDictionary<string, string>? hostPaths = null, IReadOnlyList<LinuxInput>? inputs = null,
        IReadOnlyDictionary<string, string>? secrets = null) => new()
    {
        Name = Number(name),
        Place = LinuxPlace.Host,
        Body = body,
        HostPaths = hostPaths ?? new Dictionary<string, string>(),
        Inputs = inputs ?? [],
        Secrets = secrets ?? new Dictionary<string, string>(),
    };

    /// <summary>Secret en clair, à placer dans <see cref="LinuxStep.Secrets"/> ; null, avec une erreur du plan, s'il ne peut être résolu.</summary>
    public string? Secret(SecretValue? secret, string purpose, string path) => Common.ResolveSecret(secret, purpose, path);

    /// <summary>Contenu secret d'un fichier de l'ordinateur, en base64, à placer dans <see cref="LinuxStep.Secrets"/>.</summary>
    /// <param name="content">Octets donnés à l'étape.</param>
    /// <param name="path">Fichier dont ils sont le contenu exact ; null s'ils en sont calculés.</param>
    public string SecretFile(byte[] content, string? path)
    {
        var text = Convert.ToBase64String(content);
        (Common.Secrets as DeferredSecretResolver)?.AddFile(text, path);
        return text;
    }

    /// <summary>Adresse qui peut contenir un mot de passe : un secret dans ce cas, telle quelle sinon.</summary>
    internal string? SecretUrl(string? url, string purpose, string path) => HasUser(url) ? Secret(SecretValue.FromPlain(url!), purpose, path) : url;

    /// <summary>L'adresse contient un compte (<c>http://compte:passe@proxy</c>).</summary>
    internal static bool HasUser(string? url) => url is not null && url.Contains('@', StringComparison.Ordinal);

    /// <summary>
    /// Chemin absolu sur l'ordinateur : jetons remplacés (<c>{preset}</c>, <c>{workspace}</c>, <c>{output}</c>…), chemin relatif pris dans le dossier
    /// du preset.
    /// </summary>
    public string HostPath(string path)
    {
        // Rien n'est monté pendant la planification d'une image Linux : {mount} reste tel quel.
        var expanded = path.Contains("{mount}", StringComparison.OrdinalIgnoreCase) ? path.Trim() : Common.ExpandTokens(path.Trim());
        return expanded.Length == 0 || WinPath.IsRooted(expanded) ? expanded : WinPath.Combine(Common.ExpandTokens("{preset}"), WinPath.Normalize(expanded));
    }

    /// <summary>Planifie un module pour un système.</summary>
    internal IReadOnlyList<LinuxStep> PlanFor(LinuxTarget target, IEnumerable<LinuxModule> modules)
    {
        _target = target;
        try
        {
            return modules.SelectMany(m => m.Plan(this)).OrderBy(s => s.Stage).ToList();
        }
        finally
        {
            _target = null;
        }
    }

    /// <summary>Le numéro rend le nom unique ; le reste, tiré d'un logiciel ou d'une image, est réduit à ce qu'un script accepte.</summary>
    private string Number(string name) => $"{(++_scripts).ToString("D3", CultureInfo.InvariantCulture)}-{LinuxShell.Slug(name)}";
}
