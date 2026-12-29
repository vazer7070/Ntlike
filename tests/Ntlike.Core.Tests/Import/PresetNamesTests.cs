using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

/// <summary>La table des noms suit le modèle : un réglage ou une valeur ajoutés sans nom, un nom mort ou mal écrit arrêtent les essais.</summary>
public sealed partial class PresetNamesTests
{
    /// <summary>Noms propres et mots communs aux deux langues, qu'un nom de propriété peut porter lui aussi.</summary>
    private static readonly HashSet<string> SameInFrench = new(StringComparer.OrdinalIgnoreCase)
    {
        "action", "application", "architecture", "architectures", "conditions", "moment", "pack", "phase", "arguments", "bitlocker", "compression", "description", "destination", "groups", "machine", "metric", "mode", "module",
        "mtu", "options", "organization", "registration", "service", "source", "suite", "sections", "variant", "version", "vlan", "xml", "raid", "proxy", "section", "type", "packages", "port", "shell",
        "partitions", "client", "domain", "snapins", "media", "disk", "systemd", "suites", "scripts",
    };

    private static readonly HashSet<string> English =
    [
        "the", "and", "with", "enable", "enabled", "disable", "disabled", "name", "path", "file", "files", "folder", "user", "users", "password", "key", "keys", "list", "network",
        "driver", "drivers", "server", "size", "delay", "time", "timeout", "account", "command", "commands", "build number", "image name", "add", "remove", "update", "updates", "settings",
    ];

    /// <summary>Tout ce qu'une comparaison peut nommer : propriétés simples, listes et objets facultatifs.</summary>
    private static readonly IReadOnlyDictionary<string, JsonPropertyInfo> Settings = Walk(PresetContract.PresetTypeInfo, string.Empty).ToDictionary(s => s.Path, s => s.Property, StringComparer.Ordinal);

    [Fact]
    public void EverySetting_HasItsName()
    {
        var missing = Settings.Keys.Where(p => !PresetNames.All.Entries.ContainsKey(p)).ToList();
        Assert.True(missing.Count == 0, "Sans nom dans PresetNames.txt :\n" + string.Join('\n', missing));
        Assert.True(Settings.Count > 1000);
    }

    [Fact]
    public void EveryName_HasItsSetting()
    {
        var dead = PresetNames.All.Entries.Keys.Where(p => !Settings.ContainsKey(p)).ToList();
        Assert.True(dead.Count == 0, "Réglages disparus :\n" + string.Join('\n', dead));
    }

    [Fact]
    public void EveryValue_HasItsText()
    {
        var expected = Settings.Values.Select(ValueType).Where(t => t.IsEnum).Distinct().SelectMany(t => Enum.GetNames(t).Select(n => $"{t.Name}.{n}")).ToHashSet(StringComparer.Ordinal);
        var (known, own) = (PresetNames.All.Values.Keys.Where(k => !k.Contains('=', StringComparison.Ordinal)).ToList(), PresetNames.All.Values.Keys.Where(k => k.Contains('=', StringComparison.Ordinal)).ToList());
        Assert.Empty(expected.Except(known));
        Assert.Empty(known.Except(expected));
        Assert.All(own, key =>
        {
            var split = key.Split('=');
            var type = ValueType(Settings[split[0]]);
            Assert.True(type == typeof(bool) ? split[1] is "true" or "false" : type == typeof(string) || (type == typeof(int) ? int.TryParse(split[1], out _) : Enum.GetNames(type).Contains(split[1])), key);
        });
        Assert.All(PresetNames.All.Values, v => Assert.True(v.Value.Length is > 0 and <= 60 && !v.Value.EndsWith('.') && v.Value.Trim() == v.Value, $"{v.Key} : {v.Value}"));
    }

    [Fact]
    public void Names_AreShortFrenchAndWithoutFullStop()
    {
        var problems = new List<string>();
        foreach (var (path, entry) in PresetNames.All.Entries)
        {
            var property = path[(path.LastIndexOf('.') + 1)..];
            foreach (var name in new[] { entry.Text, entry.One, entry.Changes, entry.Change }.OfType<string>())
            {
                var plain = name.Replace("#", string.Empty, StringComparison.Ordinal).Replace("Windows Update", string.Empty, StringComparison.Ordinal);
                if (name.Length is 0 or > 40)
                {
                    problems.Add($"{path} : {name.Length} caractères : {name}");
                }

                if (name.EndsWith('.') || name.Trim() != name || !(char.IsUpper(name[0]) || !char.IsLetter(name[0]) || Lowercase().IsMatch(name)))
                {
                    problems.Add($"{path} : majuscule ou point : {name}");
                }

                if (name.Equals(property, StringComparison.OrdinalIgnoreCase) && !SameInFrench.Contains(name) && !Acronym().IsMatch(name))
                {
                    problems.Add($"{path} : nom du fichier : {name}");
                }

                if (CamelCase().IsMatch(plain) || English.Overlaps(Words().Split(plain.ToLowerInvariant())))
                {
                    problems.Add($"{path} : mot du fichier ou anglais : {name}");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void Names_AreNeverSharedInsideOnePart()
    {
        // Un élément de liste est nommé avant sa propriété : elle ne se confond qu'avec ses voisines.
        var shared = PresetNames.All.Entries.Values
            .GroupBy(e => (Owner: e.Path.Contains("[]", StringComparison.Ordinal) ? e.Path[..(e.Path.LastIndexOf("[]", StringComparison.Ordinal) + 2)] : PresetParts.Of(e.Path).Id, Name: e.Name.ToUpperInvariant()))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key.Name} : {string.Join(", ", g.Select(e => e.Path))}")
            .ToList();
        Assert.True(shared.Count == 0, string.Join('\n', shared));
        var values = PresetNames.All.Values.Where(v => !v.Key.Contains('=', StringComparison.Ordinal)).GroupBy(v => (v.Key.Split('.')[0], v.Value)).Where(g => g.Count() > 1).Select(g => string.Join(", ", g.Select(v => v.Key)));
        Assert.Empty(values);
    }

    [Fact]
    public void Lists_NameTheirElements()
    {
        Assert.All(PresetNames.All.Entries.Values, e =>
        {
            var isList = PresetContract.TypeInfo(Settings[e.Path].PropertyType).Kind == JsonTypeInfoKind.Enumerable;
            Assert.True(isList == e.One is not null, $"{e.Path} : {(isList ? "liste sans « Pluriel | Singulier »" : "singulier de trop")}");
            Assert.True((e.Changes is null) == (e.Change is null), e.Path);
        });
    }

    [Fact]
    public void Parts_KeepTheirNameInOnePlace() =>
        Assert.All(PresetParts.All, p => Assert.True(PresetNames.Find(p.Id) is null || p.Id is "commands" or "linux.printers" or "linux.shares", p.Id));

    [Theory]
    [InlineData("unattend.timeZone", "Fuseau horaire")]
    [InlineData("unattend.localAccounts", "Comptes")]
    [InlineData("unattend.localAccounts[1]", "Compte")]
    [InlineData("unattend.localAccounts[1].password", "Mot de passe")]
    [InlineData("linux.install.commandsAfter[1]", "Commande 2 à la fin")]
    [InlineData("output.splitSizeMb", "Taille d'un fichier")]
    [InlineData("unattend.nimporte", "unattend.nimporte")]
    public void Of_FollowsThePath(string path, string name) => Assert.Equal(name, PresetNames.Of(path));

    [Fact]
    public void Of_NamesEveryPartOfAFlagValue()
    {
        Assert.Equal("Installation, WinRE", PresetNames.Of(ImageTargets.Install | ImageTargets.WinRE));
        Assert.Equal("Toutes", PresetNames.Of(ImageTargets.All));
        Assert.Null(PresetNames.Of(DayOfWeek.Monday));
    }

    [Fact]
    public void InPageOrder_FollowsThePagesAndKeepsTheListsWhole()
    {
        string[] paths = ["unattend.fragments[0]", "unattend.localAccounts[1].name", "unattend.timeZone", "unattend.localAccounts[0]", "unattend.enabled", "unattend.inconnu"];
        Assert.Equal(["unattend.enabled", "unattend.timeZone", "unattend.localAccounts[1].name", "unattend.localAccounts[0]", "unattend.fragments[0]", "unattend.inconnu"], PresetNames.InPageOrder(paths, p => p));
    }

    private static Type ValueType(JsonPropertyInfo property)
    {
        var info = PresetContract.TypeInfo(property.PropertyType);
        var type = info.Kind == JsonTypeInfoKind.Enumerable ? info.ElementType! : property.PropertyType;
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    private static IEnumerable<(string Path, JsonPropertyInfo Property)> Walk(JsonTypeInfo type, string path)
    {
        foreach (var property in PresetTree.Properties(type))
        {
            var child = PresetPath.Property(path, property.Name);
            var info = PresetContract.TypeInfo(property.PropertyType);
            var isObject = info.Kind == JsonTypeInfoKind.Object && property.PropertyType != typeof(SecretValue);
            if (!isObject || PresetContract.AcceptsNull(property))
            {
                yield return (child, property);
            }

            var inner = isObject ? Walk(info, child)
                : info.ElementType is { } element && PresetContract.TypeInfo(element) is { Kind: JsonTypeInfoKind.Object } elementInfo ? Walk(elementInfo, child + "[]")
                : [];
            foreach (var found in inner)
            {
                yield return found;
            }
        }
    }

    /// <summary>Noms propres écrits en minuscules.</summary>
    [GeneratedRegex("^(winget|sudo|iPXE|systemd|dconf)\\b", RegexOptions.CultureInvariant)]
    private static partial Regex Lowercase();

    [GeneratedRegex("^[A-Z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex Acronym();

    [GeneratedRegex(@"\b(?!(iPXE|autounattend|initramfs|proxyDHCP)\b)[a-z]+[A-Z]\w*", RegexOptions.CultureInvariant)]
    private static partial Regex CamelCase();

    [GeneratedRegex(@"[^\p{L}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();
}
