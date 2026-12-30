using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Mcp;

/// <summary>
/// Action d'un outil faite par une commande de <c>ntlike</c>. Seules les options nommées ici existent pour un assistant ; leur type et
/// leur description viennent de la commande.
/// </summary>
internal sealed record CommandAction
{
    private readonly IReadOnlyList<Parameter> _parameters;
    private readonly bool _hasJson;

    private CommandAction(Type command, string name, string path, string origin, string description, IReadOnlyList<string> options)
    {
        (Name, Path, Origin, Description) = (name, path.Split(' '), origin, description);
        var all = Parameters(SettingsOf(command)).ToList();
        _hasJson = all.Exists(p => p.Option == "--json");
        _parameters = [.. all.Where(p => p.Option is null), .. options.Select(o => all.Find(p => p.Option == "--" + o) ?? throw new InvalidOperationException($"« {path} » n'a pas d'option --{o}."))];
    }

    public string Name { get; }

    /// <summary>Nom de la commande.</summary>
    public string[] Path { get; }

    public string Origin { get; }

    public string Description { get; }

    /// <summary>Options toujours données.</summary>
    public string[] Fixed { get; init; } = [];

    /// <summary>L'option <c>--json</c> de la commande demande un état, pas l'action : la sortie reste du texte.</summary>
    public bool IsTextOnly { get; init; }

    /// <summary>Paramètre dont la présence dispense du preset ; <c>*</c> : le preset n'est lu que s'il est donné.</summary>
    public string? PresetUnless { get; init; }

    /// <summary>L'image, le serveur ou l'éditeur est hors de cet ordinateur.</summary>
    public bool IsOpenWorld { get; init; }

    /// <summary>Le preset sert à se connecter : ses vrais secrets sont lus dans son fichier.</summary>
    public bool UsesSecrets { get; init; }

    /// <summary>Sans preset, la commande ne fait rien : celui ouvert dans NTLike sert.</summary>
    public bool IsPresetRequired => _parameters.Any(p => p.IsRequired && p.Tool.Name == "preset");

    /// <summary>Le preset ouvert dans NTLike sert quand l'appel n'en donne pas.</summary>
    public bool UsesOpenPreset(JsonObject call) => (IsPresetRequired || UsesSecrets) && !(PresetUnless is { } other && (other == "*" || call.ContainsKey(other)));

    /// <summary>Paramètres de l'outil.</summary>
    public IEnumerable<ToolParameter> ToolParameters => _parameters.Select(p => p.Tool);

    /// <param name="name">Nom de l'action.</param>
    /// <param name="path">Commande.</param>
    /// <param name="origin">Origine des textes de la réponse.</param>
    /// <param name="description">Ce que fait l'action, en quelques mots.</param>
    /// <param name="options">Options permises, sans tirets.</param>
    public static CommandAction Of<TCommand>(string name, string path, string origin, string description, params string[] options)
        where TCommand : ICommand => new(typeof(TCommand), name, path, origin, description, options);

    /// <summary>La commande a cette option.</summary>
    public static bool HasOption<TCommand>(string option)
        where TCommand : ICommand => Parameters(SettingsOf(typeof(TCommand))).Any(p => p.Option == "--" + option);

    /// <summary>Ligne de commande de cet appel. Une valeur ne peut pas devenir une option.</summary>
    /// <param name="call">Paramètres donnés.</param>
    /// <param name="files">Fichier de chaque preset, par paramètre.</param>
    public List<string> Arguments(JsonObject call, IReadOnlyDictionary<string, string>? files = null)
    {
        var result = new List<string>(Path);
        foreach (var parameter in _parameters)
        {
            // Un preset est déjà trouvé : le fichier donné, ou celui ouvert dans NTLike.
            var value = files?.GetValueOrDefault(parameter.Tool.Name) is { } file ? JsonValue.Create(file) : call[parameter.Tool.Name];
            if (value is null)
            {
                if (parameter.Option is null && parameter.IsRequired)
                {
                    throw new CliException(ExitCodes.InvalidArguments, $"Il manque « {parameter.Tool.Name} ».");
                }

                continue;
            }

            foreach (var text in value is JsonArray list ? list.Select(Text) : [Text(value)])
            {
                var written = parameter.IsPath ? SafeOutput.Expand(text) : text;
                if (parameter.Option is null)
                {
                    result.Add(written.StartsWith('-') ? throw new CliException(ExitCodes.InvalidArguments, $"« {parameter.Tool.Name} » ne commence pas par un tiret.") : written);
                }
                else if (!parameter.IsFlag)
                {
                    result.Add(parameter.Option + "=" + written);
                }
                else if (text == "true")
                {
                    result.Add(parameter.Option);
                }
            }
        }

        result.AddRange(Fixed);
        if (_hasJson && !IsTextOnly)
        {
            result.Add("--json");
        }

        return result;
    }

    /// <summary>Paramètres donnés que cette action ne connaît pas.</summary>
    public void Check(JsonObject call, params string[] others)
    {
        if (call.Select(p => p.Key).Except(_parameters.Select(p => p.Tool.Name)).Except(others).Except(["action", "part", "cursor"]).ToList() is { Count: > 0 } unknown)
        {
            throw new CliException(ExitCodes.InvalidArguments, $"L'action « {Name} » n'a pas de paramètre « {string.Join(" », « ", unknown)} ».", _parameters.Count == 0 ? null : $"Elle a : {string.Join(", ", _parameters.Select(p => p.Tool.Name))}.");
        }
    }

    private static string Text(JsonNode? value) => value switch
    {
        JsonValue text when text.TryGetValue(out string? s) => s,
        JsonValue flag when flag.TryGetValue(out bool b) => b ? "true" : "false",
        null => string.Empty,
        _ => value.ToJsonString(),
    };

    private static Type SettingsOf(Type command)
    {
        for (var type = command; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && Array.Find(type.GetGenericArguments(), a => typeof(CommandSettings).IsAssignableFrom(a)) is { } settings)
            {
                return settings;
            }
        }

        throw new InvalidOperationException($"{command.Name} n'a pas d'options.");
    }

    private static IEnumerable<Parameter> Parameters(Type settings)
    {
        foreach (var property in settings.GetProperties(BindingFlags.Instance | BindingFlags.Public).OrderBy(p => p.GetCustomAttribute<CommandArgumentAttribute>()?.Position ?? int.MaxValue))
        {
            var description = property.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty;
            if (property.GetCustomAttribute<CommandArgumentAttribute>() is { } argument)
            {
                yield return new Parameter(null, argument.IsRequired, new ToolParameter(NameOf(argument.ValueName), Schema(property.PropertyType, description)));
            }
            else if (property.GetCustomAttribute<CommandOptionAttribute>() is { } option)
            {
                var name = option.LongNames[0];
                yield return new Parameter("--" + name, false, new ToolParameter(NameOf(name), Schema(property.PropertyType, description)))
                {
                    // Un chemin se reconnaît au nom de sa valeur : <FICHIER>, <DOSSIER>, <CHEMIN>, <IMAGE>, <ISO>.
                    IsPath = option.ValueName is "FICHIER" or "DOSSIER" or "CHEMIN" or "IMAGE" or "ISO" or "CIBLE",
                    IsFlag = option.ValueName is null,
                };
            }
        }
    }

    private static JsonObject Schema(Type type, string description)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var schema = type == typeof(bool) ? new JsonObject { ["type"] = "boolean" }
            : type == typeof(int) || type == typeof(long) ? new JsonObject { ["type"] = "integer" }
            : type.IsArray ? new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } }
            : new JsonObject { ["type"] = "string" };
        schema["description"] = description;
        return schema;
    }

    /// <summary>« domain-user » donne « domainUser » ; « hôte » donne « hote » : les applications n'acceptent pas les accents.</summary>
    private static string NameOf(string name)
    {
        var plain = string.Concat(name.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        var words = plain.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return words[0].ToLowerInvariant() + string.Concat(words.Skip(1).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    private sealed record Parameter(string? Option, bool IsRequired, ToolParameter Tool)
    {
        public bool IsPath { get; init; } = Option is null;

        public bool IsFlag { get; init; }
    }
}
