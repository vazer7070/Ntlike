using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Files;

/// <summary>Fichiers fournis par l'utilisateur sur l'ordinateur de construction.</summary>
internal static class HostInputs
{
    /// <summary>
    /// Vrai si l'existence du fichier peut être vérifiée pendant la planification : entrées lisibles, et chemin qui n'est pas
    /// produit par la construction (support, espace de travail, image montée).
    /// </summary>
    public static bool IsCheckable(PlanContext context, string source) =>
        context.Inputs.IsAvailable
        && !WinPath.IsUnder(source, context.Layout.Root)
        && !(context.MediaRoot is { } media && WinPath.IsUnder(source, media))
        && !(context.Target is { } target && WinPath.IsUnder(source, target.MountDirectory));

    /// <summary>Vrai si le fichier ou le dossier manque avec certitude.</summary>
    public static bool IsMissing(PlanContext context, string source) =>
        IsCheckable(context, source) && !context.Inputs.FileExists(source) && !context.Inputs.DirectoryExists(source);
}
