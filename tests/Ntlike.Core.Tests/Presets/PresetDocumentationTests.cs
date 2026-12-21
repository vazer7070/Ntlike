using System.Reflection;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>
/// Cohérence de la documentation utilisateur (<c>docs/presets.md</c>) avec le code : codes de problèmes, gravités, jetons,
/// exemples.
/// </summary>
public partial class PresetDocumentationTests
{
    private static readonly string DocumentationPath = PresetTestFiles.InRepo("docs", "presets.md");

    private static readonly Lazy<string> Documentation = new(() => File.ReadAllText(DocumentationPath));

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

    /// <summary>Codes écrits en dur dans les sources du module (validation et chargement).</summary>
    private static HashSet<string> CodesInSources()
    {
        var directory = PresetTestFiles.InRepo("src", "Ntlike.Core", "Presets");
        var codes = Directory.GetFiles(directory, "*.cs")
            .SelectMany(file => CodeLiteral().Matches(File.ReadAllText(file)).Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        return codes;
    }

    private static IEnumerable<string> LoaderCodes() =>
        typeof(PresetIssueCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    [GeneratedRegex(@"^\|\s*`(?<code>NTL-[A-Z]+-\d{3})`\s*\|(?<severity>[^|]*)\|")]
    private static partial Regex CodeRow();

    [GeneratedRegex("\"(NTL-[A-Z]+-\\d{3})\"")]
    private static partial Regex CodeLiteral();

    [GeneratedRegex("```json\\n(?<body>.*?)```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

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
