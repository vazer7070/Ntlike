using System.Globalization;
using System.Xml.Linq;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>
/// Ce qu'il faut ajouter au fichier généré, sous forme de fragments, pour retrouver le fichier d'origine : l'inverse de
/// <see cref="UnattendFragments.Merge(XElement, XElement)"/>.
/// </summary>
internal static class AnswerFileResidual
{
    /// <summary>Ordre des réglages d'une partition dans l'éditeur de partitions.</summary>
    private static readonly string[] PartitionOrder = ["Order", "PartitionID", "Format", "Label", "Letter", "TypeID", "Active"];

    /// <summary>Un fragment par composant qui diffère.</summary>
    public static List<UnattendFragment> Compute(AnswerFileModel original, AnswerFileModel generated)
    {
        var (left, right) = AnswerFileComparer.Relax(original, generated);
        DropArchitecture(left);
        DropArchitecture(right);
        var fragments = new List<UnattendFragment>();
        foreach (var component in left.Components)
        {
            var target = right.Find(component.Pass, component.Name, Architecture(component, left));
            if (target is null)
            {
                if (AnswerFileCanon.Flatten([component.Element]).Count > 0)
                {
                    Add(fragments, component, left, new XElement(component.Element));
                }
            }
            else if (Subtract(component.Element, target.Element) is { } rest)
            {
                Add(fragments, component, left, rest);
            }
        }

        foreach (var component in right.Components.Where(c => left.Find(c.Pass, c.Name, Architecture(c, right)) is null))
        {
            if (Subtract(new XElement(component.Element.Name, component.Element.Attributes()), component.Element) is { } rest)
            {
                fragments.Add(ToFragment(component, "Retrait : " + ShortName(component.Name), [rest]));
            }
        }

        if (original.RootElements.Count > 0)
        {
            var kept = original.RootElements.Where(e => generated.RootElements.All(g => g.Name != e.Name)).ToList();
            if (kept.Count > 0)
            {
                fragments.Add(new UnattendFragment { Name = "Blocs hors des passes", Pass = UnattendPass.Specialize, Xml = Root(kept) });
            }
        }

        return fragments;
    }

    /// <summary>Un fragment sans architecture suit celle du fichier généré, donc celle de l'image.</summary>
    private static void DropArchitecture(AnswerFileModel model)
    {
        foreach (var component in model.Components.Where(c => c.Architecture == model.Architecture))
        {
            component.Element.SetAttributeValue("processorArchitecture", null);
        }
    }

    /// <summary>Remplace tout le composant généré par celui du fichier d'origine.</summary>
    public static UnattendFragment Whole(AnswerFileComponent component, AnswerFileModel model, bool isGenerated) =>
        ToFragment(component, ShortName(component.Name), isGenerated ? [Removal(component, model), new XElement(component.Element)] : [new XElement(component.Element)]);

    /// <summary>Nom court d'un composant de Windows.</summary>
    public static string ShortName(string component) =>
        component.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) ? component["Microsoft-Windows-".Length..] : component;

    /// <summary>Éléments à fusionner dans <paramref name="generated"/> pour obtenir <paramref name="original"/> ; null s'ils font la même chose.</summary>
    internal static XElement? Subtract(XElement original, XElement generated)
    {
        var rest = new XElement(original.Name, original.Attributes());
        foreach (var name in original.Elements().Concat(generated.Elements()).Select(e => e.Name).Distinct().ToList())
        {
            rest.Add(Subtract(name, original.Elements(name).ToList(), generated.Elements(name).ToList()));
        }

        return rest.HasElements ? rest : null;
    }

    private static List<XElement> Subtract(XName name, List<XElement> original, List<XElement> generated)
    {
        var before = AnswerFileCanon.Flatten(original);
        var after = AnswerFileCanon.Flatten(generated);
        if (AnswerFileCanon.Same(before, after))
        {
            return [];
        }

        if (before.Count == 0)
        {
            // Réglage par réglage : ce que le preset ajoutera ensuite au même groupe reste.
            return generated is [{ HasElements: true } group] && group.Attribute(UnattendXml.Wcm + "action") is null
                ? Subtract(new XElement(name), group) is { } settings ? [settings] : []
                : [Action(new XElement(name), "remove")];
        }

        if (generated.Count == 0)
        {
            return original.Select(e => new XElement(e)).ToList();
        }

        var isList = original.Concat(generated).Any(e => e.Attribute(UnattendXml.Wcm + "action") is not null) || original.Count > 1 || generated.Count > 1;
        if (!isList)
        {
            var (left, right) = (original[0], generated[0]);
            if (!left.HasElements || !right.HasElements || AnswerFileCanon.ReadPassword(left) is not null)
            {
                return [new XElement(left)];
            }

            return Subtract(left, right) is { } inner ? [inner] : [];
        }

        return UnattendFragments.KeyOf(name.LocalName) is { } key ? Keyed(name, key, original, generated) : Unkeyed(name, original, generated);
    }

    private static List<XElement> Keyed(XName name, string key, List<XElement> original, List<XElement> generated)
    {
        string? Id(XElement item) => ((string?)item.Element(UnattendXml.Ns + key))?.Trim().ToLowerInvariant();

        // Une clé absente ou répétée ne désigne plus un élément : toute la liste est remplacée.
        if (original.Concat(generated).Any(i => string.IsNullOrEmpty(Id(i))) || original.DistinctBy(Id).Count() != original.Count || generated.DistinctBy(Id).Count() != generated.Count)
        {
            return Replace(name, original);
        }

        var result = new List<XElement>();
        foreach (var item in generated.Where(g => original.All(o => Id(o) != Id(g))))
        {
            result.Add(Action(new XElement(name, new XElement(item.Element(UnattendXml.Ns + key)!)), "remove"));
        }

        foreach (var item in original)
        {
            if (generated.FirstOrDefault(g => Id(g) == Id(item)) is not { } same)
            {
                result.Add(Action(new XElement(item), "add"));
            }
            else if (!AnswerFileCanon.Same(item, same) && Subtract(item, same) is { } rest)
            {
                rest.Elements(UnattendXml.Ns + key).Remove();
                rest.AddFirst(new XElement(item.Element(UnattendXml.Ns + key)!));
                rest.Attributes().Where(a => a.Name.Namespace == UnattendXml.Wcm).Remove();
                result.Add(Action(rest, "modify"));
            }
        }

        return result;
    }

    private static List<XElement> Unkeyed(XName name, List<XElement> original, List<XElement> generated)
    {
        // Les éléments générés en trop sont retirés, ceux qui manquent ajoutés à la fin, si l'ordre obtenu est bien celui d'origine.
        var left = InOrder(original);
        var right = InOrder(generated);
        var kept = 0;
        var removed = new List<XElement>();
        foreach (var item in right)
        {
            if (kept < left.Count && AnswerFileCanon.Same(WithoutOrder(left[kept]), WithoutOrder(item)))
            {
                kept++;
            }
            else
            {
                removed.Add(item);
            }
        }

        if (kept == 0 || removed.Any(r => right.Except(removed).Any(k => AnswerFileCanon.Same(WithoutOrder(r), WithoutOrder(k)))))
        {
            return kept == 0 && removed.Count == 0 ? left.Select(i => Action(new XElement(i), "add")).ToList() : Replace(name, original);
        }

        return [.. removed.Select(r => Action(new XElement(r), "remove")), .. left.Skip(kept).Select(i => Action(new XElement(i), "add"))];
    }

    private static List<XElement> Replace(XName name, List<XElement> original) =>
        [Action(new XElement(name), "remove"), .. original.Select(i => Action(new XElement(i), "add"))];

    private static List<XElement> InOrder(List<XElement> items) => items
        .OrderBy(i => int.TryParse((string?)i.Element(UnattendXml.Ns + "Order"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue)
        .ToList();

    private static XElement WithoutOrder(XElement item)
    {
        var copy = new XElement(item);
        copy.Element(UnattendXml.Ns + "Order")?.Remove();
        return copy;
    }

    private static XElement Action(XElement element, string action)
    {
        element.SetAttributeValue(UnattendXml.Wcm + "action", action);
        return element;
    }

    private static string Architecture(AnswerFileComponent component, AnswerFileModel model) =>
        component.Architecture.Length == 0 ? model.Architecture : component.Architecture;

    private static XElement Removal(AnswerFileComponent component, AnswerFileModel model)
    {
        var element = new XElement(UnattendXml.Ns + "component", new XAttribute("name", component.Name));
        if (Architecture(component, model) != model.Architecture)
        {
            element.Add(new XAttribute("processorArchitecture", component.Architecture));
        }

        return Action(element, "remove");
    }

    /// <summary>Le découpage du disque a son propre fragment, écrit comme l'éditeur de partitions l'écrit.</summary>
    private static void Add(List<UnattendFragment> fragments, AnswerFileComponent component, AnswerFileModel model, XElement rest)
    {
        if (component is { Pass: "windowsPE", Name: "Microsoft-Windows-Setup" } && component.Architecture == model.Architecture
            && rest.Element(UnattendXml.Ns + "DiskConfiguration") is { } disk && disk.Elements(UnattendXml.Ns + "Disk").Any(d => (string?)d.Attribute(UnattendXml.Wcm + "action") is null or "add"))
        {
            var target = rest.Element(UnattendXml.Ns + "ImageInstall")?.Element(UnattendXml.Ns + "OSImage")?.Element(UnattendXml.Ns + "InstallTo");
            disk.Remove();
            target?.Remove();
            UnattendXml.RemoveEmptyElements(rest);
            fragments.Add(new UnattendFragment { Name = PartitionsName, Pass = UnattendPass.WindowsPE, Xml = Partitions(disk, target) });
        }

        if (rest.HasElements)
        {
            fragments.Add(ToFragment(component, ShortName(component.Name), [rest]));
        }
    }

    /// <summary>Nom du fragment des partitions, le même que celui de la page « Fichier de réponses ».</summary>
    internal const string PartitionsName = "Partitions";

    private static string Partitions(XElement configuration, XElement? target)
    {
        var copy = new XElement(configuration);
        if (copy.Element(UnattendXml.Ns + "WillShowUI") is { } shown)
        {
            shown.Remove();
            copy.AddFirst(shown);
        }
        else
        {
            copy.AddFirst(UnattendXml.Text("WillShowUI", "OnError"));
        }

        foreach (var disk in copy.Elements(UnattendXml.Ns + "Disk"))
        {
            Action(disk, "add");
            if (disk.Element(UnattendXml.Ns + "WillWipeDisk") is null)
            {
                disk.Add(UnattendXml.Text("WillWipeDisk", "false"));
            }

            Sort(disk, ["DiskID", "WillWipeDisk", "CreatePartitions", "ModifyPartitions"]);
            if (disk.Element(UnattendXml.Ns + "CreatePartitions") is { } create)
            {
                Renumber(create, InOrder(create.Elements().ToList()), ["Order", "Type", "Size", "Extend"]);
            }

            if (disk.Element(UnattendXml.Ns + "ModifyPartitions") is { } modify)
            {
                var items = modify.Elements().Where(i => i.Elements().Any(e => e.Name.LocalName is not ("Order" or "PartitionID"))).ToList();
                Renumber(modify, items.OrderBy(i => int.TryParse((string?)i.Element(UnattendXml.Ns + "PartitionID"), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : int.MaxValue).ToList(), PartitionOrder);
                if (!modify.HasElements)
                {
                    modify.Remove();
                }
            }
        }

        var component = new XElement(UnattendXml.Ns + "component", new XAttribute("name", "Microsoft-Windows-Setup"), copy);
        if (target is not null)
        {
            component.Add(UnattendXml.El("ImageInstall", UnattendXml.El("OSImage", new XElement(target))));
        }

        return Format([component]);
    }

    private static void Renumber(XElement list, List<XElement> items, string[] order)
    {
        list.RemoveNodes();
        for (var i = 0; i < items.Count; i++)
        {
            Action(items[i], "add");
            items[i].SetElementValue(UnattendXml.Ns + "Order", i + 1);
            Sort(items[i], order);
            list.Add(items[i]);
        }
    }

    private static void Sort(XElement element, string[] order)
    {
        var children = element.Elements().OrderBy(e => Array.IndexOf(order, e.Name.LocalName) is >= 0 and var i ? i : order.Length).ToList();
        element.RemoveNodes();
        element.Add(children);
    }

    private static UnattendFragment ToFragment(AnswerFileComponent component, string name, IEnumerable<XElement> elements) => new()
    {
        Name = name,
        Pass = (UnattendPass)UnattendXml.PassOrder.ToList().IndexOf(component.Pass),
        Xml = Format(elements),
    };

    private static string Root(IEnumerable<XElement> elements) => Format([new XElement(UnattendXml.Ns + "unattend", elements)]);

    /// <summary>
    /// Texte lisible, sans l'espace de noms des fichiers de réponses ni les attributs communs à tous les composants de Windows, que
    /// tout fragment a déjà.
    /// </summary>
    private static string Format(IEnumerable<XElement> elements) => string.Join("\r\n", elements.Select(element =>
    {
        var copy = new XElement(element);
        if (copy.Name == UnattendXml.Ns + "component")
        {
            copy.Attributes().Where(AnswerFileCanon.IsCommon).Remove();
        }

        foreach (var item in copy.DescendantsAndSelf().Where(e => e.Name.Namespace == UnattendXml.Ns).ToList())
        {
            item.Name = item.Name.LocalName;
        }

        // Dans un bloc étranger, l'espace de noms par défaut reste celui du bloc.
        copy.DescendantsAndSelf().Attributes()
            .Where(a => a.IsNamespaceDeclaration && (a.Value == UnattendXml.Ns.NamespaceName || a.Value == UnattendXml.Wcm.NamespaceName || a.Value.Length == 0))
            .Remove();
        var used = copy.DescendantsAndSelf().Select(e => e.Name.Namespace).Concat(copy.DescendantsAndSelf().Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => a.Name.Namespace)).ToHashSet();
        copy.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration && !used.Contains(a.Value)).Remove();
        if (used.Contains(UnattendXml.Wcm))
        {
            copy.Add(new XAttribute(XNamespace.Xmlns + "wcm", UnattendXml.Wcm.NamespaceName));
        }

        return copy.ToString().ReplaceLineEndings("\r\n");
    }));
}
