using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Unattend;

/// <summary>
/// Briques XML des fichiers de réponses : espaces de noms, composants, éléments de liste (<c>wcm:action</c>) et
/// sérialisation canonique (octets ASCII derrière une déclaration utf-8, CRLF, indentation par tabulations).
/// </summary>
internal static class UnattendXml
{
    /// <summary>Espace de noms des fichiers de réponses.</summary>
    public static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    /// <summary>Espace de noms des attributs <c>wcm:action</c> et <c>wcm:keyValue</c>.</summary>
    public static readonly XNamespace Wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

    /// <summary>Jeton de clé publique des composants Windows.</summary>
    public const string PublicKeyToken = "31bf3856ad364e35";

    /// <summary>Déclaration XML écrite en tête de chaque fichier.</summary>
    public const string Declaration = "<?xml version=\"1.0\" encoding=\"utf-8\"?>";

    /// <summary>Ordre d'exécution des passes de configuration.</summary>
    public static readonly IReadOnlyList<string> PassOrder =
        ["windowsPE", "offlineServicing", "generalize", "specialize", "auditSystem", "auditUser", "oobeSystem"];

    /// <summary>Valeur de l'attribut <c>processorArchitecture</c> pour une architecture d'image.</summary>
    public static string ArchitectureToken(ImageArchitecture architecture) => architecture switch
    {
        ImageArchitecture.X86 => "x86",
        ImageArchitecture.Arm64 => "arm64",
        _ => "amd64",
    };

    /// <summary>Élément de l'espace de noms unattend (les contenus null sont ignorés).</summary>
    public static XElement El(string name, params object?[] content) => new(Ns + name, content);

    public static XElement Text(string name, string value) => new(Ns + name, value);

    public static XElement Bool(string name, bool value) => new(Ns + name, value ? "true" : "false");

    public static XElement Int(string name, long value) => new(Ns + name, value.ToString(CultureInfo.InvariantCulture));

    /// <summary>Élément de liste <c>wcm:action="add"</c>, avec <c>wcm:keyValue</c> facultatif.</summary>
    public static XElement Add(string name, string? keyValue, params object?[] content)
    {
        var element = new XElement(Ns + name, new XAttribute(Wcm + "action", "add"));
        if (keyValue is not null)
        {
            element.Add(new XAttribute(Wcm + "keyValue", keyValue));
        }

        element.Add(content);
        return element;
    }

    /// <summary>Élément <c>component</c> avec les attributs standard.</summary>
    public static XElement Component(string name, string architecture) => new(
        Ns + "component",
        new XAttribute("name", name),
        new XAttribute("processorArchitecture", architecture),
        new XAttribute("publicKeyToken", PublicKeyToken),
        new XAttribute("language", "neutral"),
        new XAttribute("versionScope", "nonSxS"));

    /// <summary>
    /// Éléments vides conservés délibérément : <c>Key</c> (clé de produit vide qui évite la page de saisie, comme Rufus) et
    /// <c>Value</c> (mot de passe vide en clair).
    /// </summary>
    private static readonly HashSet<string> KeptEmptyElements = new(StringComparer.Ordinal) { "Key", "Value" };

    /// <summary>
    /// Retire, sous <paramref name="root"/>, les éléments sans attribut, sans enfant et sans texte (hors <c>Key</c> et
    /// <c>Value</c>), jusqu'à stabilité : un parent vidé par la suppression de ses enfants est retiré à son tour.
    /// </summary>
    public static void RemoveEmptyElements(XElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        while (true)
        {
            var empty = root.Descendants()
                .Where(e => !e.HasAttributes && !e.HasElements && e.Value.Length == 0 && !KeptEmptyElements.Contains(e.Name.LocalName))
                .ToList();
            if (empty.Count == 0)
            {
                return;
            }

            empty.ForEach(e => e.Remove());
        }
    }

    /// <summary>
    /// Nettoie les textes de l'arbre : retire les caractères interdits en XML 1.0 (caractères de contrôle, demi-paires de
    /// substitution) et remplace les sauts de ligne par des espaces (valeurs sur une ligne, fins de ligne CRLF garanties).
    /// Retourne vrai si un texte a été modifié.
    /// </summary>
    public static bool CleanTree(XElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var changed = false;
        foreach (var text in root.DescendantNodes().OfType<XText>().ToList())
        {
            var clean = CleanText(text.Value);
            if (!string.Equals(clean, text.Value, StringComparison.Ordinal))
            {
                text.Value = clean;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Texte sans caractère interdit en XML 1.0, sauts de ligne remplacés par des espaces.</summary>
    public static string CleanText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '\r' or '\n')
            {
                builder.Append(' ');
            }
            else if (char.IsHighSurrogate(c))
            {
                if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    builder.Append(c).Append(value[i + 1]);
                    i++;
                }
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Sérialise le document : déclaration <c>utf-8</c>, octets ASCII (caractères non ASCII en références de caractères),
    /// fins de ligne CRLF, indentation par tabulations, saut de ligne final. Le préfixe <c>wcm</c> est déclaré sur la racine
    /// uniquement s'il est utilisé.
    /// </summary>
    public static byte[] Serialize(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new ArgumentException("Document sans racine.", nameof(document));
        if (root.Attribute(XNamespace.Xmlns + "wcm") is null
            && root.DescendantsAndSelf().Attributes().Any(a => a.Name.Namespace == Wcm))
        {
            root.Add(new XAttribute(XNamespace.Xmlns + "wcm", Wcm.NamespaceName));
        }

        var settings = new XmlWriterSettings
        {
            Encoding = new ASCIIEncoding(),
            OmitXmlDeclaration = true,
            Indent = true,
            IndentChars = "\t",
            NewLineChars = "\r\n",
            NewLineHandling = NewLineHandling.Entitize,
            CloseOutput = false,
        };

        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes(Declaration + "\r\n"));
        using (var writer = XmlWriter.Create(stream, settings))
        {
            root.WriteTo(writer);
        }

        stream.Write("\r\n"u8);
        return stream.ToArray();
    }
}
