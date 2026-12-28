using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Files;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Unattend;

/// <summary>Composant d'un fragment et passe qui le reçoit.</summary>
internal sealed record FragmentComponent(string Pass, string Name, string? Architecture, XElement Element);

/// <summary>
/// Fragments XML du preset (<c>unattend.fragments</c>). Un fragment contient des éléments <c>component</c>, avec ou sans leur
/// espace de noms ; un élément <c>settings</c> ou un document <c>unattend</c> entier est accepté, ses passes l'emportent alors
/// sur celle du fragment.
/// </summary>
internal static partial class UnattendFragments
{
    /// <summary>Enfant qui identifie un élément de liste (<c>wcm:action</c>) sans <c>wcm:keyValue</c>.</summary>
    private static readonly Dictionary<string, string> ItemKeys = new(StringComparer.Ordinal)
    {
        ["LocalAccount"] = "Name",
        ["DomainAccount"] = "Name",
        ["DomainAccountList"] = "Domain",
        ["Disk"] = "DiskID",
        ["MetaData"] = "Key",
        ["Interface"] = "Identifier",
        ["FirewallGroup"] = "Group",
        ["SearchScopes"] = "Scope",
    };

    /// <summary>Nom de la passe dans le fichier de réponses (<c>windowsPE</c>, <c>specialize</c>…).</summary>
    public static string PassName(UnattendPass pass) => UnattendXml.PassOrder[(int)pass];

    /// <summary>Composants d'un fragment, ou null et l'erreur (français, courte) si le XML est invalide.</summary>
    public static IReadOnlyList<FragmentComponent>? Parse(UnattendFragment fragment, out string? error, out string? detail)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        detail = null;
        if (!Enum.IsDefined(fragment.Pass))
        {
            error = $"passe inconnue ({(int)fragment.Pass})";
            return null;
        }

        XElement wrapper;
        try
        {
            // L'enveloppe tient sur la première ligne : les numéros de ligne restent ceux du fragment.
            var body = XmlDeclaration().Replace(fragment.Xml ?? string.Empty, string.Empty, 1);
            var text = $"<fragment xmlns=\"{UnattendXml.Ns.NamespaceName}\" xmlns:wcm=\"{UnattendXml.Wcm.NamespaceName}\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">{body}</fragment>";
            using var reader = XmlReader.Create(
                new StringReader(text),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true });
            wrapper = XElement.Load(reader);
        }
        catch (XmlException ex)
        {
            error = $"XML invalide, ligne {ex.LineNumber.ToString(CultureInfo.InvariantCulture)}";
            detail = ex.Message;
            return null;
        }

        var components = new List<FragmentComponent>();
        error = Read(wrapper, PassName(fragment.Pass), components);
        if (error is null && components.Count == 0)
        {
            error = "aucun élément <component>";
        }

        return error is null ? components : null;
    }

    /// <summary>
    /// Fusionne un composant de fragment dans celui du fichier généré : un réglage simple est remplacé, un groupe est fusionné,
    /// un élément de liste est ajouté (<c>add</c>, ou remplacé s'il a la même clé), complété (<c>modify</c>) ou retiré
    /// (<c>remove</c>). Les commandes ordonnées (<c>Order</c>) sont ajoutées après celles qui existent.
    /// </summary>
    public static void Merge(XElement target, XElement fragment)
    {
        foreach (var group in fragment.Elements().GroupBy(e => e.Name).ToList())
        {
            var items = group.ToList();
            if (items.Any(i => i.Attribute(UnattendXml.Wcm + "action") is not null))
            {
                items.ForEach(i => MergeItem(target, i));
                continue;
            }

            var existing = target.Elements(group.Key).ToList();
            if (items.Count == 1 && existing.Count == 1 && items[0].HasElements && existing[0].HasElements)
            {
                Merge(existing[0], items[0]);
                continue;
            }

            if (existing.Count > 0)
            {
                existing[0].ReplaceWith(items);
                existing.Skip(1).Remove();
            }
            else
            {
                target.Add(items);
            }
        }
    }

    private static string? Read(XElement parent, string pass, List<FragmentComponent> components)
    {
        if (parent.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
        {
            return "texte hors d'un élément <component>";
        }

        foreach (var element in parent.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "unattend":
                    if (Read(element, pass, components) is { } nested)
                    {
                        return nested;
                    }

                    break;

                case "settings":
                    var name = (string?)element.Attribute("pass");
                    var known = UnattendXml.PassOrder.FirstOrDefault(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (known is null)
                    {
                        return $"passe inconnue {ShortText.Quote(name, 30)}";
                    }

                    if (Read(element, known, components) is { } inner)
                    {
                        return inner;
                    }

                    break;

                case "component":
                    var component = (string?)element.Attribute("name");
                    if (string.IsNullOrWhiteSpace(component))
                    {
                        return "élément <component> sans attribut name";
                    }

                    components.Add(new FragmentComponent(pass, component.Trim(), (string?)element.Attribute("processorArchitecture"), Normalize(element)));
                    break;

                default:
                    return $"élément inattendu {ShortText.Quote(element.Name.LocalName, 30)} (attendu : component)";
            }
        }

        return null;
    }

    /// <summary>Copie dans l'espace de noms des fichiers de réponses, sans déclarations d'espaces de noms redondantes.</summary>
    private static XElement Normalize(XElement element)
    {
        var copy = new XElement(element);
        foreach (var item in copy.DescendantsAndSelf())
        {
            if (item.Name.Namespace == XNamespace.None)
            {
                item.Name = UnattendXml.Ns + item.Name.LocalName;
            }

            item.Attributes()
                .Where(a => a.IsNamespaceDeclaration && (a.Value == UnattendXml.Ns.NamespaceName || a.Value == UnattendXml.Wcm.NamespaceName || a.Value.Length == 0))
                .Remove();
        }

        return copy;
    }

    private static void MergeItem(XElement target, XElement item)
    {
        var action = ((string?)item.Attribute(UnattendXml.Wcm + "action"))?.Trim().ToLowerInvariant();
        var same = target.Elements(item.Name).Where(e => SameItem(e, item)).ToList();
        switch (action)
        {
            case "remove":
                same.Remove();
                return;

            case "modify" when same.Count > 0:
                Merge(same[0], item);
                return;
        }

        var added = new XElement(item);
        added.SetAttributeValue(UnattendXml.Wcm + "action", "add");
        if (same.Count > 0)
        {
            if (OrderOf(same[0]) is { } position && added.Element(UnattendXml.Ns + "Order") is { } number)
            {
                number.Value = position.ToString(CultureInfo.InvariantCulture);
            }

            same[0].ReplaceWith(added);
            return;
        }

        // Deux commandes ne peuvent pas porter le même numéro : celles du fragment suivent celles du fichier.
        var order = added.Element(UnattendXml.Ns + "Order");
        var siblings = target.Elements(item.Name).ToList();
        if (order is not null)
        {
            var used = siblings.Select(OrderOf).OfType<int>().ToList();
            if (OrderOf(added) is not { } wanted || used.Contains(wanted))
            {
                order.Value = (used.Count == 0 ? 1 : used.Max() + 1).ToString(CultureInfo.InvariantCulture);
            }
        }

        if (siblings.Count > 0)
        {
            siblings[^1].AddAfterSelf(added);
        }
        else
        {
            target.Add(added);
        }
    }

    private static bool SameItem(XElement existing, XElement item)
    {
        if ((string?)item.Attribute(UnattendXml.Wcm + "keyValue") is { } key)
        {
            return string.Equals((string?)existing.Attribute(UnattendXml.Wcm + "keyValue"), key, StringComparison.OrdinalIgnoreCase);
        }

        if (ItemKeys.TryGetValue(item.Name.LocalName, out var child) && Value(item, child) is { } value)
        {
            return string.Equals(Value(existing, child), value, StringComparison.OrdinalIgnoreCase);
        }

        // Sans clé connue, seul un élément au contenu identique (numéro d'ordre à part) est le même.
        return !item.HasElements
            ? !existing.HasElements && existing.Value == item.Value
            : item.Elements().Where(NotOrder).Select(e => (e.Name, e.Value)).SequenceEqual(existing.Elements().Where(NotOrder).Select(e => (e.Name, e.Value)));
    }

    private static bool NotOrder(XElement element) => element.Name.LocalName != "Order";

    private static string? Value(XElement element, string child) => ((string?)element.Element(UnattendXml.Ns + child))?.Trim();

    private static int? OrderOf(XElement element) =>
        int.TryParse(Value(element, "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : null;

    [GeneratedRegex(@"^\uFEFF?\s*<\?xml[^>]*\?>", RegexOptions.CultureInvariant)]
    private static partial Regex XmlDeclaration();
}

public sealed partial class UnattendGenerator
{
    /// <summary>
    /// Ajoute les fragments du preset aux passes lues dans ce scénario : le client WDS ne lit que windowsPE ; un fichier intégré
    /// à l'image ou passé à sysprep ignore windowsPE et offlineServicing.
    /// </summary>
    private static void AddFragments(GenerationState state)
    {
        var fragments = state.Options.Fragments ?? [];
        for (var i = 0; i < fragments.Count; i++)
        {
            if (fragments[i] is not { Enabled: true } fragment)
            {
                continue;
            }

            var path = $"unattend.fragments[{i}]";
            if (UnattendFragments.Parse(fragment, out var error, out var detail) is not { } components)
            {
                var name = string.IsNullOrWhiteSpace(fragment.Name) ? $"Fragment {i + 1}" : $"Fragment {ShortText.Quote(fragment.Name, 30)}";
                state.Issues.Add(new Validation.ValidationIssue(Validation.IssueSeverity.Error, UnattendIssueCodes.FragmentInvalid, $"{name} : {error}.") { Path = path + ".xml", Detail = detail });
                continue;
            }

            foreach (var component in components.Where(c => IsReadBy(state.Request.Scenario, c.Pass)))
            {
                var target = state.FragmentTarget(component.Pass, component.Name, component.Architecture, component.Element);
                UnattendFragments.Merge(target, component.Element);
                WarnIgnoredByDiskRule(state, component, path);
                if (AnswerFileSecretScan.Find(component.Element.ToString()) != AnswerFileSecrets.None)
                {
                    state.MarkSecret();
                }
            }
        }
    }

    /// <summary>Réglages de l'installation de Windows encore appliqués quand la règle du disque prend sa place : l'environnement de WinPE.</summary>
    private static readonly string[] AppliedBeforeDiskRule = ["RunSynchronous", "RunAsynchronous", "Display", "EnableFirewall", "EnableNetwork", "LogPath", "PageFile"];

    private static void WarnIgnoredByDiskRule(GenerationState state, FragmentComponent component, string path)
    {
        if (state.SetupDisk is null || component.Pass != WindowsPEPass || !component.Name.Equals("Microsoft-Windows-Setup", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var ignored = component.Element.Elements().Select(e => e.Name.LocalName).Except(AppliedBeforeDiskRule, StringComparer.Ordinal).ToList();
        if (ignored.Count > 0)
        {
            state.Issues.Warn(
                UnattendIssueCodes.DiskRuleIgnoresFragment,
                $"Réglage avancé sans effet avec la règle du disque : {ShortText.Cut(string.Join(", ", ignored), 50)}.",
                path + ".xml",
                detail: "Le script applique l'image à la place de l'installation de Windows. Avec un disque par numéro, elle lit ces réglages.");
        }
    }

    private static bool IsReadBy(UnattendScenario scenario, string pass) => scenario switch
    {
        UnattendScenario.MediaInstall => true,
        UnattendScenario.WdsClient => pass == WindowsPEPass,
        _ => pass is not (WindowsPEPass or OfflineServicingPass),
    };
}
