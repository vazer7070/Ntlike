using System.Net;
using System.Security;
using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Import;

internal sealed partial class AnonymousNames
{
    /// <summary>Les noms restent, un mot de passe est masqué au lieu d'être vidé.</summary>
    private bool _onlySecrets;

    /// <summary>Texte libre dont seuls les mots de passe et les clés de produit reconnaissables sont masqués.</summary>
    internal static string WithoutSecrets(string text)
    {
        text = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('<') ? new AnonymousNames { _onlySecrets = true }.RewriteXml(text) : text;
        return ProductKey().Replace(WithoutCommandSecrets(SecretMasker.Default.Apply(text)), SecretMasker.Mask);
    }

    /// <summary>
    /// Vide les mots de passe d'un XML et remplace les noms que ses éléments annoncent. Lu comme un texte : un fragment peut avoir plusieurs racines, des préfixes de Windows non
    /// déclarés, ou une faute qui l'empêche d'être lu ; tout le reste garde sa forme.
    /// </summary>
    /// <param name="xml">Texte.</param>
    /// <param name="isEnclosed">Contenu d'un commentaire ou d'un bloc CDATA, qui n'en contient pas d'autre.</param>
    private string RewriteXml(string xml, bool isEnclosed = false)
    {
        var result = new StringBuilder(xml.Length);

        // Élément secret ouvert, et éléments du même nom ouverts dedans.
        var secret = string.Empty;
        var depth = 0;
        var element = string.Empty;
        for (var i = 0; i < xml.Length;)
        {
            if (!isEnclosed && (Enclosed("<!--", "-->") || Enclosed("<![CDATA[", "]]>")))
            {
                continue;
            }

            if (xml[i] == '<' && TagEnd(xml, i) is > 0 and var end)
            {
                var tag = xml[i..end];
                var name = LocalName(tag);
                element = tag[1] == '/' ? string.Empty : name;
                if (tag[1] == '/')
                {
                    depth -= depth > 0 && name == secret ? 1 : 0;
                }
                else if (!tag.EndsWith("/>", StringComparison.Ordinal) && (depth > 0 ? name == secret : IsSecretElement(name)))
                {
                    secret = name;
                    depth++;
                }

                result.Append(tag);
                i = end;
                continue;
            }

            var next = xml.IndexOf('<', i + 1);
            next = next < 0 ? xml.Length : next;
            var text = xml[i..next];
            result.Append(string.IsNullOrWhiteSpace(text) ? text : depth == 0 ? Leaf(element, text) : element == "PlainText" ? text : _onlySecrets ? SecretMasker.Mask : string.Empty);
            i = next;

            bool Enclosed(string open, string close)
            {
                if (string.CompareOrdinal(xml, i, open, 0, open.Length) != 0)
                {
                    return false;
                }

                var start = i + open.Length;
                var stop = xml.IndexOf(close, start, StringComparison.Ordinal);
                stop = stop < 0 ? xml.Length : stop;
                if (depth == 0)
                {
                    result.Append(open).Append(RewriteXml(xml[start..stop], isEnclosed: true)).Append(xml.AsSpan(stop, Math.Min(close.Length, xml.Length - stop)));
                }

                i = Math.Min(xml.Length, stop + close.Length);
                return true;
            }
        }

        return result.ToString();
    }

    /// <summary>Texte d'un élément dont le nom dit la nature.</summary>
    private string Leaf(string element, string text)
    {
        var value = WebUtility.HtmlDecode(text).Trim();
        if (_onlySecrets || value.AsSpan().IndexOfAny('%', '{', '*') >= 0)
        {
            return text;
        }

        var replaced = element switch
        {
            "Domain" or "JoinDomain" or "JoinWorkgroup" => Domain(value),
            "Username" => Account(value),
            "MachineObjectOU" => Unit(value),
            "RegisteredOwner" or "FullName" => Replace(PrivacyKind.Person, value, string.Empty),
            "RegisteredOrganization" or "Organization" => Replace(PrivacyKind.Organization, value, string.Empty),
            "ComputerName" => Computer(value, isLinux: false),
            "SupportPhone" => string.Empty,
            _ => value,
        };
        return replaced == value ? text : SecurityElement.Escape(replaced) ?? string.Empty;
    }

    private static bool IsSecretElement(string name) =>
        name.EndsWith("Password", StringComparison.OrdinalIgnoreCase) || name is "AccountData" or "keyMaterial";

    /// <summary>Position qui suit le « &gt; » d'une balise, ou 0 si le « &lt; » n'en ouvre pas une complète.</summary>
    private static int TagEnd(string xml, int start)
    {
        if (start + 1 >= xml.Length || !(char.IsLetter(xml[start + 1]) || xml[start + 1] is '/' or '?' or '!' or '_'))
        {
            return 0;
        }

        var quote = '\0';
        for (var i = start + 1; i < xml.Length; i++)
        {
            var c = xml[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static string LocalName(string tag)
    {
        var name = tag.TrimStart('<', '/');
        var end = name.IndexOfAny([' ', '\t', '\r', '\n', '/', '>']);
        name = end < 0 ? name : name[..end];
        return name[(name.IndexOf(':', StringComparison.Ordinal) + 1)..];
    }
}
