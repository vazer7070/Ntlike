namespace Ntlike.Core.Presets;

/// <summary>Déroulement de la construction, commun à Windows et à Linux : rapport, inventaires, identité, points de reprise.</summary>
public sealed class PresetBuildOptions
{
    /// <summary>Écrit le rapport de la construction (HTML et JSON) à côté du résultat.</summary>
    public bool Report { get; set; } = true;

    /// <summary>
    /// Relève le contenu de chaque édition à son ouverture et avant sa fermeture, pour le rapport : applications, capacités, fonctionnalités,
    /// paquets, pilotes, services, tâches, tailles. Images Windows.
    /// </summary>
    public bool Inventory { get; set; } = true;

    /// <summary>
    /// Écrit dans l'image l'identifiant de la construction, le nom du preset, la date et la version de NTLike :
    /// <c>HKLM\SOFTWARE\NTLike\Build</c>, ou <c>/etc/ntlike-build</c> sous Linux.
    /// </summary>
    public bool ImageIdentity { get; set; } = true;

    /// <summary>Point d'où reprendre une construction interrompue, gardé après les mises à jour. Images Windows.</summary>
    public ResumePointKind ResumePoint { get; set; }
}

/// <summary>Point de reprise gardé au milieu d'une édition.</summary>
public enum ResumePointKind
{
    /// <summary>Aucun : une édition dont l'image montée est perdue est refaite depuis son montage.</summary>
    None,

    /// <summary>Les modifications sont enregistrées dans install.wim (<c>dism /Commit-Image</c>), l'image restant montée.</summary>
    Commit,

    /// <summary>De même, puis install.wim est copié : la reprise survit aussi à un fichier abîmé par une coupure.</summary>
    Copy,
}
