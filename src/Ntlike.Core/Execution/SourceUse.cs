using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Fichier qu'une étape déjà faite a lu, remplacé depuis.</summary>
/// <param name="Path">Fichier ou dossier d'aujourd'hui.</param>
/// <param name="IsSource">C'est la source de la construction.</param>
/// <param name="Step">Première étape qui s'en est servie (index) : la refaire, elle et les suivantes, donne l'image du nouveau fichier.</param>
public sealed record ReplacedFile(string Path, bool IsSource, int Step);

/// <summary>Ce que les étapes d'un plan lisent et écrivent dans sa source, pour savoir si quelqu'un d'autre l'a remplacée.</summary>
/// <remarks>
/// Le journal garde l'état de la source après chaque étape finie. Une source modifiée sur place peut donc être comparée elle aussi, sauf si
/// l'étape coupée y écrivait : d'après le plan, elle enregistre une image qui s'y trouve (<see cref="PlanStep.Commits"/>,
/// <see cref="PlanStep.ClosesScope"/>), y a une destination, ou la nomme dans une commande. Une étape qui ne fait que la lire le dit
/// (<see cref="PowerShellAction.Reads"/>) ou est d'une phase qui n'y écrit jamais ; dans le doute, rien n'est signalé.
/// </remarks>
internal static class SourceUse
{
    /// <summary>La source n'est plus le fichier que la construction a laissé, et ce n'est pas elle qui l'a modifiée.</summary>
    public static bool IsReplaced(BuildJournal journal, BuildPlan plan, IFileSystem files)
    {
        if (journal.Sources.FirstOrDefault() is not { Files: > 0 } then || plan.Contents is not { AlreadyMounted: false, Installed: false } contents)
        {
            return false;
        }

        var now = files.GetStamp(contents.SourcePath);
        if (now == then.Stamp || !journal.ModifiesSource)
        {
            return now != then.Stamp;
        }

        // Un espace de travail dans la source la change sans cesse.
        if (WinPath.IsUnder(plan.Layout.Root, contents.SourcePath))
        {
            return false;
        }

        // Windows peut n'écrire la date d'une image montée qu'à sa fermeture, après le dernier relevé : la taille fait foi.
        if (now is not null && (now.Bytes, now.Files) == (then.Bytes, then.Files)
            && journal.OpenScopes.Exists(s => s.ImageFile is { } image && WinPath.IsUnder(image, contents.SourcePath)))
        {
            return false;
        }

        // En échec ou annulée, l'état d'après le retour arrière est au journal.
        if (journal.State != BuildState.Running || journal.CutStep is not (>= 0 and var cut))
        {
            return true;
        }

        var name = StepFingerprint.Name(journal.Steps[cut].Id);
        return plan.Steps.Find(s => StepFingerprint.Name(s.Id) == name) is { } step && !Writes(plan, step, contents.SourcePath)
            && (!Mounts(step, contents.SourcePath) || now is null || (now.Bytes, now.Files) != (then.Bytes, then.Files));
    }

    /// <summary>Première étape gardée (index) qui s'est servie de la source ; -1 sinon.</summary>
    public static int FirstKept(BuildJournal journal, BuildPlan plan) =>
        plan.Contents?.SourcePath is { } source ? Enumerable.Range(0, plan.Steps.Count).FirstOrDefault(i => IsDone(journal.Steps[i]) && Uses(plan, plan.Steps[i], source), -1) : -1;

    /// <summary>L'étape a fait son travail.</summary>
    public static bool IsDone(JournalStep step) => step.State is JournalStepState.Succeeded or JournalStepState.Warnings;

    /// <summary>L'étape lit la source ou y écrit.</summary>
    private static bool Uses(BuildPlan plan, PlanStep step, string source) =>
        Mounts(step, source) || SavesInto(plan, step, source) || step.Actions.Concat(step.Finally).Any(a => StepFingerprint.Texts(a).Any(t => Names(t, source)));

    /// <summary>L'étape peut écrire dans la source.</summary>
    internal static bool Writes(BuildPlan plan, PlanStep step, string source) =>
        SavesInto(plan, step, source)
        || (step.Phase is not (PlanPhase.Mount or PlanPhase.Artifacts or PlanPhase.Publish) && step.Actions.Concat(step.Finally).Any(a => a switch
        {
            { Effect: UserProgramEffect } => true,
            CopyAction copy => WinPath.IsUnder(copy.Destination, source),
            PowerShellAction script when script.Reads.Any(r => WinPath.IsUnder(r, source)) => false,
            _ => StepFingerprint.Texts(a).Any(t => Names(t, source)),
        }));

    /// <summary>L'étape monte une image de la source ; le montage peut en changer la date, jamais la taille.</summary>
    private static bool Mounts(PlanStep step, string source) => step.OpensScope?.ImageFile is { } image && WinPath.IsUnder(image, source);

    private static bool SavesInto(BuildPlan plan, PlanStep step, string source) =>
        (step.Commits?.ScopeId ?? step.ClosesScope?.ScopeId) is { } scope && plan.Steps.Exists(s => s.OpensScope?.ScopeId == scope && Mounts(s, source));

    /// <summary>Le texte nomme ce chemin ou un fichier de ce dossier, tel quel, dans un littéral PowerShell ou en JSON.</summary>
    private static bool Names(string text, string path)
    {
        var (name, all) = (Plain(WinPath.TrimTrailingSeparator(WinPath.Normalize(path))), Plain(text));
        return Holds(name) || (MediaScripts.Literal(name)[1..^1] is var literal && literal != name && Holds(literal));

        static string Plain(string value) => value.Replace('/', '\\').Replace(@"\\", @"\", StringComparison.Ordinal);

        bool Holds(string value)
        {
            for (var at = all.IndexOf(value, StringComparison.OrdinalIgnoreCase); at >= 0; at = all.IndexOf(value, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                // « D:\Win » n'est pas nommé par « D:\Win11 ».
                if (at + value.Length == all.Length || value.EndsWith('\\') || !(char.IsLetterOrDigit(all[at + value.Length]) || all[at + value.Length] is '-' or '_' or '.'))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
