using Ntlike.Core.Deployment.Fog;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>
/// Règle du disque cible traduite pour FOG 1.8.1 : disque principal de l'hôte et arguments du noyau, lus par FOS au moment du
/// déploiement. FOS écarte lui-même les lecteurs vides et les membres d'un RAID, et passe les disques USB en dernier.
/// </summary>
/// <param name="KernelDevice">Disque principal de l'hôte (<c>kernelDevice</c>) : numéros de série séparés par des virgules ; vide = au choix de FOS.</param>
/// <param name="Arguments">Arguments du noyau de l'hôte (<c>kernelArgs</c>).</param>
/// <param name="Losses">Ce que FOG ne sait pas appliquer, une phrase courte chacun.</param>
public sealed record FogTargetDisk(string KernelDevice, string Arguments, IReadOnlyList<string> Losses)
{
    /// <summary>Arguments de FOS que NTLike gère : ils remplacent ceux de l'hôte, les autres restent.</summary>
    private static readonly string[] Managed = ["largesize", "smallsize", "diskselect"];

    /// <summary>FOS demande le disque sur le poste s'il y en a plusieurs.</summary>
    private const string AskWhenSeveral = "diskselect=multi";

    /// <summary>Traduit la règle ; null pour <see cref="TargetDiskChoice.Number"/> : FOG ne connaît pas les numéros de Windows, rien ne change.</summary>
    public static FogTargetDisk? From(TargetDiskOptions? options)
    {
        if (options is null || options.Choice == TargetDiskChoice.Number)
        {
            return null;
        }

        var losses = new List<string>();
        if (options.UsedDisk != UsedDiskAction.Erase)
        {
            losses.Add("un disque déjà employé est effacé");
        }

        if (options.KeepOtherPartitions)
        {
            losses.Add("toutes les partitions sont remplacées");
        }

        var filtered = false;
        if (TargetDiskRule.Patterns(options.Models).Count > 0)
        {
            losses.Add("le modèle n'est pas reconnu");
            filtered = true;
        }

        if (options.MinSizeGb is not null || options.MaxSizeGb is not null)
        {
            losses.Add("la plage de taille n'est pas reconnue");
            filtered = true;
        }

        var serials = TargetDiskRule.Patterns(options.SerialNumbers);
        if (serials.Any(s => !IsExact(s)))
        {
            // Une liste incomplète ferait échouer les postes dont le numéro manque : le disque est demandé.
            losses.Add("un numéro de série avec *, ?, une espace ou une virgule n'est pas reconnu");
            serials = [];
            filtered = true;
        }

        if (serials.Count > 0)
        {
            return new FogTargetDisk(string.Join(',', serials), string.Empty, losses);
        }

        if (!filtered && options.Choice == TargetDiskChoice.Smallest)
        {
            return new FogTargetDisk(string.Empty, "smallsize=1", losses);
        }

        if (!filtered && options.Choice == TargetDiskChoice.Largest)
        {
            return new FogTargetDisk(string.Empty, "largesize=1", losses);
        }

        if (options.Choice == TargetDiskChoice.NvmeThenSsd)
        {
            losses.Add("NVMe et SSD ne sont pas distingués");
        }

        return new FogTargetDisk(string.Empty, AskWhenSeveral, losses);
    }

    /// <summary>Choix en un ou deux mots, ex. « le plus petit ».</summary>
    public string Text => KernelDevice.Length > 0 ? KernelDevice
        : Arguments switch
        {
            "smallsize=1" => "le plus petit",
            "largesize=1" => "le plus grand",
            _ => "le seul",
        };

    /// <summary>Le poste demande le disque s'il en a plusieurs.</summary>
    public bool AsksOnHost => Arguments == AskWhenSeveral;

    /// <summary>Arguments de l'hôte avec ceux de la règle : les siens restent, sauf ceux qui choisissent le disque.</summary>
    /// <param name="current">Arguments actuels de l'hôte.</param>
    public string MergeArguments(string? current) => FogKernelArguments.Merge(current, Arguments, Managed);

    /// <summary>
    /// La fiche d'un hôte porte une règle de disque : un argument de FOS qui le choisit, ou des numéros de série. Un chemin <c>/dev/…</c>
    /// est le choix de l'opérateur.
    /// </summary>
    /// <param name="device">Disque principal de l'hôte.</param>
    /// <param name="arguments">Arguments de l'hôte.</param>
    /// <param name="given">Arguments que le preset donne lui-même : ils ne comptent pas.</param>
    internal static bool IsOn(string? device, string? arguments, string? given) =>
        device?.Trim() is { Length: > 0 } serials && !serials.StartsWith("/dev/", StringComparison.Ordinal)
        || FogKernelArguments.HasAny(arguments, Managed.Where(m => !FogKernelArguments.HasAny(given, [m])));

    /// <summary>
    /// Lit le choix d'un poste tel qu'il s'écrit dans un fichier CSV : « seul », « plus petit », « plus grand », un chemin
    /// <c>/dev/…</c> ou un ou plusieurs numéros de série. Null si rien n'est reconnu : un mot mal écrit deviendrait un numéro de série, et le
    /// poste refuserait de se déployer.
    /// </summary>
    public static FogTargetDisk? Parse(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        var word = value.ToLowerInvariant();
        if (word.StartsWith("le ", StringComparison.Ordinal))
        {
            word = word[3..].TrimStart();
        }

        switch (word)
        {
            case "seul" or "only" or "demander" or "ask":
                return new FogTargetDisk(string.Empty, AskWhenSeveral, []);
            case "plus petit" or "smallest":
                return new FogTargetDisk(string.Empty, "smallsize=1", []);
            case "plus grand" or "largest":
                return new FogTargetDisk(string.Empty, "largesize=1", []);
        }

        var parts = value.Split(['|', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 0 && parts.All(p => IsExact(p) && (p.StartsWith("/dev/", StringComparison.Ordinal) ? p.Length > 5 : p.Length >= 4 && p.Any(char.IsAsciiDigit)))
            ? new FogTargetDisk(string.Join(',', parts), string.Empty, [])
            : null;
    }

    private static bool IsExact(string serial) => !serial.Any(c => c is '*' or '?' or ',' || char.IsWhiteSpace(c));
}
