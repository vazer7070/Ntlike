using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Cohérence de la documentation utilisateur (<c>docs/presets.md</c>, <c>docs/presets-linux.md</c>) avec le code : codes de problèmes, gravités, jetons,
/// exemples.
/// </summary>
public partial class PresetDocumentationTests
{
    private static readonly Lazy<string> Documentation = new(() =>
        string.Join('\n', new[] { "presets.md", "presets-linux.md" }.Select(name => File.ReadAllText(PresetTestFiles.InRepo("docs", name)))));

    private static readonly Dictionary<IssueSeverity, string> SeverityNames = new()
    {
        [IssueSeverity.Error] = "Erreur",
        [IssueSeverity.Warning] = "Avertissement",
        [IssueSeverity.Info] = "Information",
    };

    /// <summary>Codes des tableaux de la documentation (lignes « | `NTL-…` | gravité | … »), dans l'ordre du document.</summary>
    internal static IReadOnlyList<string> DocumentedCodes() => DocumentedRows().Select(r => r.Code).ToList();

    private static IReadOnlyList<(string Code, string Severity)> DocumentedRows() =>
        Documentation.Value.Split('\n')
            .Select(line => CodeRow().Match(line))
            .Where(m => m.Success)
            .Select(m => (m.Groups["code"].Value, m.Groups["severity"].Value.Trim()))
            .ToList();

    /// <summary>
    /// Codes écrits en dur dans les sources du module (validation et chargement) et dans les contrôles des modules Linux, numérotés
    /// à partir de 100 ; en dessous, ce sont ceux de leur planification.
    /// </summary>
    private static HashSet<string> CodesInSources()
    {
        var presets = Directory.GetFiles(PresetTestFiles.InRepo("src", "Ntlike.Core", "Presets"), "*.cs").SelectMany(Codes);
        var linux = Directory.GetFiles(PresetTestFiles.InRepo("src", "Ntlike.Core", "Linux"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(Codes)
            .Where(code => code[^3] != '0');
        return presets.Concat(linux).ToHashSet(StringComparer.Ordinal);

        static IEnumerable<string> Codes(string file) => CodeLiteral().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value);
    }

    private static IEnumerable<string> LoaderCodes() =>
        typeof(PresetIssueCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Concat(typeof(Ntlike.Core.Import.ImportIssueCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            .Concat(typeof(Ntlike.Core.Conversion.ConversionIssues).GetFields(BindingFlags.Public | BindingFlags.Static))
            .Concat(typeof(Ntlike.Core.SecureBoot.SecureBootIssues).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.Name is not ("BothLoaders" or "Revocation" or "MinimumVersion")))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    [GeneratedRegex(@"^\|\s*`(?<code>NTL-[A-Z]+-\d{3})`\s*\|(?<severity>[^|]*)\|")]
    private static partial Regex CodeRow();

    [GeneratedRegex("\"(NTL-[A-Z]+-\\d{3})\"")]
    private static partial Regex CodeLiteral();

    [GeneratedRegex("```json\\n(?<body>.*?)```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    [GeneratedRegex(@"^#{2,3} (?<title>[^\n]*)\n(?<body>.*?)(?=^#{2,3} |\z)", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Section();

    [GeneratedRegex("`([^`\\n]+)`")]
    private static partial Regex InlineCode();

    /// <summary>Chemins des secrets d'un preset Windows (<c>[]</c> pour un élément de liste), lus dans le contrat JSON.</summary>
    private static List<string> SecretPaths()
    {
        var found = new List<string>();
        Walk(typeof(Preset), string.Empty);
        return found;

        void Walk(Type type, string path)
        {
            if (type == typeof(SecretValue))
            {
                found.Add(path);
                return;
            }

            var info = PresetContract.TypeInfo(type);
            if (info.ElementType is { } element)
            {
                Walk(element, path + "[]");
                return;
            }

            foreach (var property in info.Properties.Where(p => path.Length > 0 || p.Name != "linux"))
            {
                Walk(property.PropertyType, path.Length == 0 ? property.Name : path + "." + property.Name);
            }
        }
    }

    [Fact]
    public void Documentation_ListsEverySecretOfAWindowsPreset()
    {
        var section = Documentation.Value[Documentation.Value.IndexOf("Propriétés qui contiennent un secret :", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("Où se retrouvent les secrets", StringComparison.Ordinal)];
        var documented = InlineCode().Matches(section).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        var paths = SecretPaths();

        Assert.Contains("domain.password", paths);
        Assert.DoesNotContain(paths, p => !documented.Contains(p));
    }

    [Fact]
    public void EverySecretOfAWindowsPreset_HasItsOwnLabel() =>
        Assert.DoesNotContain(SecretPaths(), p => PresetSecrets.Describe(new Preset(), p.Replace("[]", "[0]", StringComparison.Ordinal)).Contains(p.Split('[')[0], StringComparison.Ordinal));

    [Fact]
    public void Documentation_ListsEveryCodeOnce()
    {
        var codes = DocumentedCodes();

        Assert.NotEmpty(codes);
        Assert.Empty(codes.GroupBy(c => c, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void Documentation_CoversEveryCodeOfTheModule()
    {
        var documented = DocumentedCodes().ToHashSet(StringComparer.Ordinal);
        var used = CodesInSources();
        used.UnionWith(LoaderCodes());

        Assert.Empty(used.Except(documented).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Documentation_ListsOnlyCodesThatExist()
    {
        var used = CodesInSources();
        used.UnionWith(LoaderCodes());

        Assert.Empty(DocumentedCodes().Except(used).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Documentation_SeverityColumnUsesKnownWords()
    {
        var allowed = SeverityNames.Values.ToHashSet(StringComparer.Ordinal);

        Assert.All(DocumentedRows(), row => Assert.True(
            row.Severity.Split('/', StringSplitOptions.TrimEntries).All(allowed.Contains),
            $"{row.Code} : gravité « {row.Severity} » inconnue (Erreur, Avertissement, Information)."));
    }

    [Fact]
    public void Documentation_SeverityMatchesTheValidator()
    {
        var documented = DocumentedRows().ToDictionary(r => r.Code, r => r.Severity, StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var (name, rule) in PresetValidatorRuleTests.RuleCases)
        {
            if (!documented.TryGetValue(rule.Code, out var severity))
            {
                problems.Add($"{rule.Code} ({name}) : non documenté.");
            }
            else if (severity != SeverityNames[rule.Severity])
            {
                problems.Add($"{rule.Code} ({name}) : documenté « {severity} », signalé « {SeverityNames[rule.Severity]} ».");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Validator_UsesOneSeverityPerCode()
    {
        var mixed = PresetValidatorRuleTests.RuleCases.Values
            .GroupBy(c => c.Code, StringComparer.Ordinal)
            .Where(g => g.Select(c => c.Severity).Distinct().Count() > 1)
            .Select(g => g.Key);

        Assert.Empty(mixed);
    }

    /// <summary>
    /// Chaque propriété du preset est décrite dans la section de son objet : par son nom, ou par son chemin quand la section
    /// réunit plusieurs objets (<c>drivers.removeDrivers</c>, <c>fog.serverUrl</c>).
    /// </summary>
    [Fact]
    public void Documentation_DescribesEveryProperty()
    {
        var sections = Section().Matches(Documentation.Value.Replace("\r\n", "\n", StringComparison.Ordinal))
            .Select(m => (Title: CodesIn(m.Groups["title"].Value), Name: m.Groups["title"].Value, Cited: CodesIn(m.Value)))
            .ToList();
        var missing = new List<string>();
        foreach (var (root, node) in PresetSchema.GenerateNode()["properties"]!.AsObject().Where(p => p.Key != "linux"))
        {
            var section = sections.FirstOrDefault(s => s.Title.Contains(root));
            var cited = section.Cited ?? sections.Single(s => s.Name == "Sections").Cited;
            if (node!["properties"] is null)
            {
                Check(root, root, byPath: false);
            }
            else
            {
                var byPath = root == "deployment" || section.Title.Count > 1;
                Visit(node, root, byPath);
            }

            void Check(string name, string path, bool byPath)
            {
                if (path.Contains(".targetDisk.", StringComparison.Ordinal))
                {
                    // Règle commune à trois sections, décrite une seule fois.
                    if (!sections.Single(s => s.Name == "Disque cible").Cited.Contains(name))
                    {
                        missing.Add(path);
                    }

                    return;
                }

                var names = byPath ? [path, path[(path.IndexOf('.', StringComparison.Ordinal) + 1)..]] : new[] { path, name };
                if (!names.Any(cited.Contains))
                {
                    missing.Add(path);
                }
            }

            void Visit(JsonNode parent, string path, bool byPath)
            {
                foreach (var (name, child) in parent["properties"]!.AsObject())
                {
                    var childPath = path + "." + name;
                    var secret = child!["properties"]?["storage"] is not null;
                    if (child["properties"] is not null && !secret)
                    {
                        Visit(child, childPath, byPath && root == "deployment");
                        continue;
                    }

                    Check(name, childPath, byPath);
                    if (child["items"]?["properties"] is not null)
                    {
                        Visit(child["items"]!, childPath + "[]", byPath: false);
                    }
                }
            }
        }

        Assert.True(missing.Count == 0, "Propriétés absentes de leur section de docs/presets.md :\n" + string.Join("\n", missing));
    }

    /// <summary>
    /// Chaque propriété de <c>linux</c> est décrite dans la partie de sa section, par son nom ou son chemin (<c>add[].url</c>). Un objet cité
    /// lui-même est décrit en entier : ses propriétés le sont ailleurs (<c>items[].conditions</c>).
    /// </summary>
    [Fact]
    public void Documentation_DescribesEveryLinuxProperty()
    {
        var parts = LinuxPart().Matches(Documentation.Value.Replace("\r\n", "\n", StringComparison.Ordinal))
            .ToDictionary(m => m.Groups["section"].Value, m => CodesIn(m.Groups["body"].Value), StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var (section, node) in PresetSchema.GenerateNode()["properties"]!["linux"]!["properties"]!.AsObject())
        {
            if (!parts.TryGetValue(section, out var cited))
            {
                missing.Add($"linux.{section} (partie absente)");
                continue;
            }

            Visit(node!["items"] ?? node, string.Empty);

            void Visit(JsonNode parent, string prefix)
            {
                foreach (var (name, child) in parent["properties"]!.AsObject())
                {
                    var secret = child!["properties"]?["storage"] is not null;
                    if (child["properties"] is not null && !secret)
                    {
                        if (!cited.Contains(prefix + name))
                        {
                            Visit(child, prefix + name + ".");
                        }

                        continue;
                    }

                    if (!cited.Contains(prefix + name) && !cited.Contains(name))
                    {
                        missing.Add($"linux.{section}.{prefix}{name}");
                    }

                    if (child["items"]?["properties"] is not null)
                    {
                        Visit(child["items"]!, prefix + name + "[].");
                    }
                }
            }
        }

        Assert.True(missing.Count == 0, "Propriétés absentes de leur partie de docs/presets-linux.md :\n" + string.Join("\n", missing));
    }

    [GeneratedRegex(@"^#### `linux\.(?<section>\w+)`[^\n]*\n(?<body>.*?)(?=^#{2,4} |\z)", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex LinuxPart();

    private static HashSet<string> CodesIn(string text) =>
        InlineCode().Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Documentation_DescribesEveryPathToken()
    {
        Assert.All(PresetValidator.KnownTokens, token => Assert.Contains("`{" + token + "}`", Documentation.Value, StringComparison.Ordinal));
    }

    [Fact]
    public void Documentation_JsonExamplesLoadAndValidateWithoutErrors()
    {
        var blocks = JsonBlock().Matches(Documentation.Value.Replace("\r\n", "\n", StringComparison.Ordinal)).Select(m => m.Groups["body"].Value).ToList();
        var context = new PresetValidationContext { IsKnownTweak = PresetSampleTests.CanonicalTweaks.Contains, TargetBuild = 26200 };

        Assert.True(blocks.Count >= 3, "La documentation doit contenir des exemples JSON complets.");
        foreach (var block in blocks)
        {
            var result = PresetSerializer.Load(block, "docs/presets.md");
            Assert.True(result.Issues.Count == 0, "Exemple avec des problèmes de chargement :\n" + block + "\n" + string.Join("\n", result.Issues));
            var errors = PresetValidator.Validate(result.Preset, context).Where(i => i.Severity == IssueSeverity.Error).ToList();
            Assert.True(errors.Count == 0, "Exemple avec des erreurs de validation :\n" + block + "\n" + string.Join("\n", errors));
        }
    }

    [Fact]
    public void Documentation_ReferencesTheSchemaAndTheSamples()
    {
        Assert.Contains("presets.schema.json", Documentation.Value, StringComparison.Ordinal);
        Assert.All(PresetTemplates.List(), template => Assert.Contains(template.FileName, Documentation.Value, StringComparison.Ordinal));
    }
}
