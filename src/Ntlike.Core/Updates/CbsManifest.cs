using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace Ntlike.Core.Updates;

/// <summary>
/// En-tête d'un manifeste de paquet : <c>update.mum</c> d'une mise à jour, ou <c>Windows\servicing\Packages\&lt;identité&gt;.mum</c> d'un
/// paquet installé.
/// </summary>
/// <param name="Identity">Identité du paquet.</param>
/// <param name="Kb">Article de la mise à jour, s'il est connu.</param>
public sealed partial record CbsManifest(CbsIdentity Identity, int? Kb)
{
    /// <summary>Un manifeste cumulatif cite des milliers de composants ; seul son début est lu.</summary>
    private const int MaximumNodes = 200;

    /// <summary>Lit l'en-tête ; null si ce n'est pas un manifeste de paquet, ou s'il est illisible.</summary>
    public static CbsManifest? TryRead(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        CbsIdentity? identity = null;
        string? support = null;
        string? identifier = null;
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true, CloseInput = false });
            for (var nodes = 0; nodes < MaximumNodes && reader.Read(); nodes++)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.Depth == 0)
                {
                    if (reader.LocalName != "assembly")
                    {
                        return null;
                    }

                    support = reader.GetAttribute("supportInformation");
                }
                else if (reader.Depth == 1 && reader.LocalName == "assemblyIdentity")
                {
                    identity = ReadIdentity(reader);
                }
                else if (reader.Depth == 1 && reader.LocalName == "package")
                {
                    identifier = reader.GetAttribute("identifier");
                    break;
                }
            }
        }
        catch (XmlException)
        {
            // Tronqué ou abîmé : ce qui précède reste vrai.
        }

        return identity is null ? null : new CbsManifest(identity, KbIn(identifier) ?? KbIn(support) ?? identity.Kb);
    }

    /// <summary>Lit l'identité des attributs d'un élément <c>assemblyIdentity</c>.</summary>
    internal static CbsIdentity? ReadIdentity(XmlReader reader)
    {
        var language = reader.GetAttribute("language");
        return CbsIdentity.TryParse(string.Join(
            '~',
            reader.GetAttribute("name"),
            reader.GetAttribute("publicKeyToken"),
            reader.GetAttribute("processorArchitecture"),
            language is null || language.Equals("neutral", StringComparison.OrdinalIgnoreCase) ? string.Empty : language,
            reader.GetAttribute("version")));
    }

    private static int? KbIn(string? text) =>
        text is not null && Number().Match(text) is { Success: true } match && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kb) ? kb : null;

    // « KB5065426 », « https://support.microsoft.com/help/5065426 », « http://support.microsoft.com/?kbid=5065426 ».
    [GeneratedRegex(@"(?:\bKB|/|kbid=)(\d{6,8})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Number();
}
