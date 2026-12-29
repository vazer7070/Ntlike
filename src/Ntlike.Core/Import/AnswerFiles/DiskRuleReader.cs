using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>
/// Relit la règle du disque dans les scripts que NTLike place dans son fichier de réponses (<see cref="SetupDiskScript"/>). Une
/// lecture douteuse ne trompe personne : les scripts sont réécrits avec la règle lue, puis comparés à ceux du fichier.
/// </summary>
internal static partial class DiskRuleReader
{
    /// <summary>Lit la règle et les partitions dans <paramref name="options"/>.</summary>
    /// <param name="edition">Édition que l'image devait porter, si la clé du fichier ne la donne pas.</param>
    public static bool TryRead(AnswerFileModel model, UnattendOptions options, out string? edition)
    {
        edition = null;
        if (File(model, SetupDiskScript.InstallFileName) is not { } install || File(model, TargetDiskScript.FileName) is not { } rule || File(model, SetupDiskScript.DiskpartFileName) is not { } layout)
        {
            return false;
        }

        var values = RuleLine().Matches(rule.Value).DistinctBy(m => m.Groups[1].Value).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim(), StringComparer.Ordinal);
        int Number(string name) => int.TryParse(values.GetValueOrDefault(name), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        bool Flag(string name) => values.GetValueOrDefault(name) == "True";
        string Word(string name) => Strings(values.GetValueOrDefault(name) ?? string.Empty).FirstOrDefault() ?? string.Empty;

        var target = new TargetDiskOptions
        {
            Models = Strings(values.GetValueOrDefault("RuleModels") ?? string.Empty),
            SerialNumbers = Strings(values.GetValueOrDefault("RuleSerials") ?? string.Empty),
            MinSizeGb = Number("RuleMinGb") is > 0 and var min ? min : null,
            MaxSizeGb = Number("RuleMaxGb") is > 0 and var max ? max : null,
            AllowUsb = Flag("RuleUsb"),
            KeepOtherPartitions = Flag("RuleKeep"),
        };
        switch (Word("RuleChoice"))
        {
            case "number":
                target.Choice = TargetDiskChoice.Number;
                break;
            case "only":
                target.Choice = TargetDiskChoice.Only;
                break;
            case "smallest":
                target.Choice = TargetDiskChoice.Smallest;
                break;
            case "largest":
                target.Choice = TargetDiskChoice.Largest;
                break;
            case "nvme":
                target.Choice = TargetDiskChoice.NvmeThenSsd;
                break;
            default:
                return false;
        }

        switch (Word("RuleUsed"))
        {
            case "erase":
                target.UsedDisk = UsedDiskAction.Erase;
                break;
            case "ask":
                target.UsedDisk = UsedDiskAction.Ask;
                break;
            case "empty":
                target.UsedDisk = UsedDiskAction.EmptyOnly;
                break;
            default:
                return false;
        }

        var isGpt = layout.Value.Contains("convert gpt", StringComparison.Ordinal);
        options.TargetDisk = target;
        options.DiskId = Number("RuleNumber");
        options.EfiPartitionSizeMb = Number("EfiSizeMb") is > 0 and var efi ? efi : options.EfiPartitionSizeMb;
        options.DiskLayout = (isGpt, Flag("HasRecovery")) switch
        {
            (true, true) => DiskLayoutKind.UefiGptWithRecovery,
            (true, false) => DiskLayoutKind.UefiGpt,
            (false, true) => DiskLayoutKind.BiosMbrWithRecovery,
            _ => DiskLayoutKind.BiosMbr,
        };
        options.RecoveryPartitionSizeMb = Size(RecoverySize().Match(layout.Value)) ?? options.RecoveryPartitionSizeMb;
        options.SystemPartitionSizeMb = (isGpt ? null : Size(SystemSize().Match(layout.Value))) ?? options.SystemPartitionSizeMb;

        if (EditionIds().Match(install.Value) is { Success: true } ids)
        {
            var wanted = ids.Groups[1].Value.Split(' ');
            var known = ProductKeyCatalog.FindByKey(options.ProductKey is { } key ? UnattendValidation.NormalizeProductKey(key) : null)?.EditionIds ?? [];
            edition = wanted.SequenceEqual(known) ? null : wanted[0];
        }

        return true;
    }

    /// <summary>La taille de l'image, écrite dans <c>install.cmd</c>, n'est pas un réglage : celle de l'original est reprise avant de comparer.</summary>
    public static void Unify(AnswerFileModel generated, AnswerFileModel original)
    {
        if (File(generated, SetupDiskScript.InstallFileName) is { } target && File(original, SetupDiskScript.InstallFileName) is { } source
            && RequiredSize().Match(source.Value) is { Success: true } size)
        {
            target.ReplaceNodes(new XCData(RequiredSize().Replace(target.Value, _ => size.Value, 1)));
        }
    }

    private static XElement? File(AnswerFileModel model, string name) =>
        model.RootElements.Where(e => e.Name == SetupDiskScript.Ns + "Extensions").Elements(SetupDiskScript.Ns + "File").FirstOrDefault(f => (string?)f.Attribute("name") == name);

    private static int? Size(Match match) =>
        match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null;

    /// <summary>Chaînes d'une ligne VBScript : <c>Array("a", "b" &amp; ChrW(233) &amp; "")</c>.</summary>
    private static List<string> Strings(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var joins = false;
        foreach (Match part in VbsPart().Matches(text))
        {
            if (part.Value == "&")
            {
                joins = true;
                continue;
            }

            if (part.Value[0] is '"' or 'C' && !joins && current.Length > 0)
            {
                result.Add(current.ToString());
                current.Clear();
            }

            current.Append(part.Groups[2].Success ? ((char)int.Parse(part.Groups[2].Value, CultureInfo.InvariantCulture)).ToString() : part.Groups[1].Value.Replace("\"\"", "\"", StringComparison.Ordinal));
            joins = false;
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    [GeneratedRegex(@"^(Rule\w+|EfiSizeMb|HasRecovery) = ([^\r\n]*)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RuleLine();

    [GeneratedRegex("\"((?:[^\"]|\"\")*)\"|ChrW\\((\\d{1,5})\\)|&", RegexOptions.CultureInvariant)]
    private static partial Regex VbsPart();

    [GeneratedRegex(@"^shrink minimum=(\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex RecoverySize();

    [GeneratedRegex(@"^create partition primary size=(\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SystemSize();

    [GeneratedRegex(@"for %%K in \(([^)]*)\) do if /i ""%%E""", RegexOptions.CultureInvariant)]
    private static partial Regex EditionIds();

    [GeneratedRegex(@"%NTL_SRC% \d+ >""%NTL_WORK%\\disks\.txt""", RegexOptions.CultureInvariant)]
    private static partial Regex RequiredSize();
}
