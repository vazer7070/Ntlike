using System.Text.Json.Serialization;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>Façon de choisir le disque effacé par un déploiement.</summary>
public enum TargetDiskChoice
{
    /// <summary>Par numéro (diskpart) ; un numéro peut désigner un autre disque d'un poste à l'autre.</summary>
    Number,

    /// <summary>Le seul disque interne ; s'il y en a plusieurs, rien n'est effacé sans réponse.</summary>
    Only,

    /// <summary>Le plus petit.</summary>
    Smallest,

    /// <summary>Le plus grand.</summary>
    Largest,

    /// <summary>Le premier NVMe, sinon le premier SSD.</summary>
    NvmeThenSsd,
}

/// <summary>Conduite à tenir quand le disque choisi contient déjà des partitions.</summary>
public enum UsedDiskAction
{
    /// <summary>L'effacer.</summary>
    Erase,

    /// <summary>Demander.</summary>
    Ask,

    /// <summary>S'arrêter : seul un disque vide est accepté.</summary>
    EmptyOnly,
}

/// <summary>
/// Règle du disque cible, commune au kit réseau, au fichier de réponses et à FOG. Les filtres retiennent des disques, puis
/// <see cref="Choice"/> en désigne un. Ne sont jamais retenus : le support d'installation, un lecteur vide et, sans
/// <see cref="AllowUsb"/>, un disque USB ou amovible.
/// </summary>
public sealed class TargetDiskOptions
{
    /// <summary>Façon de choisir parmi les disques retenus.</summary>
    public TargetDiskChoice Choice { get; set; } = TargetDiskChoice.Number;

    /// <summary>Modèles acceptés, <c>*</c> et <c>?</c> admis ; sans <c>*</c>, le modèle contient le texte. Vide = tous.</summary>
    public List<string> Models { get; set; } = new();

    /// <summary>Numéros de série acceptés, <c>*</c> et <c>?</c> admis. Vide = tous.</summary>
    public List<string> SerialNumbers { get; set; } = new();

    /// <summary>Taille minimale en Go du fabricant (1 Go = 10⁹ octets) ; null = aucune.</summary>
    public int? MinSizeGb { get; set; }

    /// <summary>Taille maximale en Go du fabricant (1 Go = 10⁹ octets) ; null = aucune.</summary>
    public int? MaxSizeGb { get; set; }

    /// <summary>Accepte aussi les disques USB et amovibles.</summary>
    public bool AllowUsb { get; set; }

    /// <summary>Conduite à tenir quand le disque contient déjà des partitions.</summary>
    public UsedDiskAction UsedDisk { get; set; } = UsedDiskAction.Erase;

    /// <summary>
    /// Sur un disque qui porte déjà Windows, ne refait que les partitions de Windows et garde les autres. Un disque vide est
    /// partitionné entièrement.
    /// </summary>
    public bool KeepOtherPartitions { get; set; }

    /// <summary>La règle se réduit au numéro : rien n'est à lire sur le poste.</summary>
    [JsonIgnore]
    public bool IsNumberOnly => Choice == TargetDiskChoice.Number && TargetDiskRule.Patterns(Models).Count == 0 && TargetDiskRule.Patterns(SerialNumbers).Count == 0
        && MinSizeGb is null && MaxSizeGb is null && UsedDisk == UsedDiskAction.Erase && !KeepOtherPartitions;
}
