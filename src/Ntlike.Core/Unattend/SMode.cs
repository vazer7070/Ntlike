using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Inventory;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Mode S de Windows : seules les applications du Microsoft Store s'ouvrent. Un fichier de réponses le demande par le composant
/// <c>Microsoft-Windows-CodeIntegrity</c> ; une image qui l'a reçu garde la même valeur dans son registre.
/// </summary>
public static class SMode
{
    public const string Component = "Microsoft-Windows-CodeIntegrity";

    public const string Setting = "SkuPolicyRequired";

    /// <summary>Clé « en ligne » de la valeur <see cref="Setting"/>.</summary>
    public const string PolicyKey = @"HKLM\SYSTEM\CurrentControlSet\Control\CI\Policy";

    /// <summary>Le fichier de réponses demande le mode S ; faux s'il ne se lit pas.</summary>
    public static bool IsRequiredBy(string? answerFile)
    {
        if (answerFile?.Contains(Setting, StringComparison.OrdinalIgnoreCase) != true)
        {
            return false;
        }

        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            if (!XmlDepth.IsAccepted(answerFile, settings))
            {
                return false;
            }

            using var reader = XmlReader.Create(new StringReader(answerFile), settings);
            return XElement.Load(reader).Descendants().Any(IsRequiredBy);
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>Le composant d'un fichier de réponses demande le mode S.</summary>
    internal static bool IsRequiredBy(XElement component) =>
        component.Name.LocalName == "component" && Component.Equals((string?)component.Attribute("name"), StringComparison.OrdinalIgnoreCase)
            && component.Elements().Any(e => e.Name.LocalName == Setting && e.Value.Trim() is "1" or "true");

    /// <summary>La clé <see cref="PolicyKey"/> d'une image met Windows en mode S.</summary>
    public static bool IsSetBy(OfflineRegistryKey? key) =>
        key?.Values.Any(v => Setting.Equals(v.Name, StringComparison.OrdinalIgnoreCase) && v.Data.Trim() == "1") == true;
}
