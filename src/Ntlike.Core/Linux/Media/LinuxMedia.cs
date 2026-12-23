using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Output;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>Type d'image : dispose, autour des étapes des modules, ce qu'il faut pour les appliquer et refaire l'image.</summary>
/// <remarks>Une classe par famille de supports. <see cref="Edit"/> exécute les étapes dans une racine ouverte ; <see cref="Payload"/> les
/// écrit pour qu'un installeur les exécute dans le système installé.</remarks>
public abstract class LinuxMedia
{
    /// <summary>Portée des étapes qui ont besoin de la session : une seule par plan.</summary>
    public const string ScopeId = "linux";

    /// <summary>Dossier des étapes jointes à un support, depuis sa racine.</summary>
    public const string PayloadFolder = "ntlike";

    /// <summary>Types d'images pris en charge.</summary>
    public abstract IReadOnlyList<LinuxImageKind> Kinds { get; }

    /// <summary>Étapes du plan, de l'ouverture de l'image à l'image refaite.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="work">Ce que les modules demandent.</param>
    public abstract IEnumerable<PlanStep> Plan(LinuxPlanContext context, LinuxWork work);

    /// <summary>Fichiers que le plan produira : nom montré, chemin sur l'ordinateur.</summary>
    public virtual IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) => [];

    /// <summary>Support d'un type d'image, ou null s'il n'est pas encore pris en charge.</summary>
    public static LinuxMedia? For(LinuxImageKind kind) => LinuxMedias.All.FirstOrDefault(m => m.Kinds.Contains(kind));

    /// <summary>Fichier produit : le chemin choisi, sinon le nom du preset dans le dossier de sortie, ou dans le dossier choisi (« / » ou « \ » à la fin).</summary>
    protected internal static string OutputPath(LinuxPlanContext context, string? path, string extension)
    {
        var name = IsoOutputPath.SanitizeFileName(context.Preset.Name) + extension;
        if (path is not { Length: > 0 })
        {
            return WinPath.Combine(context.Common.Layout.OutputDirectory, name);
        }

        var chosen = context.HostPath(path);
        return chosen.EndsWith('/') || chosen.EndsWith('\\') ? chosen + name : chosen;
    }

    /// <summary>ISO produite : chemin demandé pour cette construction, sinon celui du preset, sinon son nom.</summary>
    protected internal static string IsoPath(LinuxPlanContext context)
    {
        var path = OutputPath(context, context.Common.Request.IsoOutputPath is { Length: > 0 } asked ? asked : context.Options.Output.Iso.Path, ".iso");
        return WinPath.GetExtension(path).Length > 0 ? path : path + ".iso";
    }

    /// <summary>Contenu de l'ISO livré à part.</summary>
    protected internal static string ContentPath(LinuxPlanContext context)
    {
        var extension = context.Options.Output.Content.Format switch { LinuxContentFormat.TarGz => ".tar.gz", LinuxContentFormat.TarZst => ".tar.zst", LinuxContentFormat.Zip => ".zip", _ => string.Empty };
        return OutputPath(context, context.Options.Output.Content.Path, "-contenu" + extension);
    }

    /// <summary>ISO et son contenu, quand ils sont demandés.</summary>
    protected static IReadOnlyList<(string Label, string Path)> IsoOutputs(LinuxPlanContext context) =>
    [
        .. context.Options.Output.Iso.Enabled ? new[] { ("ISO", IsoPath(context)) } : [],
        .. context.Options.Output.Content.Enabled ? new[] { ("Contenu de l'ISO", ContentPath(context)) } : [],
    ];

    /// <summary>Ouvre la session, puis exécute les scripts d'ouverture ; un échec ou une annulation plus loin referme tout.</summary>
    protected static PlanStep Open(LinuxPlanContext context, IReadOnlyList<string> tools, params IReadOnlyList<LinuxScriptAction> scripts) => Open(context, tools, null, scripts);

    /// <param name="space">Place nécessaire sur le système qui construit, en octets ; null = environ trois fois la source.</param>
    protected static PlanStep Open(LinuxPlanContext context, IReadOnlyList<string> tools, long? space, params IReadOnlyList<LinuxScriptAction> scripts) => new()
    {
        Id = context.Common.StepId("linux-open"),
        Title = "Ouverture du système Linux",
        Phase = PlanPhase.Prepare,
        OpensScope = new ScopeOpen(ScopeId, [new CloseLinuxSessionAction()]),
        Actions = [new OpenLinuxSessionAction { Tools = tools, Source = context.Common.Request.SourcePath, Space = space }, .. scripts],
    };

    protected static PlanStep Close(LinuxPlanContext context) => new()
    {
        Id = context.Common.StepId("linux-close"),
        Title = "Fermeture du système Linux",
        Phase = PlanPhase.Unmount,
        ClosesScope = new ScopeClose(ScopeId),
        Actions = [new CloseLinuxSessionAction()],
    };

    /// <summary>Étape du système qui construit : montage, paquetage, ISO.</summary>
    protected static PlanStep Host(LinuxPlanContext context, LinuxTarget? target, string name, string title, PlanPhase phase, LinuxScript script, params IReadOnlyList<string> lines) => new()
    {
        Id = context.Common.StepId("linux-" + name),
        Title = title,
        Phase = phase,
        TargetLabel = target?.Name,
        IsLongRunning = phase is PlanPhase.Export or PlanPhase.Iso,
        Actions = [new LinuxScriptAction(script) { Description = title, Lines = lines }],
    };

    /// <summary>Une étape de plan par étape de module, exécutée dans la racine ouverte.</summary>
    protected static IEnumerable<PlanStep> Edit(LinuxPlanContext context, LinuxTargetWork work) => work.Steps.Select(step => new PlanStep
    {
        Id = context.Common.StepId(step.Name),
        Title = step.Title,
        Phase = step.Phase,
        TargetLabel = work.Target.Name,
        IsLongRunning = step.IsLongRunning,
        OnFailure = step.ContinueOnError ? FailurePolicy.Continue : FailurePolicy.Abort,
        Actions = [new LinuxScriptAction(context.Script(step, step.Place)) { Description = step.Title, Lines = step.Lines }],
    });

    /// <summary>Les mêmes étapes, en fichiers à joindre au support, sous <see cref="PayloadFolder"/>.</summary>
    protected static IReadOnlyList<LinuxFile> Payload(LinuxPlanContext context, IEnumerable<LinuxStep> steps) => LinuxPayload
        .Files(context, steps)
        .Select(f => new LinuxFile { Path = $"{PayloadFolder}/{f.Path}", Content = f.Content, Source = f.Source, Mode = f.Mode, Sensitive = f.Sensitive })
        .ToList();

    /// <summary>
    /// Refait l'ISO de la source : <paramref name="files"/>, calculés au moment du plan, et ce que les étapes ont laissé sous
    /// <c>$NTL_OUT/media</c> et <c>$NTL_SESSION/media</c>, sans <paramref name="remove"/> (chemins ou motifs depuis la racine du support ;
    /// « ! » devant ceux à garder). La nouvelle image est contrôlée, puis prend son nom.
    /// </summary>
    /// <param name="script">Instructions exécutées une fois les fichiers en place, avant l'ISO.</param>
    protected static IEnumerable<PlanStep> RebuildIso(LinuxPlanContext context, IEnumerable<LinuxFile> files, IEnumerable<string> remove, string? script = null) =>
        [.. PlaceContent(context, files, remove, script), .. BuildIso(context)];

    /// <summary>Première partie de <see cref="RebuildIso"/> : le contenu du support ; aucune étape s'il ne change pas.</summary>
    protected static IEnumerable<PlanStep> PlaceContent(LinuxPlanContext context, IEnumerable<LinuxFile> files, IEnumerable<string> remove, string? script = null)
    {
        if (IsoOutputs(context).Count == 0)
        {
            yield break;
        }

        var list = files.ToList();
        var removed = remove.Where(r => r.Trim().Length > 0).Select(r => r.Trim() is ['!', .. var kept] ? "!/" + kept.TrimStart('/') : "/" + r.Trim().TrimStart('/')).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count + removed.Count == 0 && script is null)
        {
            yield break;
        }

        var source = new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath };
        var content = LinuxFileScript.For(list, string.Empty, "media");
        var body = new List<string> { "NTL_TARGET=$NTL_SESSION/media\nmkdir -p -- \"$NTL_TARGET\"" };
        body.AddRange(new[] { content.Body, removed.Count > 0 ? "ntl_write /.remove 0644 " + LinuxShell.Quote(string.Join('\n', removed) + "\n") : string.Empty, script ?? string.Empty }.Where(b => b.Length > 0));
        yield return Host(
            context, null, "media", "Contenu du support", PlanPhase.Media,
            context.HostScript("media", string.Join('\n', body), source, content.Inputs, content.Secrets),
            [.. list.Select(f => "/" + f.Path), .. removed.Select(r => r[0] == '!' ? "gardé : " + r[1..] : "retrait de " + r)]);
    }

    /// <summary>Seconde partie de <see cref="RebuildIso"/> : l'ISO sous un nom provisoire, puis son contrôle, qui lui donne son nom.</summary>
    protected static IEnumerable<PlanStep> BuildIso(LinuxPlanContext context)
    {
        var (iso, extra) = (context.Options.Output.Iso, context.Options.Output.Content);
        if (!iso.Enabled && !extra.Enabled)
        {
            yield break;
        }

        // Sans ISO à livrer, son contenu passe quand même par une image, contrôlée comme elle.
        var path = IsoPath(context);
        var paths = new Dictionary<string, string> { ["SOURCE"] = context.Common.Request.SourcePath };
        var output = "$NTL_SESSION/content.iso";
        if (iso.Enabled)
        {
            (paths["OUTPUT"], output) = (path, "$OUTPUT");
        }

        var step = Host(
            context, null, "iso", "Création de l'ISO", PlanPhase.Iso,
            context.HostScript("iso", $"ntl_build_iso \"$SOURCE\" \"{output}\" {LinuxShell.Quote(iso.Label)}", new Dictionary<string, string>(paths)),
            iso.Enabled ? [path] : []);
        yield return new PlanStep
        {
            Id = step.Id,
            Title = step.Title,
            Phase = step.Phase,
            IsLongRunning = true,
            Actions = step.Actions,
            DiskSpace = iso.Enabled && context.Image.Layers.Sum(l => l.Size) is > 0 and var size ? [new DiskSpaceNeed(path, size)] : [],
        };
        var deliver = $"ntl_deliver_iso \"$SOURCE\" \"{output}\"{(iso.Check ? string.Empty : " --unchecked")}";
        IReadOnlyList<string> lines = iso.Check ? ["Démarrage, sommes, systèmes, menus, dépôt"] : ["Sans contrôle"];
        if (extra.Enabled)
        {
            paths["OUTPUT_CONTENT"] = ContentPath(context);
            deliver += $"\nntl_content_save \"{output}\" {extra.Format.ToString().ToLowerInvariant()} \"$OUTPUT_CONTENT\" {Math.Max(0, extra.SplitMegabytes)}"
                + string.Concat((extra.NetworkOnly ? LinuxOutputFiles.NetworkPaths(context.Image) : []).Select(p => " " + LinuxShell.Quote(p)));
            lines = [.. lines, ContentPath(context)];
        }

        yield return Host(context, null, "check", iso.Enabled ? "Contrôle de l'ISO" : "Contenu de l'ISO", PlanPhase.Iso, context.HostScript("check", deliver, paths), lines);
    }

    /// <summary>Écrit des fichiers dans un dossier de l'ordinateur.</summary>
    protected static PlanStep Write(LinuxPlanContext context, string title, string directory, IEnumerable<LinuxFile> files) => new()
    {
        Id = context.Common.StepId("linux-files"),
        Title = title,
        Phase = PlanPhase.Media,
        Actions = files.Select(PlanAction (f) =>
        {
            var path = WinPath.Combine([directory, .. f.Path.Split('/')]);
            return f.Source is { } source
                ? new CopyAction(source, path) { Description = f.Path }
                : new WriteTextFileAction(path, f.Content ?? string.Empty) { Encoding = TextFileEncoding.Utf8, Sensitive = f.Sensitive, Description = f.Path };
        }).ToList(),
    };
}

/// <summary>Types d'images pris en charge. Une équipe remplit sa classe sans modifier cette liste.</summary>
public static class LinuxMedias
{
    public static IReadOnlyList<LinuxMedia> All { get; } =
    [
        new CasperMedia(),
        new DebianLiveMedia(),
        new DebianInstallerMedia(),
        new AnacondaMedia(),
        new FedoraLiveMedia(),
        new SuseMedia(),
        new ArchisoMedia(),
        new RootMedia(),
        new DiskMedia(),
    ];
}
