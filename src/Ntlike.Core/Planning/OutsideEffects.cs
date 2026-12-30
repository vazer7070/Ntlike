using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Planning;

/// <summary>Ce qu'une action fait au-delà de l'image et des fichiers de NTLike (<see cref="PlanAction.Effect"/>). Sans influence sur l'exécution.</summary>
public abstract record OutsideEffect;

/// <summary>Programme écrit ou choisi par l'utilisateur, lancé par la construction.</summary>
/// <param name="Name">Nom donné dans le preset.</param>
/// <param name="Kind">Langage : PowerShell, Cmd, Dism, script Linux.</param>
/// <param name="Text">Fichier lancé, ou texte du preset.</param>
/// <param name="IsFile"><paramref name="Text"/> est le chemin d'un fichier.</param>
/// <param name="Arguments">Arguments, tels qu'ils sont dans le preset.</param>
public sealed record UserProgramEffect(string Name, string Kind, string Text, bool IsFile, string? Arguments) : OutsideEffect;

/// <summary>Écriture, envoi ou réglage hors de l'espace de travail.</summary>
/// <param name="Where">Dossier, partage ou serveur.</param>
public sealed record DestinationEffect(string Where) : OutsideEffect;

/// <summary>Dossier de l'espace de travail dont tout le contenu est remplacé ou effacé.</summary>
/// <param name="Folder">Dossier.</param>
public sealed record ReplacedFolderEffect(string Folder) : OutsideEffect;

/// <summary>Effets d'un plan au-delà de l'image et de l'espace de travail, quelle que soit la phase de l'étape qui les porte.</summary>
public static class OutsideEffects
{
    /// <summary>Chaque effet une seule fois, dans l'ordre du plan. Un fichier neuf produit sur un disque de cet ordinateur n'en est pas un.</summary>
    public static IReadOnlyList<OutsideEffect> Of(BuildPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var root = plan.Layout.Root;
        var outputs = (plan.Contents?.Outputs ?? []).Select(o => o.Path).ToList();

        // La source modifiée, l'image montée et les fichiers produits sont déjà connus : ce sont les demandes de cette construction.
        List<string> known =
        [
            root,
            .. plan.Contents is { ModifiesSource: true } contents ? new[] { contents.SourcePath } : [],
            .. plan.Steps.Select(s => s.OpensScope?.MountDirectory).OfType<string>(),
            .. outputs.Select(WinPath.GetDirectoryName).OfType<string>(),
        ];
        var effects = new List<OutsideEffect>();
        effects.AddRange(outputs.Prepend(root).Where(WinPath.IsUnc).Where(p => p == root || !WinPath.IsUnder(p, root)).Select(p => new DestinationEffect(p)));
        foreach (var action in plan.AllActions)
        {
            if (action.Effect is { } effect)
            {
                effects.Add(effect);
            }
            else if (Destination(action) is { } path && WinPath.IsRooted(path) && !known.Exists(k => WinPath.IsUnder(path, k)))
            {
                effects.Add(new DestinationEffect(path));
            }
        }

        return [.. effects.Distinct()];
    }

    /// <summary>L'étape écrit, envoie ou règle quelque chose hors de l'espace de travail : serveur, partage, autre dossier.</summary>
    internal static bool LeavesWorkspace(PlanStep step, WorkspaceLayout layout) => step.Actions.Exists(a =>
        a.Effect is DestinationEffect || (a.Effect is null && Destination(a) is { } path && WinPath.IsRooted(path) && !WinPath.IsUnder(path, layout.Root)));

    private static string? Destination(PlanAction action) => action switch
    {
        WriteTextFileAction file => file.Path,
        CopyAction copy => copy.Destination,
        CreateDirectoryAction directory => directory.Path,
        DeletePathAction deleted => deleted.Path,
        WriteLinuxNetworkAction network => network.Settings.Folder,
        _ => null,
    };
}
