using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Dism.Parsing;

/// <summary>
/// Analyse générique de la sortie de dism.exe lancé avec <c>/English</c> : découpage des lignes (CR, LF, CRLF et
/// redessins de progression par CR seul), barres de progression, ligne de succès, bloc d'erreur, versions.
/// </summary>
/// <remarks>
/// Règles (voir docs/dev/modules/a-dism-images.md) : la bannière <c>Version: x</c> (sans espace avant les deux-points) et
/// <c>Image Version: x</c> ne sont pas des champs de métadonnées ; un échec s'affiche sous la forme
/// <c>Error: &lt;code&gt;</c> (décimal pour Win32, hexadécimal pour un HRESULT), le message, puis
/// <c>The DISM log file can be found at &lt;chemin&gt;</c>.
/// </remarks>
public static partial class DismOutput
{
    /// <summary>Ligne affichée par DISM lorsqu'une opération réussit.</summary>
    public const string SuccessMessage = "The operation completed successfully.";

    /// <summary>Première ligne de la bannière de dism.exe.</summary>
    public const string BannerTitle = "Deployment Image Servicing and Management tool";

    private const string LogFilePrefix = "The DISM log file can be found at";

    /// <summary>
    /// Découpe un texte en lignes : <c>\r\n</c>, <c>\n</c> et <c>\r</c> seul (redessin des barres de progression) sont
    /// des fins de ligne. Les fins de ligne ne sont pas incluses ; une fin de texte sans fin de ligne donne une dernière ligne.
    /// </summary>
    public static IReadOnlyList<string> SplitLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\r' && c != '\n')
            {
                continue;
            }

            lines.Add(text[start..i]);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }

        return lines;
    }

    /// <summary>Indique si la sortie contient la ligne de succès <see cref="SuccessMessage"/> (casse et espaces ignorés).</summary>
    public static bool ContainsSuccess(string? text) =>
        SplitLines(text).Any(IsSuccessLine);

    /// <summary>Indique si la ligne est la ligne de succès de DISM (éventuellement précédée d'une barre de progression).</summary>
    public static bool IsSuccessLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var text = line.Trim();
        if (DismProgress.TryParse(text, out _, out var tail))
        {
            text = tail.Trim();
        }

        return string.Equals(CollapseSpaces(text), SuccessMessage, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Version de dism.exe affichée dans la bannière (<c>Version: 10.0.26100.1150</c>), ou null.</summary>
    public static string? FindDismVersion(string? text)
    {
        foreach (var line in SplitLines(text))
        {
            var match = BannerVersionRegex().Match(line.Trim());
            if (match.Success)
            {
                return match.Groups["v"].Value;
            }
        }

        return null;
    }

    /// <summary>Version de l'image servie (<c>Image Version: 10.0.26100.1742</c>, commandes <c>/Image</c> et <c>/Online</c>), ou null.</summary>
    public static string? FindImageVersion(string? text)
    {
        foreach (var line in SplitLines(text))
        {
            var match = ImageVersionRegex().Match(line.Trim());
            if (match.Success)
            {
                return match.Groups["v"].Value;
            }
        }

        return null;
    }

    /// <summary>Chemin du journal DISM indiqué par la dernière ligne <c>The DISM log file can be found at ...</c>, ou null.</summary>
    public static string? FindLogPath(string? text)
    {
        string? path = null;
        foreach (var line in SplitLines(text))
        {
            if (TryParseLogLine(line, out var candidate))
            {
                path = candidate;
            }
        }

        return path;
    }

    /// <summary>
    /// Bloc d'erreur de DISM (<c>Error: 0x800f081f</c> ou <c>Error: 87</c>, message, chemin du journal), ou null si la
    /// sortie n'en contient pas. Si plusieurs lignes <c>Error:</c> sont présentes, la dernière est retenue.
    /// </summary>
    public static DismOutputError? FindError(string? text)
    {
        var lines = SplitLines(text);
        var errorIndex = -1;
        Match? errorMatch = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var match = ErrorLineRegex().Match(lines[i].Trim());
            if (match.Success)
            {
                errorIndex = i;
                errorMatch = match;
            }
        }

        if (errorMatch is null)
        {
            return null;
        }

        var codeText = errorMatch.Groups["code"].Value;
        uint? code = TryParseErrorCode(codeText, out var value) ? value : null;
        var message = new List<string>();
        for (var i = errorIndex + 1; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (TryParseLogLine(line, out _))
            {
                break;
            }

            if (line.Length == 0
                || DismProgress.IsProgressLine(line)
                || IsSuccessLine(line)
                || line.StartsWith("For more information, refer to the log file", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            message.Add(line);
        }

        return new DismOutputError(codeText, code, message.Count == 0 ? null : string.Join(" ", message), FindLogPath(text));
    }

    /// <summary>Synthèse de la sortie : versions, succès, erreur éventuelle, journal et dernière progression lue.</summary>
    public static DismOutputSummary Analyze(string? text)
    {
        double? progress = null;
        foreach (var line in SplitLines(text))
        {
            if (DismProgress.TryParse(line, out var percent, out _))
            {
                progress = percent;
            }
        }

        return new DismOutputSummary(
            FindDismVersion(text),
            FindImageVersion(text),
            ContainsSuccess(text),
            FindError(text),
            FindLogPath(text),
            progress);
    }

    /// <summary>
    /// Interprète un code d'erreur DISM : hexadécimal (<c>0x800f081f</c>), décimal Win32 (<c>87</c>) ou entier signé
    /// (<c>-2146498529</c>, code de sortie d'un HRESULT).
    /// </summary>
    public static bool TryParseErrorCode(string? text, out uint code)
    {
        code = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code);
        }

        if (long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            && number is >= int.MinValue and <= uint.MaxValue)
        {
            code = number < 0 ? unchecked((uint)(int)number) : (uint)number;
            return true;
        }

        return false;
    }

    /// <summary>Remplace les suites d'espaces (y compris insécables) par une espace simple.</summary>
    internal static string CollapseSpaces(string value)
    {
        var sb = new StringBuilder(value.Length);
        var previousSpace = false;
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!previousSpace)
                {
                    sb.Append(' ');
                }

                previousSpace = true;
                continue;
            }

            previousSpace = false;
            sb.Append(c);
        }

        return sb.ToString().Trim();
    }

    private static bool TryParseLogLine(string line, out string path)
    {
        path = string.Empty;
        var text = line.Trim();
        if (!text.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = text[LogFilePrefix.Length..].Trim();
        if (candidate.EndsWith('.') && !candidate.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate.TrimEnd('.');
        }

        if (candidate.Length == 0)
        {
            return false;
        }

        path = candidate;
        return true;
    }

    [GeneratedRegex(@"^Version:\s*(?<v>\d+(?:\.\d+){1,3})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex BannerVersionRegex();

    [GeneratedRegex(@"^Image\s+Version\s*:\s*(?<v>\S+)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ImageVersionRegex();

    [GeneratedRegex(@"^Error\s*:\s*(?<code>0x[0-9A-Fa-f]{1,8}|-?\d{1,10})\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLineRegex();
}

/// <summary>Bloc d'erreur lu dans la sortie de DISM.</summary>
/// <param name="CodeText">Code tel qu'affiché (ex. <c>0x800f081f</c>, <c>87</c>).</param>
/// <param name="Code">Valeur numérique (HRESULT ou code Win32), si le texte est interprétable.</param>
/// <param name="Message">Message anglais de DISM (lignes jointes par une espace), ou null.</param>
/// <param name="LogPath">Chemin du journal DISM indiqué par la sortie, ou null.</param>
public sealed record DismOutputError(string CodeText, uint? Code, string? Message, string? LogPath);

/// <summary>Synthèse d'une sortie de DISM.</summary>
/// <param name="DismVersion">Version de dism.exe (bannière), ou null.</param>
/// <param name="ImageVersion">Version de l'image servie (<c>Image Version:</c>), ou null.</param>
/// <param name="Succeeded">La ligne <see cref="DismOutput.SuccessMessage"/> est présente.</param>
/// <param name="Error">Bloc d'erreur, ou null.</param>
/// <param name="LogPath">Journal DISM indiqué, ou null.</param>
/// <param name="LastProgress">Dernier pourcentage de progression lu (0–100), ou null.</param>
public sealed record DismOutputSummary(
    string? DismVersion,
    string? ImageVersion,
    bool Succeeded,
    DismOutputError? Error,
    string? LogPath,
    double? LastProgress);
