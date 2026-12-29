using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ntlike.Core.Presets;

/// <summary>Système des images auxquelles un preset s'applique.</summary>
public enum PresetSystem
{
    Windows,

    Linux,
}

/// <summary>Sections d'un preset propres à un système ; les autres sont communes.</summary>
internal static class PresetSections
{
    private static readonly string[] Windows =
    [
        "components", "features", "languages", "updates", "drivers", "registry", "services", "settings", "additions",
        "unattend", "domain", "postSetup", "secureBoot", "bootImage", "media", "output",
    ];

    private static readonly string[] Linux = ["linux"];

    private static readonly Lazy<JsonObject> Defaults = new(() =>
        JsonSerializer.SerializeToNode(new Preset(), PresetSerializer.WriteOptions)!.AsObject());

    /// <summary>Sections que ce système n'emploie pas.</summary>
    public static IReadOnlyList<string> Unused(PresetSystem system) => system == PresetSystem.Linux ? Windows : Linux;

    /// <summary>
    /// Retire du document les sections de l'autre système restées à leurs valeurs par défaut, et <c>system</c> pour Windows : un
    /// preset Windows s'écrit comme avant l'arrivée de Linux. Une section remplie est gardée.
    /// </summary>
    public static void RemoveUnused(JsonObject document, PresetSystem system)
    {
        foreach (var section in Unused(system))
        {
            if (JsonNode.DeepEquals(document[section], Defaults.Value[section]))
            {
                document.Remove(section);
            }
        }

        if (system == PresetSystem.Windows)
        {
            document.Remove("system");
        }
    }

    /// <summary>Sections de l'autre système qui portent des réglages, sans effet sur ce preset.</summary>
    public static IEnumerable<string> FilledButUnused(Preset preset)
    {
        var document = JsonSerializer.SerializeToNode(preset, PresetSerializer.WriteOptions)!.AsObject();
        var unused = Unused(preset.System).Where(section => !JsonNode.DeepEquals(document[section], Defaults.Value[section])).ToList();
        if (preset is { System: PresetSystem.Linux, PostSetup.Report.Enabled: true } && document["postSetup"] is JsonObject postSetup)
        {
            // Le rapport des ordinateurs vaut aussi pour Linux : il ne fait pas du reste de la section un réglage oublié.
            postSetup["report"] = Defaults.Value["postSetup"]!["report"]!.DeepClone();
            if (JsonNode.DeepEquals(postSetup, Defaults.Value["postSetup"]))
            {
                unused.Remove("postSetup");
            }
        }

        if (preset is { System: PresetSystem.Linux, Deployment: { } deployment })
        {
            // Communes à l'écran et dans le fichier, mais le plan d'une image Linux n'en fait rien.
            if (deployment.Wds is { Enabled: true })
            {
                unused.Add("deployment.wds");
            }

            if (deployment.Network is { Enabled: true })
            {
                unused.Add("deployment.network");
            }
        }

        return unused;
    }
}
