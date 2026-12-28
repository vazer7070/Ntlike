using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Unattend;

/// <summary>Réglages du modèle de nom, communs au poste, à FOG et à l'inventaire.</summary>
/// <param name="Pattern">Modèle, ex. <c>UC{MAC:12}</c>.</param>
/// <param name="Address">Carte de référence.</param>
/// <param name="IgnoredAddresses">Adresses et préfixes écartés, en chiffres (<see cref="NetworkAddress.Prefixes"/>).</param>
/// <param name="Fallback">Conduite sans identifiant.</param>
public sealed record ComputerNameRule(string Pattern, ComputerNameAddress Address, IReadOnlyList<string> IgnoredAddresses, ComputerNameFallback Fallback)
{
    /// <summary>Aucun nom de repli : sans identifiant, l'ordinateur n'est ni renommé ni joint.</summary>
    public bool IsStrict => Fallback == ComputerNameFallback.None;

    /// <summary>Nom aléatoire sans nom de repli : celui de l'hôte FOG, s'il est connu du poste, le remplace.</summary>
    internal bool TakesNameOfFog => IsStrict && Pattern.Contains("{RANDOM", StringComparison.OrdinalIgnoreCase);

    /// <summary>Le modèle contient l'adresse d'une carte.</summary>
    public bool UsesAddress => Pattern.Contains("{MAC", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Règle du preset ; null sans modèle utilisable (autre mode de nommage, fichier de réponses désactivé ou personnalisé, modèle
    /// refusé).
    /// </summary>
    public static ComputerNameRule? FromPreset(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset.System == PresetSystem.Windows && preset.Unattend is { Enabled: true } unattend && string.IsNullOrWhiteSpace(unattend.CustomAnswerFile)
            ? FromOptions(unattend)
            : null;
    }

    /// <summary>Règle des options ; null si le mode n'est pas un modèle, ou si le modèle est refusé.</summary>
    internal static ComputerNameRule? FromOptions(UnattendOptions unattend) =>
        unattend.ComputerNameMode == ComputerNameMode.Pattern && ComputerNameOption.Check(unattend) is null
            ? new ComputerNameRule(unattend.ComputerName!.Trim(), unattend.ComputerNameAddress, NetworkAddress.Prefixes(unattend.ComputerNameIgnoredAddresses), unattend.ComputerNameFallback)
            : null;
}

/// <summary>Nom attendu d'un ordinateur.</summary>
/// <param name="Name">Nom, ou null s'il ne peut pas être connu à l'avance.</param>
/// <param name="Reason">Pourquoi il ne peut pas l'être (« adresse absente ou ignorée », « nom aléatoire »…) ; null avec un nom.</param>
public sealed record ExpectedComputerName(string? Name, string? Reason);

/// <summary>
/// Nom que le modèle du preset donnera à un ordinateur, calculé sur le poste de construction d'après son adresse et son numéro de
/// série : mêmes règles que <see cref="ComputerNamePatternScript"/> sur le poste et que l'extension FOG.
/// </summary>
public static partial class ComputerNameExpectation
{
    /// <summary>Nom attendu d'après le preset ; null si le preset n'a pas de modèle de nom.</summary>
    /// <param name="preset">Preset.</param>
    /// <param name="macAddress">Adresse de référence de l'ordinateur, sous n'importe quelle écriture ; null si elle est inconnue.</param>
    /// <param name="serialNumber">Numéro de série du BIOS ; null s'il est inconnu.</param>
    public static ExpectedComputerName? FromPreset(Preset preset, string? macAddress, string? serialNumber = null) =>
        ComputerNameRule.FromPreset(preset) is { } rule ? Compute(rule, macAddress, serialNumber) : null;

    /// <summary>Nom attendu d'après une règle.</summary>
    public static ExpectedComputerName Compute(ComputerNameRule rule, string? macAddress, string? serialNumber = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var address = NetworkAddress.IsIgnored(macAddress, rule.IgnoredAddresses) ? null : NetworkAddress.Complete(macAddress);
        var serial = UsableSerial(serialNumber);
        var tokens = Token().Matches(rule.Pattern);

        // Place d'un identifiant sans longueur : ce que le reste du modèle laisse libre.
        var room = ComputerNameRules.MaxLength - rule.Pattern.Length;
        var open = 0;
        foreach (Match token in tokens)
        {
            room += token.Length;
            if (token.Groups[2].Success)
            {
                room -= Count(token);
            }
            else if (IsRandom(token))
            {
                room -= ComputerNamePatternScript.DefaultRandomLength;
            }
            else
            {
                open++;
            }
        }

        if (open > 0)
        {
            room = Math.Max(1, (int)Math.Floor(room / (double)open));
        }

        var name = new StringBuilder();
        var position = 0;
        foreach (Match token in tokens)
        {
            name.Append(rule.Pattern, position, token.Index - position);
            position = token.Index + token.Length;
            if (IsRandom(token))
            {
                return new ExpectedComputerName(null, "nom aléatoire");
            }

            var isAddress = token.Groups[1].Value.Equals("MAC", StringComparison.OrdinalIgnoreCase);
            var value = isAddress ? address : serial;
            if (value is null)
            {
                var missing = isAddress ? "adresse absente ou ignorée" : "numéro de série absent ou générique";
                value = rule.IsStrict ? null : isAddress ? serial : address;
                if (value is null)
                {
                    return new ExpectedComputerName(null, missing);
                }
            }

            var length = token.Groups[2].Success ? Count(token) : room;
            name.Append(value.Length > length ? value[^length..] : value);
        }

        name.Append(rule.Pattern, position, rule.Pattern.Length - position);
        return new ExpectedComputerName(Clean(name.ToString()), null);
    }

    /// <summary>Numéro de série propre à l'ordinateur, en lettres et chiffres ; null s'il est absent ou générique.</summary>
    internal static string? UsableSerial(string? serial)
    {
        var text = string.Concat((serial ?? string.Empty).Where(char.IsAsciiLetterOrDigit));
        return text.Length == 0 || text.All(c => char.ToUpperInvariant(c) == char.ToUpperInvariant(text[0]))
            || ComputerNamePatternScript.PlaceholderSerials.Split(' ').Contains(text, StringComparer.OrdinalIgnoreCase)
                ? null
                : text;
    }

    /// <summary>Majuscules, caractères autorisés, 15 au plus, jamais vide, numérique ni réservé.</summary>
    private static string Clean(string text)
    {
        var name = string.Concat(text.ToUpperInvariant().Where(ComputerNameRules.IsAllowedCharacter));
        name = (name.Length > ComputerNameRules.MaxLength ? name[..ComputerNameRules.MaxLength] : name).Trim('-');
        if (name.All(char.IsAsciiDigit))
        {
            name = "PC" + (name.Length > 13 ? name[^13..] : name);
        }

        return name.Length < ComputerNameRules.MinLength || ComputerNameRules.IsReserved(name) ? ComputerNameRules.SafePrefix + name : name;
    }

    private static bool IsRandom(Match token) => token.Groups[1].Value.Equals("RANDOM", StringComparison.OrdinalIgnoreCase);

    private static int Count(Match token) => int.Parse(token.Groups[2].Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\{(SERIAL|MAC|RANDOM)(?::(\d+))?\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Token();
}
