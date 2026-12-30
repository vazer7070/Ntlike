using System.Runtime.CompilerServices;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Planning;

namespace Ntlike.Cli.Tests;

/// <summary>Contrôles appliqués à toutes les commandes déclarées : aide, exemples, cohérence des options.</summary>
public class HelpTests
{
    /// <summary>Commandes attendues : une suppression ou un changement de nom involontaire casse les scripts des utilisateurs.</summary>
    private static readonly string[] ExpectedCommands =
    [
        "answer generate",
        "answer validate",
        "build",
        "catalog list",
        "catalog show",
        "compose build",
        "compose check",
        "compose delete",
        "compose list",
        "compose set",
        "compose show",
        "download get",
        "download list",
        "download page",
        "download url",
        "drivers coverage",
        "drivers export",
        "drivers hardware export",
        "drivers hardware import",
        "drivers hardware script",
        "drivers hardware show",
        "drivers packs delete",
        "drivers packs get",
        "drivers packs list",
        "drivers packs prune",
        "drivers packs search",
        "drivers signature",
        "export-script",
        "fog api",
        "fog artifacts",
        "fog capture",
        "fog drivers",
        "fog groups",
        "fog hostname",
        "fog hosts create",
        "fog hosts delete",
        "fog hosts edit",
        "fog hosts import",
        "fog hosts list",
        "fog hosts sync",
        "fog images",
        "fog menu delete",
        "fog menu list",
        "fog menu set",
        "fog models",
        "fog plugin",
        "fog publish",
        "fog registration delete",
        "fog registration list",
        "fog registration set",
        "fog report export",
        "fog report list",
        "fog report request",
        "fog report show",
        "fog snapins",
        "fog ssh-key",
        "fog status",
        "fog task cancel",
        "fog task capture",
        "fog task deploy",
        "fog task history",
        "fog task list",
        "fog task multicast",
        "fog task scheduled",
        "fog task show",
        "fog task start",
        "fog task wait",
        "fog test",
        "host apply",
        "host check",
        "host draft",
        "host info",
        "host keep",
        "host repair",
        "host script",
        "host updates",
        "host upgrade",
        "image cleanup",
        "image convert",
        "image dependencies",
        "image edit",
        "image inventory",
        "image list",
        "image merge",
        "image mount",
        "image mounted",
        "image remount",
        "image search",
        "image unmount",
        "image verify",
        "info",
        "iso create",
        "languages features",
        "languages get",
        "languages image",
        "languages list",
        "languages media",
        "languages sources",
        "linux clean",
        "linux export",
        "linux install",
        "linux remove",
        "linux repair",
        "linux set",
        "linux status",
        "mcp add",
        "mcp list",
        "mcp remove",
        "network-kit generate",
        "plan",
        "preset diff",
        "preset export",
        "preset history",
        "preset import",
        "preset merge",
        "preset new",
        "preset schema",
        "preset show",
        "preset templates",
        "preset upgrade",
        "pxe config",
        "pxe files",
        "pxe linux",
        "pxe test",
        "queue add",
        "queue list",
        "queue remove",
        "queue run",
        "report compare",
        "report delete",
        "report list",
        "report show",
        "secret check",
        "secret protect",
        "secureboot check",
        "secureboot host",
        "secureboot loader",
        "secureboot prepare",
        "software download",
        "tools",
        "trial clean",
        "trial compare",
        "trial delete",
        "trial host",
        "trial list",
        "trial run",
        "trial show",
        "unattend generate",
        "updates cache",
        "updates get",
        "updates list",
        "updates search",
        "usb create",
        "usb list",
        "validate",
        "version",
        "wds scripts",
        "wds status",
    ];

    public static TheoryData<string> CommandPaths => [.. CommandModel.All.Select(c => c.Path)];

    [Fact]
    public void Commands_AreTheDocumentedOnes() =>
        Assert.Equal(ExpectedCommands, CommandModel.Leaves.Select(c => c.Path).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(CommandPaths))]
    public void Help_IsFrenchAndHasExamples(string path)
    {
        using var host = new CliTestHost { Width = 200 };

        var result = host.Run([.. path.Split(' '), "--help"]);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(string.Empty, result.Errors);
        Assert.Contains("DESCRIPTION:", result.Output);
        Assert.Contains("UTILISATION:", result.Output);
        Assert.Contains("EXEMPLES:", result.Output);
        Assert.Contains($"ntlike {path}", result.Output);
        Assert.DoesNotContain("USAGE:", result.Output);
        var command = CommandModel.All.Single(c => c.Path == path);
        Assert.All(command.Options, option => Assert.Contains("--" + option.Long, result.Output));
    }

    /// <summary>Un script exporté lance « ntlike commande preset --workspace dossier », et « --yes » si l'action demande confirmation.</summary>
    [Fact]
    public void HostedActions_NameACommandWithTheArgumentsOfTheScripts()
    {
        var actions = typeof(HostedAction).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(HostedAction)) && !t.IsAbstract)
            .Select(t => (HostedAction)RuntimeHelpers.GetUninitializedObject(t))
            .Where(a => a.Command is not null)
            .ToList();

        Assert.NotEmpty(actions);
        Assert.All(actions, action =>
        {
            var command = Assert.Single(CommandModel.Leaves, c => c.Path == action.Command);
            Assert.Equal("preset", Assert.Single(command.Arguments), ignoreCase: true);
            Assert.Equal(action.AsksConfirmation, command.Options.Any(o => o is { Long: "yes", Value: null }));
            Assert.NotNull(Assert.Single(command.Options, o => o.Long == "workspace").Value);
        });
    }

    [Fact]
    public void Descriptions_AreComplete()
    {
        Assert.All(CommandModel.All, command => Assert.EndsWith(".", command.Description));
        Assert.All(CommandModel.Leaves, command =>
        {
            Assert.NotEmpty(command.Examples);
            Assert.All(command.Options, option => Assert.False(string.IsNullOrWhiteSpace(option.Description), $"{command} --{option.Long}"));
        });
    }

    [Fact]
    public void Examples_OnlyUseExistingOptions() => Assert.All(CommandModel.Leaves, command =>
    {
        Assert.All(command.Examples, example =>
        {
            Assert.Equal(command.Path.Split(' '), example.Take(command.Path.Split(' ').Length));
            var positional = 0;
            for (var i = command.Path.Split(' ').Length; i < example.Count; i++)
            {
                if (!example[i].StartsWith('-'))
                {
                    positional++;
                    continue;
                }

                var option = command.Options.SingleOrDefault(o => example[i] == "--" + o.Long || example[i] == "-" + o.Short);
                Assert.True(option is not null, $"{command} : option inconnue dans un exemple : {example[i]}");
                if (option.Value is not null)
                {
                    i++;
                    Assert.True(i < example.Count, $"{command} : valeur manquante pour --{option.Long}");
                }
            }

            Assert.True(command.TakesManyArguments || positional <= command.Arguments.Count, $"{command} : trop d'arguments dans un exemple.");
        });
    });

    [Fact]
    public void OptionNames_AreConsistentAcrossCommands()
    {
        var options = CommandModel.Leaves.SelectMany(c => c.Options).ToList();

        // Un nom court désigne toujours la même option, et une option a le même nom court partout.
        Assert.All(options.Where(o => o.Short is not null).GroupBy(o => o.Short), group => Assert.Single(group.Select(o => o.Long).Distinct()));
        Assert.All(options.GroupBy(o => o.Long), group => Assert.Single(group.Select(o => o.Short).Distinct()));

        // Une option attend une valeur dans toutes les commandes, ou dans aucune (ArgumentGuard en dépend).
        Assert.All(options.GroupBy(o => o.Long), group => Assert.Single(group.Select(o => o.Value is null).Distinct()));
    }

    [Theory]
    [InlineData("--json", "Sortie JSON")]
    [InlineData("--strict", "code de sortie 3")]
    public void SharedOptions_HaveTheSameMeaning(string option, string text)
    {
        var descriptions = CommandModel.Leaves.SelectMany(c => c.Options.Where(o => "--" + o.Long == option).Select(o => (c.Path, o.Description))).ToList();

        Assert.NotEmpty(descriptions);
        Assert.All(descriptions.Where(d => d.Path != "build"), d => Assert.Contains(text, d.Description));
    }
}
