using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Media;

/// <summary>Type d'image : dispose, autour des étapes des modules, ce qu'il faut pour les appliquer et refaire l'image.</summary>
/// <remarks>Une classe par famille de supports. <see cref="Edit"/> les exécute dans une racine ouverte ; <see cref="Payload"/> les
/// écrit pour qu'un installeur les exécute dans le système installé.</remarks>
public abstract class LinuxMedia
{
    /// <summary>Portée des étapes qui ont besoin de la session et du système racine ouvert.</summary>
    public const string ScopeId = "linux";

    /// <summary>Types d'images pris en charge.</summary>
    public abstract IReadOnlyList<LinuxImageKind> Kinds { get; }

    /// <summary>Étapes du plan, de l'ouverture de l'image à l'image refaite.</summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="steps">Étapes des modules, dans leur ordre d'application.</param>
    public abstract IEnumerable<PlanStep> Plan(LinuxPlanContext context, IReadOnlyList<LinuxStep> steps);

    /// <summary>Fichiers que le plan produira : nom montré, chemin sur l'ordinateur.</summary>
    public virtual IReadOnlyList<(string Label, string Path)> Outputs(LinuxPlanContext context) => [];

    /// <summary>Support d'un type d'image, ou null s'il n'est pas encore pris en charge.</summary>
    public static LinuxMedia? For(LinuxImageKind kind) => LinuxMedias.All.FirstOrDefault(m => m.Kinds.Contains(kind));

    /// <summary>Ouvre la session, puis exécute les scripts d'ouverture ; un échec ou une annulation plus loin referme tout.</summary>
    protected static PlanStep Open(LinuxPlanContext context, IReadOnlyList<string> tools, params IReadOnlyList<LinuxScriptAction> scripts) => new()
    {
        Id = context.Common.StepId("linux-open"),
        Title = "Ouverture de l'image",
        Phase = PlanPhase.Mount,
        OpensScope = new ScopeOpen(ScopeId, [new CloseLinuxSessionAction()]),
        Actions = [new OpenLinuxSessionAction { Tools = tools }, .. scripts],
    };

    protected static PlanStep Close(LinuxPlanContext context) => new()
    {
        Id = context.Common.StepId("linux-close"),
        Title = "Fermeture de l'image",
        Phase = PlanPhase.Unmount,
        ClosesScope = new ScopeClose(ScopeId),
        Actions = [new CloseLinuxSessionAction()],
    };

    /// <summary>Une étape de plan par étape de module, exécutée dans la racine ouverte.</summary>
    protected static IEnumerable<PlanStep> Edit(LinuxPlanContext context, IEnumerable<LinuxStep> steps) => steps.Select(step => new PlanStep
    {
        Id = context.Common.StepId(step.Name),
        Title = step.Title,
        Phase = step.Phase,
        OnFailure = step.ContinueOnError ? FailurePolicy.Continue : FailurePolicy.Abort,
        Actions = [new LinuxScriptAction(context.Script(step, LinuxPlace.Root)) { Description = step.Title, Lines = step.Lines }],
    });

    /// <summary>Les mêmes étapes, en fichiers à joindre au support : <c>executer.sh</c>, <c>common.sh</c>, une étape par fichier, <c>inputs/</c>.</summary>
    protected static PlanStep Payload(LinuxPlanContext context, IEnumerable<LinuxStep> steps, string directory)
    {
        var actions = new List<PlanAction>
        {
            Text("executer.sh", LinuxShell.Template("payload.sh"), "Lancement"),
            Text("common.sh", LinuxShell.Common(), "Fonctions communes"),
        };
        foreach (var step in steps)
        {
            var script = context.Script(step, LinuxPlace.Root);
            actions.Add(Text($"{script.Name}.sh", script.Text(), step.Title));
            actions.AddRange(step.Inputs.Select(i => new CopyAction(i.HostPath, WinPath.Combine(directory, "inputs", i.Name)) { Description = i.Name }));
        }

        return new PlanStep
        {
            Id = context.Common.StepId("linux-payload"),
            Title = "Modifications à appliquer après l'installation",
            Phase = PlanPhase.Media,
            Actions = actions,
        };

        WriteTextFileAction Text(string name, string content, string description) =>
            new(WinPath.Combine(directory, name), content) { Encoding = TextFileEncoding.Utf8, Description = description };
    }
}

/// <summary>Types d'images pris en charge. Une équipe remplit sa classe sans modifier cette liste.</summary>
public static class LinuxMedias
{
    public static IReadOnlyList<LinuxMedia> All { get; } = [new CasperMedia(), new InstallerMedia()];
}
