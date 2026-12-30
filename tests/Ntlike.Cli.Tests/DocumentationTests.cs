using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Cli.Commands.AnswerFiles;
using Ntlike.Cli.Commands.Build;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Commands.Download;
using Ntlike.Cli.Commands.Drivers;
using Ntlike.Cli.Commands.Host;
using Ntlike.Cli.Commands.Image;
using Ntlike.Cli.Commands.Languages;
using Ntlike.Cli.Commands.Linux;
using Ntlike.Cli.Commands.Online;
using Ntlike.Cli.Commands.Mcp;
using Ntlike.Cli.Commands.Presets;
using Ntlike.Cli.Commands.Report;
using Ntlike.Cli.Commands.Secret;
using Ntlike.Cli.Commands.SecureBoot;
using Ntlike.Cli.Reports;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Serialization;

namespace Ntlike.Cli.Tests;

/// <summary>
/// Contrôle docs/cli.md : chaque commande, option, propriété JSON et code de sortie y figure, et rien de ce qui y est écrit
/// ne désigne une commande ou une option inexistante.
/// </summary>
public partial class DocumentationTests
{
    private const string CommonOptions = "Preset, source et espace de travail";
    private const string FogOptions = "Connexion au serveur FOG";
    private const string LinuxOptions = "Choix du système Linux";

    private static readonly string Document = ReadDocument("cli.md");

    private static readonly IReadOnlyList<Section> Sections = ReadSections(Document);

    /// <summary>Types écrits par <c>--json</c>, et commandes dont la section décrit leurs propriétés.</summary>
    private static readonly Dictionary<Type, string> JsonTypes = new()
    {
        [typeof(PlanJson)] = "plan",
        [typeof(PlanStepJson)] = "plan",
        [typeof(PlanActionJson)] = "plan",
        [typeof(ValidationJson)] = "validate",
        [typeof(IssueJson)] = "validate",
        [typeof(IssueCounts)] = "validate",
        [typeof(SourceInfoJson)] = "info",
        [typeof(AnswerCheckJson)] = "answer validate",
        [typeof(AnswerProblemJson)] = "answer validate",
        [typeof(EditionJson)] = "info",
        [typeof(LinuxImageJson)] = "info",
        [typeof(LanguageJson)] = "languages list",
        [typeof(FeatureOnDemandJson)] = "languages features",
        [typeof(ImageLanguageJson)] = "languages image",
        [typeof(LanguageSourceJson)] = "languages sources",
        [typeof(LanguageMediaJson)] = "languages media",
        [typeof(LanguageGetJson)] = "languages get",
        [typeof(LinuxVariantJson)] = "info",
        [typeof(LinuxLayerJson)] = "info",
        [typeof(LinuxDiskJson)] = "info",
        [typeof(PackageSearchJson)] = "image search",
        [typeof(PackageJson)] = "image search",
        [typeof(MountedImageJson)] = "image mounted",
        [typeof(SecretCheckJson)] = "secret check",
        [typeof(SecretJson)] = "secret check",
        [typeof(ToolsJson)] = "tools",
        [typeof(LinuxStatusJson)] = "linux status",
        [typeof(LinuxSettingsJson)] = "linux set",
        [typeof(LinuxCleanJson)] = "linux clean",
        [typeof(DismToolJson)] = "tools",
        [typeof(AdkJson)] = "tools",
        [typeof(CatalogItemJson)] = "catalog list, catalog show",
        [typeof(BootAuditJson)] = "secureboot check",
        [typeof(BootAuditJson.Line)] = "secureboot check",
        [typeof(PresetTemplateJson)] = "preset templates",
        [typeof(PresetSummaryJson)] = "preset show",
        [typeof(PresetImportJson)] = "preset import",
        [typeof(PresetImportSourceJson)] = "preset import",
        [typeof(NotImportedJson)] = "preset import",
        [typeof(PresetMergeJson)] = "preset merge",
        [typeof(PresetConflictJson)] = "preset merge",
        [typeof(PresetDifferenceJson)] = "preset diff",
        [typeof(PresetVersionJson)] = "preset history",
        [typeof(AssistantAccessJson)] = "mcp list",
        [typeof(PresetExportJson)] = "preset export",
        [typeof(AnonymizedSettingJson)] = "preset export",
        [typeof(PresetSummarySection)] = "preset show",
        [typeof(PresetSummaryGroup)] = "preset show",
        [typeof(PresetSecretJson)] = "preset show",
        [typeof(FogConnectionJson)] = "fog test",
        [typeof(FogImageJson)] = "fog images",
        [typeof(FogHostJson)] = "fog hosts list",
        [typeof(FogHostImportJson)] = "fog hosts import",
        [typeof(FogHostSyncJson)] = "fog hosts sync",
        [typeof(FogHostDifferenceJson)] = "fog hosts sync",
        [typeof(FogPluginJson)] = "fog plugin",
        [typeof(FogStatusJson)] = "fog status",
        [typeof(FogServiceJson)] = "fog status",
        [typeof(FogNodeJson)] = "fog status",
        [typeof(FogPublishJson)] = "fog publish",
        [typeof(FogPublishItemJson)] = "fog publish",
        [typeof(FogGroupJson)] = "fog groups",
        [typeof(FogSnapinJson)] = "fog snapins",
        [typeof(ComputerJson)] = "fog report list",
        [typeof(FogMenuEntryJson)] = "fog menu list",
        [typeof(FogRegistrationJson)] = "fog registration list",
        [typeof(FogScheduledTaskJson)] = "fog task scheduled",
        [typeof(FogMulticastSessionJson)] = "fog task multicast",
        [typeof(FogTaskHistoryJson)] = "fog task history",
        [typeof(PxeTestJson)] = "pxe test",
        [typeof(PxeCheckJson)] = "pxe test",
        [typeof(PxeOfferJson)] = "pxe test",
        [typeof(ImageItemJson)] = "image inventory",
        [typeof(DependenciesJson)] = "image dependencies",
        [typeof(DependencyJson)] = "image dependencies",
        [typeof(BrokenDependencyJson)] = "image dependencies",
        [typeof(Ntlike.Cli.Commands.Compose.CompositionJson)] = "compose list",
        [typeof(Ntlike.Cli.Commands.Compose.ComposeOutcomeJson)] = "compose build",
        [typeof(DownloadVersionJson)] = "download list",
        [typeof(DownloadImageJson)] = "download list",
        [typeof(DownloadFamilyJson)] = "download list",
        [typeof(LinuxVersionJson)] = "download list",
        [typeof(LinuxFileJson)] = "download list",
        [typeof(DownloadResultJson)] = "download get",
        [typeof(FogTaskJson)] = "fog task list",
        [typeof(UpdateListJson)] = "updates list",
        [typeof(UpdateSearchJson)] = "updates search",
        [typeof(UpdateGetJson)] = "updates get",
        [typeof(UpdateCacheJson)] = "updates cache",
        [typeof(DriverPackSearchJson)] = "drivers packs search",
        [typeof(DriverPackJson)] = "drivers packs search",
        [typeof(DriverCatalogJson)] = "drivers packs search",
        [typeof(DriverPackGetJson)] = "drivers packs get",
        [typeof(CoverageModelJson)] = "drivers coverage",
        [typeof(CoverageImageJson)] = "drivers coverage",
        [typeof(CoverageDeviceJson)] = "drivers coverage",
        [typeof(CoverageDriverJson)] = "drivers coverage",
        [typeof(DriverExportJson)] = "drivers export",
        [typeof(DriverExportItemJson)] = "drivers export",
        [typeof(DriverSignatureJson)] = "drivers signature",
        [typeof(ShelvedPackJson)] = "drivers packs list",
        [typeof(FogFleetModelJson)] = "fog models",
        [typeof(BuildJson)] = "report list",
        [typeof(Ntlike.Cli.Commands.Queue.QueueItemJson)] = "queue list",
        [typeof(Ntlike.Cli.Commands.Trials.TrialJson)] = "trial list",
        [typeof(UpdateJson)] = "updates list",
        [typeof(HostInfoJson)] = "host info",
        [typeof(InstalledComparison)] = "host check",
        [typeof(ComparedComputer)] = "host check",
        [typeof(InstalledDifference)] = "host check",
        [typeof(KeepState)] = "host keep",
        [typeof(RepairResult)] = "host repair",
        [typeof(UpgradeCheck)] = "host upgrade",
        [typeof(UpgradeFinding)] = "host upgrade",
        [typeof(UpgradeResult)] = "host upgrade",
        [typeof(AvailableUpdate)] = "host updates",
        [typeof(UpdateHistoryEntry)] = "host updates",
        [typeof(WdsStatusJson)] = "wds status",
        [typeof(WdsBootProgramJson)] = "wds status",
        [typeof(WdsInstallImageJson)] = "wds status",
        [typeof(WdsBootImageJson)] = "wds status",
    };

    public static TheoryData<string> Commands => [.. CommandModel.Leaves.Select(c => c.Path)];

    public static TheoryData<string> JsonTypeNames => [.. JsonTypes.Keys.Select(t => t.Name)];

    [Theory]
    [MemberData(nameof(Commands))]
    public void Command_IsListedAndHasASectionWithExamples(string path)
    {
        var section = CommandSection(path);

        Assert.Contains("```powershell", section.Text);
        Assert.Contains($"ntlike {path}", section.Text);
        Assert.Contains($"| [`{path}`](#{Slug($"ntlike {path}")}) | ", Find("Liste des commandes").Text);
    }

    [Fact]
    public void Sections_OnlyDescribeExistingCommands() => Assert.Equal(
        CommandModel.Leaves.Select(c => $"`ntlike {c.Path}`").Order(StringComparer.Ordinal),
        Sections.Where(s => s.Title.StartsWith("`ntlike ", StringComparison.Ordinal)).Select(s => s.Title).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Commands))]
    public void Options_AreAllDescribed(string path)
    {
        var command = CommandModel.Leaves.Single(c => c.Path == path);
        var described = DescribedOptions(CommandSection(path).Text).Select(o => o.Long).ToHashSet(StringComparer.Ordinal);
        foreach (var (title, marker) in new[] { (CommonOptions, "preset-dir"), (FogOptions, "token-env"), (LinuxOptions, "linux-host") })
        {
            if (command.Options.Any(o => o.Long == marker))
            {
                // La section de la commande, ou l'introduction de son chapitre, renvoie aux options communes.
                Assert.Contains($"](#{Slug(title)})", CommandSection(path).TextWithIntroduction);
                described.UnionWith(DescribedOptions(Find(title).Text).Select(o => o.Long));
            }
        }

        var missing = command.Options.Select(o => o.Long).Except(described);
        Assert.Empty(missing);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Options_AreDescribedAsDeclared(string path)
    {
        var command = CommandModel.Leaves.Single(c => c.Path == path);

        // Les tableaux d'options d'une commande ne contiennent que ses options, avec leur nom court et leur valeur.
        Assert.All(TableOptions(CommandSection(path).Text), described => AssertDeclared(command.Options, described, path));
    }

    [Fact]
    public void CommonOptions_AreDescribedAsDeclared()
    {
        AssertShared(CommonOptions, CommandModel.Leaves.Single(c => c.Path == "build").Options);
        AssertShared(LinuxOptions, CommandModel.Leaves.Single(c => c.Path == "linux status").Options);
        AssertShared(FogOptions, CommandModel.Leaves.Single(c => c.Path == "fog task show").Options);

        static void AssertShared(string title, IReadOnlyList<OptionModel> options)
        {
            var described = TableOptions(Find(title).Text);
            Assert.NotEmpty(described);
            Assert.All(described, d => AssertDeclared(options, d, title));
        }
    }

    [Fact]
    public void EveryMentionedOption_Exists()
    {
        var known = CommandModel.Leaves.SelectMany(c => c.Options).Select(o => o.Long).ToHashSet(StringComparer.Ordinal);
        known.UnionWith(["help", "version"]);

        // Options du script bash exporté.
        known.UnionWith(["list", "secrets", "map", "work", "preset", "ntlike"]);

        // « ntlike mcp » : commande par défaut du groupe, absente du modèle.
        known.Add("application");

        var mentioned = DescribedOptions(Document).Select(o => o.Long).Distinct().ToList();

        // « --Source » illustre la casse des options.
        Assert.True(mentioned.Count > 50);
        Assert.Equal(["Source"], mentioned.Except(known));
    }

    [Fact]
    public void Examples_AreValidCommandLines()
    {
        var examples = Examples().ToList();

        Assert.True(examples.Count > 60, $"{examples.Count} exemples trouvés.");
        Assert.All(examples, example =>
        {
            var tokens = Tokenize(example);
            Assert.True(tokens[0] == "ntlike", example);
            var arguments = tokens.Skip(1).ToList();
            Assert.Null(ArgumentGuard.FindProblem(arguments));
            AssertValid(arguments, example, complete: true);
        });
    }

    [Fact]
    public void CommandsInTheText_Exist() => Assert.All(
        CodeSpan().Matches(WithoutCodeBlocks(Document)).Select(m => m.Groups["code"].Value).Where(c => c.StartsWith("ntlike ", StringComparison.Ordinal)),
        span => AssertValid(Tokenize(span).Skip(1).ToList(), span, complete: false));

    [Fact]
    public void JsonTypes_AreAllChecked() => Assert.Empty(
        typeof(AppInfo).Assembly.GetTypes().Where(t => t.Name.EndsWith("Json", StringComparison.Ordinal) && !t.IsAbstract).Except(JsonTypes.Keys).Select(t => t.Name));

    [Theory]
    [MemberData(nameof(JsonTypeNames))]
    public void JsonProperties_AreDescribed(string typeName)
    {
        var type = JsonTypes.Keys.Single(t => t.Name == typeName);
        var sections = JsonTypes[type].Split(", ").Select(CommandSection).ToList();
        var text = string.Join('\n', sections.Select(s => s.Text));
        var textWithIntroductions = string.Join('\n', sections.Select(s => s.TextWithIntroduction));

        Assert.All(JsonProperties(type), property =>
        {
            Assert.True(MentionsProperty(text, property.Name), $"{typeName} : propriété « {property.Name} » non décrite.");
            var valueType = Nullable.GetUnderlyingType(property.Type) ?? property.Type;
            if (valueType.IsEnum)
            {
                // Valeurs jamais écrites : la nature d'une source est toujours déterminée, une architecture inconnue est absente.
                Assert.All(
                    Enum.GetValues(valueType).Cast<object>().Where(v => v is not (SourceKind.Auto or ImageArchitecture.Unknown)).Select(v => NtlikeJson.Serialize(v).Trim('"')),
                    value => Assert.True(
                        textWithIntroductions.Contains($"`{value}`", StringComparison.Ordinal),
                        $"{typeName}.{property.Name} : valeur « {value} » non décrite."));
            }
        });
    }

    [Fact]
    public void DescribedJsonProperties_Exist()
    {
        foreach (var group in JsonTypes.SelectMany(p => p.Value.Split(", ").Select(command => (Command: command, Type: p.Key))).GroupBy(p => p.Command))
        {
            var known = group.SelectMany(p => JsonProperties(p.Type)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var described = Tables(CommandSection(group.Key).Text)
                .Where(t => t.Header.StartsWith("Propriété", StringComparison.Ordinal))
                .SelectMany(t => t.FirstCells)
                .SelectMany(cell => CodeSpan().Matches(cell).Select(m => m.Groups["code"].Value))
                .Select(name => name[(name.LastIndexOf('.') + 1)..])
                .ToList();

            Assert.All(described, name => Assert.True(known.Contains(name), $"{group.Key} : propriété « {name} » inexistante."));
        }
    }

    /// <summary>Un accent grave non refermé sur sa ligne fausse la mise en forme et la lecture des options.</summary>
    [Fact]
    public void CodeSpans_AreClosedOnTheirLine() => Assert.All(
        WithoutCodeBlocks(Document).Split('\n'),
        line => Assert.True(line.Count(c => c == '`') % 2 == 0, line));

    [Fact]
    public void ExitCodes_AreAllDescribed()
    {
        var section = Find("Codes de sortie");
        var described = Tables(section.Text)[0].FirstCells;
        var declared = typeof(ExitCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (int)f.GetRawConstantValue()!).Order();

        Assert.Equal(declared.Select(c => c.ToString(CultureInfo.InvariantCulture)), described);
    }

    /// <summary>Deux titres identiques : GitHub numérote l'ancre du second et un lien mènerait à la mauvaise section.</summary>
    [Fact]
    public void Headings_HaveUniqueAnchors()
    {
        var duplicates = Sections.GroupBy(s => Slug(s.Title), StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key);

        Assert.Equal(string.Empty, string.Join(", ", duplicates));
    }

    [Fact]
    public void Links_PointToExistingSections()
    {
        var anchors = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            [string.Empty] = Anchors(Document),
            ["presets.md"] = Anchors(ReadDocument("presets.md")),
            ["presets-linux.md"] = Anchors(ReadDocument("presets-linux.md")),
        };
        var links = Link().Matches(Document).Select(m => m.Groups["target"].Value).ToList();

        Assert.True(links.Count > 60);
        Assert.All(links, link =>
        {
            var parts = link.Split('#', 2);
            Assert.True(anchors.TryGetValue(parts[0], out var known), $"Document inconnu : {link}");
            Assert.True(parts.Length == 1 || known.Contains(parts[1]), $"Section introuvable : {link}");
        });
    }

    // --- Lecture du document ---

    /// <summary>Titre et texte d'une section, et introduction du chapitre qui la contient.</summary>
    private sealed record Section(string Title, int Level, string Text, string Introduction)
    {
        public string TextWithIntroduction => Introduction + "\n" + Text;
    }

    private sealed record DocumentTable(string Header, IReadOnlyList<string> FirstCells);

    /// <summary>Option telle que la documentation la présente : nom court annoncé juste avant, valeur entre chevrons.</summary>
    private sealed record DescribedOption(string Long, string? Short, string? Value);

    private static string ReadDocument(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Ntlike.sln")))
            {
                return File.ReadAllText(Path.Combine(directory.FullName, "docs", name)).ReplaceLineEndings("\n");
            }
        }

        throw new InvalidOperationException("Racine du dépôt introuvable.");
    }

    private static List<Section> ReadSections(string document)
    {
        var sections = new List<Section>();
        string? title = null;
        var level = 0;
        var introduction = string.Empty;
        var text = new StringBuilder();
        var inCode = false;
        foreach (var line in document.Split('\n'))
        {
            inCode ^= line.StartsWith("```", StringComparison.Ordinal);
            if (!inCode && Heading().Match(line) is { Success: true } heading)
            {
                Close();
                title = heading.Groups["title"].Value.Trim();
                level = heading.Groups["level"].Value.Length;
                continue;
            }

            text.Append(line).Append('\n');
        }

        Close();
        return sections;

        void Close()
        {
            if (title is not null)
            {
                sections.Add(new Section(title, level, text.ToString(), level > 2 ? introduction : string.Empty));
                introduction = level == 2 ? text.ToString() : introduction;
            }

            text.Clear();
        }
    }

    private static Section Find(string title) => Assert.Single(Sections, s => s.Title == title);

    private static Section CommandSection(string path) => Find($"`ntlike {path}`");

    private static HashSet<string> Anchors(string document) => ReadSections(document).Select(s => Slug(s.Title)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Ancre que GitHub donne à un titre.</summary>
    private static string Slug(string title) =>
        new string(title.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Replace(' ', '-');

    /// <summary>Tableaux d'un texte : premier en-tête et première cellule de chaque ligne.</summary>
    private static List<DocumentTable> Tables(string text)
    {
        var tables = new List<DocumentTable>();
        List<string>? cells = null;
        string? previous = null;
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith('|'))
            {
                cells = null;
            }
            else if (line.StartsWith("|---", StringComparison.Ordinal))
            {
                cells = [];
                tables.Add(new DocumentTable(FirstCell(previous!), cells));
            }
            else
            {
                cells?.Add(FirstCell(line));
            }

            previous = line;
        }

        return tables;

        static string FirstCell(string line) => line.Split('|')[1].Trim();
    }

    /// <summary>Options présentées dans la première colonne des tableaux d'options.</summary>
    private static List<DescribedOption> TableOptions(string text) => Tables(text)
        .Where(t => t.Header is "Option" or "Élément")
        .SelectMany(t => t.FirstCells)
        .SelectMany(DescribedOptions)
        .ToList();

    /// <summary>Options citées entre accents graves (<c>`-o`, `--output &lt;FICHIER&gt;`</c>), hors blocs de code.</summary>
    private static List<DescribedOption> DescribedOptions(string text)
    {
        var options = new List<DescribedOption>();
        string? shortName = null;
        foreach (var code in CodeSpan().Matches(WithoutCodeBlocks(text)).Select(m => m.Groups["code"].Value))
        {
            if (LongOption().Match(code) is { Success: true } option)
            {
                options.Add(new DescribedOption(option.Groups["name"].Value, shortName, option.Groups["value"] is { Success: true } value ? value.Value : null));
            }

            shortName = ShortOption().Match(code) is { Success: true } match ? match.Groups["name"].Value : null;
        }

        return options;
    }

    private static void AssertDeclared(IReadOnlyList<OptionModel> options, DescribedOption described, string where)
    {
        var option = options.SingleOrDefault(o => o.Long == described.Long);
        Assert.True(option is not null, $"{where} : l'option --{described.Long} n'existe pas.");
        Assert.True(option.Short == described.Short, $"{where} : nom court de --{described.Long} : {option.Short ?? "aucun"} attendu, {described.Short ?? "aucun"} trouvé.");
        Assert.True(option.Value == described.Value, $"{where} : valeur de --{described.Long} : {option.Value ?? "aucune"} attendue, {described.Value ?? "aucune"} trouvée.");
    }

    private static string WithoutCodeBlocks(string text) => CodeBlock().Replace(text, string.Empty);

    /// <summary>Appels de <c>ntlike</c> dans les blocs PowerShell, sans les commentaires, redirections et tubes.</summary>
    private static IEnumerable<string> Examples() => CodeBlock().Matches(Document)
        .Where(m => m.Groups["language"].Value == "powershell")
        .SelectMany(m => m.Groups["code"].Value.Split('\n'))
        .Where(line => !line.TrimStart().StartsWith('#') && !line.Contains("[commande]", StringComparison.Ordinal))
        .Select(line => Call().Match(line))
        .Where(m => m.Success)
        .Select(m => m.Value.Trim());

    private static List<string> Tokenize(string commandLine) => Token().Matches(commandLine).Select(m => m.Value.Replace("\"", string.Empty, StringComparison.Ordinal)).ToList();

    /// <summary>Vérifie la commande, ses options et le nombre de ses arguments. Une citation dans le texte peut être incomplète ou abrégée (« … »).</summary>
    private static void AssertValid(List<string> arguments, string example, bool complete)
    {
        // Forme courte, comme le programme la lit.
        arguments = [.. Program.Expand([.. arguments])];
        if (arguments is ["--help" or "--version"])
        {
            return;
        }

        var command = CommandModel.All
            .Where(c => c.Path.Split(' ').SequenceEqual(arguments.Take(c.Path.Split(' ').Length)))
            .MaxBy(c => c.Path.Length);
        Assert.True(command is not null, $"Commande inconnue : {example}");
        Assert.True(!complete || !command.IsBranch, $"Sous-commande manquante : {example}");
        var positional = 0;
        for (var i = command.Path.Split(' ').Length; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is "…" or "--help")
            {
                continue;
            }

            if (!argument.StartsWith('-'))
            {
                positional++;
                continue;
            }

            var option = command.Options.SingleOrDefault(o => argument == "--" + o.Long || argument == "-" + o.Short);
            Assert.True(option is not null, $"Option inconnue {argument} : {example}");
            i += option.Value is null ? 0 : 1;
            Assert.True(i < arguments.Count, $"Valeur manquante : {example}");
        }

        Assert.True(command.TakesManyArguments || positional <= command.Arguments.Count, $"Trop d'arguments : {example}");
    }

    private static List<(string Name, Type Type)> JsonProperties(Type type) => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
        .Select(p => (NtlikeJson.Options.PropertyNamingPolicy!.ConvertName(p.Name), p.PropertyType))
        .ToList();

    private static bool MentionsProperty(string text, string property) =>
        text.Contains($"`{property}`", StringComparison.Ordinal)
        || text.Contains($"[].{property}`", StringComparison.Ordinal)
        || text.Contains($"\"{property}\":", StringComparison.Ordinal);

    [GeneratedRegex(@"^(?<level>#{1,4}) (?<title>.+)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^```(?<language>\w*)\n(?<code>.*?)^```$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"`(?<code>[^`\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"^--(?<name>[A-Za-z][A-Za-z0-9-]*)(?:[ =]<(?<value>[^>]+)>.*|[ =].*)?$")]
    private static partial Regex LongOption();

    [GeneratedRegex(@"^-(?<name>[a-z])$")]
    private static partial Regex ShortOption();

    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"(?<![\w.])ntlike (?:[^|<)""]|""[^""]*"")*")]
    private static partial Regex Call();

    [GeneratedRegex(@"(?:""[^""]*""|\S)+")]
    private static partial Regex Token();
}
