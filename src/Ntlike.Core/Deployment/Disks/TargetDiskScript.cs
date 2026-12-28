using System.Text;

namespace Ntlike.Core.Deployment.Disks;

/// <summary>
/// Script <c>disks.vbs</c>, qui applique <see cref="TargetDiskRule"/> dans WinPE : inventaire et motif sur la sortie, numéro
/// du disque dans <c>disk.txt</c> et script diskpart prêt dans <c>partition.txt</c>. VBScript et WMI sont dans le boot.wim des
/// supports Windows ; le WinPE de l'ADK les reçoit par WinPE-WMI et WinPE-Scripting.
/// </summary>
internal static class TargetDiskScript
{
    /// <summary>Nom du script dans <c>Scripts</c> et dans WinPE.</summary>
    public const string FileName = "disks.vbs";

    /// <summary>Disque désigné : rien à demander.</summary>
    public const int CodeChosen = 10;

    /// <summary>Disque désigné : à confirmer.</summary>
    public const int CodeConfirm = 11;

    /// <summary>Aucun disque désigné : à demander.</summary>
    public const int CodeAsk = 12;

    /// <summary>Arrêt.</summary>
    public const int CodeStop = 13;

    /// <summary>Contenu du script (ASCII, CRLF).</summary>
    /// <param name="options">Règle.</param>
    /// <param name="number">Numéro de <see cref="TargetDiskChoice.Number"/>.</param>
    /// <param name="efiSizeMb">Taille de la partition EFI créée.</param>
    /// <param name="hasRecovery">Une partition de récupération est créée.</param>
    public static string Build(TargetDiskOptions options, int number, int efiSizeMb, bool hasRecovery)
    {
        ArgumentNullException.ThrowIfNull(options);
        var config = new StringBuilder();
        void Set(string name, string value) => config.Append(name).Append(" = ").Append(value).Append('\n');
        Set("RuleChoice", Literal(Word(options.Choice)));
        Set("RuleNumber", ScriptText.Int(number));
        Set("RuleModels", List(options.Models));
        Set("RuleSerials", List(options.SerialNumbers));
        Set("RuleMinGb", ScriptText.Int(options.MinSizeGb ?? 0));
        Set("RuleMaxGb", ScriptText.Int(options.MaxSizeGb ?? 0));
        Set("RuleUsb", Bool(options.AllowUsb));
        Set("RuleUsed", Literal(options.UsedDisk switch { UsedDiskAction.Ask => "ask", UsedDiskAction.EmptyOnly => "empty", _ => "erase" }));
        Set("RuleKeep", Bool(options.KeepOtherPartitions));
        Set("EfiSizeMb", ScriptText.Int(efiSizeMb));
        Set("HasRecovery", Bool(hasRecovery));
        var text = "' " + ScriptText.ToAscii(ScriptText.GeneratedHeader()).ReplaceLineEndings("\n' ") + "\n"
            + ScriptText.Render("TargetDisk.vbs", new Dictionary<string, string> { ["CONFIG"] = config.ToString().TrimEnd('\n') });
        return ScriptText.Crlf(text);
    }

    /// <summary>Taille de disque nécessaire (Go) : image déployée et partitions fixes ; 0 si la taille de l'image est inconnue.</summary>
    public static int RequiredGb(long? imageBytes, params int[] partitionsMb) => imageBytes is > 0 and { } bytes
        ? (int)Math.Ceiling((bytes + (partitionsMb.Sum(m => (long)m) * 1024 * 1024)) / 1e9)
        : 0;

    private static string Word(TargetDiskChoice choice) => choice switch
    {
        TargetDiskChoice.Only => "only",
        TargetDiskChoice.Smallest => "smallest",
        TargetDiskChoice.Largest => "largest",
        TargetDiskChoice.NvmeThenSsd => "nvme",
        _ => "number",
    };

    private static string Bool(bool value) => value ? "True" : "False";

    private static string List(IEnumerable<string> values) => "Array(" + string.Join(", ", TargetDiskRule.Patterns(values).Select(Literal)) + ")";

    /// <summary>Chaîne VBScript en ASCII : guillemets doublés, autres caractères par <c>ChrW</c>.</summary>
    internal static string Literal(string value)
    {
        var builder = new StringBuilder("\"");
        foreach (var c in value)
        {
            builder.Append(c switch
            {
                '"' => "\"\"",
                >= ' ' and <= '~' => c.ToString(),
                _ => $"\" & ChrW({ScriptText.Int(c)}) & \"",
            });
        }

        return builder.Append('"').ToString();
    }
}
