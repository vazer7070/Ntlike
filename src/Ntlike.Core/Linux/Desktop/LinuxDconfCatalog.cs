using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Desktop;

/// <summary>Clé dconf qu'un système connaît.</summary>
/// <param name="Key">Clé complète (<c>/org/gnome/desktop/interface/clock-format</c>).</param>
/// <param name="Default">Valeur par défaut, au format GVariant.</param>
/// <param name="Summary">Description de l'auteur, en général en anglais.</param>
/// <param name="Values">Valeurs possibles d'une énumération, au format GVariant ; vide sinon.</param>
public sealed record LinuxDconfKey(string Key, string Default, string? Summary, IReadOnlyList<string> Values);

/// <summary>Clés dconf décrites par les schémas GSettings d'un système (<c>/usr/share/glib-2.0/schemas</c>).</summary>
public static class LinuxDconfCatalog
{
    private const string Folder = "/usr/share/glib-2.0/schemas";

    /// <summary>Clés des schémas à emplacement fixe, triées ; les valeurs par défaut de la distribution (<c>.gschema.override</c>) comptent.</summary>
    public static IReadOnlyList<LinuxDconfKey> Read(ILinuxRoot root, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(root);
        var enums = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var schemas = new List<XElement>();
        foreach (var file in root.List(Folder).Where(e => e.Name.EndsWith(".xml", StringComparison.Ordinal)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Parse(root, Folder + "/" + file.Name) is not { } document)
            {
                continue;
            }

            foreach (var item in document.Descendants("enum").Where(e => e.Attribute("id") is not null))
            {
                enums.TryAdd(item.Attribute("id")!.Value, item.Elements("value").Select(v => v.Attribute("nick")?.Value).OfType<string>().Select(v => $"'{v}'").ToList());
            }

            schemas.AddRange(document.Descendants("schema"));
        }

        var overrides = ReadOverrides(root);
        var keys = new Dictionary<string, LinuxDconfKey>(StringComparer.Ordinal);
        foreach (var schema in schemas)
        {
            if (schema.Attribute("path")?.Value is not { Length: > 1 } path)
            {
                continue;
            }

            var id = schema.Attribute("id")?.Value ?? string.Empty;
            foreach (var key in schema.Elements("key"))
            {
                if (key.Attribute("name")?.Value is not { } name)
                {
                    continue;
                }

                var values = key.Attribute("enum")?.Value is { } type ? enums.GetValueOrDefault(type) ?? []
                    : key.Element("choices")?.Elements("choice").Select(c => c.Attribute("value")?.Value).OfType<string>().Select(v => $"'{v}'").ToList() ?? [];
                keys.TryAdd(path + name, new LinuxDconfKey(
                    path + name, overrides.GetValueOrDefault((id, name)) ?? Clean(key.Element("default")?.Value) ?? string.Empty, Clean(key.Element("summary")?.Value) ?? Clean(key.Element("description")?.Value), values));
            }
        }

        return keys.Values.OrderBy(k => k.Key, StringComparer.Ordinal).ToList();
    }

    /// <summary>Valeurs de la distribution ; celles d'un seul bureau (<c>[schéma:ubuntu]</c>) comptent si une session du système porte son nom.</summary>
    private static Dictionary<(string Schema, string Name), string> ReadOverrides(ILinuxRoot root)
    {
        var values = new Dictionary<(string, string), string>();
        var desktops = new[] { "/usr/share/wayland-sessions", "/usr/share/xsessions" }
            .SelectMany(f => root.List(f).Select(e => root.ReadText(f + "/" + e.Name) ?? string.Empty))
            .SelectMany(t => t.Split('\n').Where(l => l.StartsWith("DesktopNames=", StringComparison.Ordinal)))
            .SelectMany(l => l["DesktopNames=".Length..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var file in root.List(Folder).Where(e => e.Name.EndsWith(".gschema.override", StringComparison.Ordinal)))
        {
            var schema = string.Empty;
            foreach (var line in (root.ReadText(Folder + "/" + file.Name) ?? string.Empty).Split('\n'))
            {
                var text = line.Trim();
                if (text is ['[', .., ']'])
                {
                    schema = text[1..^1].Split(':') is [var name, var desktop] ? desktops.Contains(desktop) ? name : string.Empty : text[1..^1];
                }
                else if (schema.Length > 0 && !text.StartsWith('#') && text.IndexOf('=', StringComparison.Ordinal) is var equal and > 0)
                {
                    values[(schema, text[..equal].TrimEnd())] = text[(equal + 1)..].TrimStart();
                }
            }
        }

        return values;
    }

    private static XDocument? Parse(ILinuxRoot root, string path)
    {
        try
        {
            // Certains schémas désignent une DTD : elle n'est pas lue.
            using var reader = XmlReader.Create(root.OpenRead(path), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CloseInput = true });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string? Clean(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) is { Length: > 0 } clean ? clean : null;
}
