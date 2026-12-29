using System.Xml;
using System.Xml.Linq;

namespace Ntlike.App.Services.Unattend;

/// <summary>Réglage d'un fragment : un élément sans enfant.</summary>
/// <param name="Component">Composant, sans « Microsoft-Windows- ».</param>
/// <param name="Name">Éléments traversés ; un élément répété porte son rang (<c>UserAccounts/LocalAccounts/LocalAccount[2]/Name</c>).</param>
/// <param name="Value">Texte de l'élément.</param>
public sealed record FragmentSetting(string Component, string Name, string Value);

/// <summary>Réglages d'un fragment, modifiables un par un ; commentaires et mise en forme du reste sont gardés.</summary>
public static class FragmentSettings
{
    private const string ComponentPrefix = "Microsoft-Windows-";

    /// <summary>Réglages dans l'ordre du fragment ; vide si le XML est invalide.</summary>
    public static IReadOnlyList<FragmentSetting> List(string? xml) => TryLoad(xml) is { } root ? Leaves(root).Select(Describe).ToList() : [];

    /// <summary>Remplace la valeur du réglage de ce rang.</summary>
    public static string SetValue(string xml, int index, string value) => Edit(xml, index, leaf => leaf.Value = value);

    /// <summary>Retire le réglage de ce rang, et les éléments qu'il laisse vides.</summary>
    public static string Remove(string xml, int index) => Edit(xml, index, leaf =>
    {
        XElement? element = leaf;
        while (element is not null && element.Parent is { } parent)
        {
            // Le retour à la ligne qui précède l'élément part avec lui.
            if (element.PreviousNode is XText blank && string.IsNullOrWhiteSpace(blank.Value))
            {
                blank.Remove();
            }

            element.Remove();
            element = parent.HasElements || parent.Parent is null ? null : parent;
        }
    });

    private static string Edit(string xml, int index, Action<XElement> change)
    {
        if (TryLoad(xml) is not { } root || Leaves(root).ElementAtOrDefault(index) is not { } leaf)
        {
            return xml;
        }

        change(leaf);

        // L'élément qui entoure le fragment porte les espaces de noms : son contenu s'écrit sans les répéter.
        var text = root.ToString(SaveOptions.DisableFormatting);
        var start = text.IndexOf('>', StringComparison.Ordinal) + 1;
        var end = text.LastIndexOf("</", StringComparison.Ordinal);
        return end < start ? string.Empty : text[start..end].Trim();
    }

    private static XElement? TryLoad(string? xml)
    {
        try
        {
            return string.IsNullOrWhiteSpace(xml) ? null : FragmentXml.Load(xml, keepFormatting: true);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static IEnumerable<XElement> Leaves(XElement root) =>
        root.Descendants().Where(e => !e.HasElements && e.Name.LocalName is not ("component" or "settings" or "unattend"));

    private static FragmentSetting Describe(XElement leaf)
    {
        var steps = leaf.AncestorsAndSelf().Reverse().Skip(1).ToList();
        var component = steps.FindIndex(e => e.Name.LocalName == "component");
        var name = component < 0 ? string.Empty : (string?)steps[component].Attribute("name") ?? string.Empty;
        return new FragmentSetting(
            name.StartsWith(ComponentPrefix, StringComparison.OrdinalIgnoreCase) ? name[ComponentPrefix.Length..] : name,
            string.Join('/', steps.Skip(component + 1).Select(Step)) + (IsRemoval(leaf) ? " (retiré)" : string.Empty),
            leaf.Value);
    }

    /// <summary>Le fragment retire l'élément au lieu de lui donner une valeur.</summary>
    private static bool IsRemoval(XElement leaf) => leaf.Attributes().Any(a => a.Name.LocalName == "action" && a.Value.Trim().Equals("remove", StringComparison.OrdinalIgnoreCase));

    private static string Step(XElement element)
    {
        var same = element.Parent!.Elements(element.Name).ToList();
        return same.Count == 1 ? element.Name.LocalName : $"{element.Name.LocalName}[{same.IndexOf(element) + 1}]";
    }
}
