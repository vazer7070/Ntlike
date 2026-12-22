namespace Ntlike.Core.Commands;

/// <summary>Codes stables des problèmes signalés par la planification des commandes libres.</summary>
public static class CommandIssues
{
    /// <summary>Script de la commande introuvable ou illisible (erreur).</summary>
    public const string ScriptMissing = "NTL-CMD-001";

    /// <summary>Commande sans script ni contenu (erreur).</summary>
    public const string Empty = "NTL-CMD-002";

    /// <summary>Jeton <c>{mount}</c> à un moment où aucune image n'est montée (erreur).</summary>
    public const string NoMountedImage = "NTL-CMD-003";

    /// <summary>L'image attendue par la commande n'est pas traitée : commande jamais exécutée (avertissement).</summary>
    public const string StageNotReached = "NTL-CMD-004";
}
