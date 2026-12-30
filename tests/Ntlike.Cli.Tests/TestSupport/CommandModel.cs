using System.Xml.Linq;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Option d'une commande.</summary>
internal sealed record OptionModel(string Long, string? Short, string? Value, string Description);

/// <summary>Commande ou groupe de commandes, tel que la ligne de commande le déclare.</summary>
internal sealed record CommandInfo(
    string Path,
    bool IsBranch,
    string Description,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<OptionModel> Options,
    IReadOnlyList<IReadOnlyList<string>> Examples)
{
    /// <summary>Le dernier argument en accepte plusieurs (tableau).</summary>
    public bool TakesManyArguments { get; init; }

    public override string ToString() => Path;
}

/// <summary>
/// Toutes les commandes déclarées par <c>Program.Configure</c>, lues dans la description XML que produit Spectre.Console.Cli :
/// une commande ajoutée est ainsi contrôlée (aide, documentation) sans modifier les tests.
/// </summary>
internal static class CommandModel
{
    private static readonly Lazy<IReadOnlyList<CommandInfo>> Commands = new(Read);

    public static IReadOnlyList<CommandInfo> All => Commands.Value;

    public static IEnumerable<CommandInfo> Leaves => All.Where(c => !c.IsBranch);

    private static List<CommandInfo> Read()
    {
        using var host = new CliTestHost { Width = 5000 };
        var result = host.Run("cli", "xmldoc");
        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var commands = new List<CommandInfo>();
        Collect(XDocument.Parse(result.Output.Trim()).Root!, string.Empty, commands);
        Assert.NotEmpty(commands);
        return commands;
    }

    private static void Collect(XElement parent, string prefix, List<CommandInfo> commands)
    {
        // La commande par défaut d'un groupe est aussi déclarée sous son nom.
        foreach (var element in parent.Elements("Command").Where(e => e.Attribute("Name")!.Value != "__default_command"))
        {
            var path = (prefix + " " + element.Attribute("Name")!.Value).Trim();
            var parameters = element.Element("Parameters");
            commands.Add(new CommandInfo(
                path,
                element.Attribute("IsBranch")?.Value == "true",
                Text(element),
                (parameters?.Elements("Argument") ?? []).Select(a => a.Attribute("Name")!.Value).ToList(),
                (parameters?.Elements("Option") ?? []).Select(o => new OptionModel(
                    o.Attribute("Long")!.Value,
                    NullIfEmpty(o.Attribute("Short")?.Value),
                    o.Attribute("Value")?.Value is "NULL" ? null : o.Attribute("Value")?.Value,
                    Text(o))).ToList(),
                SplitExamples(path, (element.Element("Examples")?.Elements("Example") ?? []).Select(e => e.Attribute("commandLine")!.Value).ToList()))
            {
                TakesManyArguments = (parameters?.Elements("Argument") ?? []).Any(a => a.Attribute("Kind")?.Value == "vector"),
            });
            Collect(element, path, commands);
        }
    }

    /// <summary>Les arguments de tous les exemples sont énumérés à la suite : chaque exemple commence par le nom complet de la commande.</summary>
    private static List<IReadOnlyList<string>> SplitExamples(string path, List<string> tokens)
    {
        var start = path.Split(' ');
        var examples = new List<IReadOnlyList<string>>();
        var current = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (current.Count >= start.Length && tokens.Skip(i).Take(start.Length).SequenceEqual(start))
            {
                examples.Add(current);
                current = [];
            }

            current.Add(tokens[i]);
        }

        if (current.Count > 0)
        {
            examples.Add(current);
        }

        return examples;
    }

    private static string Text(XElement element) =>
        string.Join(' ', (element.Element("Description")?.Value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
