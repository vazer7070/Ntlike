using Ntlike.Core.Planning;

namespace Ntlike.Core.Dism;

/// <summary>
/// Étapes de gestion d'image : préparation d'install.wim (conversion ESD/SWM), montage/démontage (portées),
/// paramètres internationaux et associations, finalisation (renommage, suppression d'éditions, reconstruction, découpage).
/// MODULE : Image (DISM). Stub du squelette : à implémenter.
/// </summary>
public static class ImagePlanner
{
    /// <summary>Avant les éditions : nettoyage des points de montage orphelins, conversion ESD→WIM ou SWM→WIM si nécessaire.</summary>
    public static IEnumerable<PlanStep> PrepareInstallImage(PlanContext context) => [];

    /// <summary>Monte <see cref="PlanContext.Target"/> (ouvre une portée dont le retour arrière démonte sans enregistrer).</summary>
    public static IEnumerable<PlanStep> Mount(PlanContext context) => [];

    /// <summary>Démonte <see cref="PlanContext.Target"/> en enregistrant (ferme la portée).</summary>
    public static IEnumerable<PlanStep> Unmount(PlanContext context) => [];

    /// <summary>Paramètres hors ligne : Set-AllIntl, locales, fuseau horaire, associations d'applications par défaut.</summary>
    public static IEnumerable<PlanStep> ApplySettings(PlanContext context) => [];

    /// <summary>Après les éditions : renommage, suppression des éditions non traitées, reconstruction/compression, découpage SWM.</summary>
    public static IEnumerable<PlanStep> FinalizeInstallImage(PlanContext context) => [];

    /// <summary>Après boot.wim : reconstruction de boot.wim (export de chaque index) pour réduire sa taille.</summary>
    public static IEnumerable<PlanStep> FinalizeBootImage(PlanContext context) => [];
}
