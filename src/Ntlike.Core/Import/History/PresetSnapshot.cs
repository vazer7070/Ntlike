using System.Text.Json.Nodes;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Import;

/// <summary>
/// État d'un preset en mémoire, sans ses dates : elles changent à l'enregistrement, pas quand l'utilisateur change un réglage.
/// Il contient les secrets du preset, comme lui : il n'est ni écrit ni montré.
/// </summary>
public sealed class PresetSnapshot
{
    private readonly JsonObject _document;

    private PresetSnapshot(JsonObject document, string? text = null)
    {
        _document = document;
        Text = text ?? document.ToJsonString();
    }

    internal string Text { get; }

    public static PresetSnapshot Of(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var document = PresetTree.ToJson(preset);
        document.Remove("createdAt");
        document.Remove("modifiedAt");
        return new PresetSnapshot(document);
    }

    internal static PresetSnapshot Parse(string text) => new(JsonNode.Parse(text)!.AsObject(), text);

    /// <summary>Nouveau preset dans cet état.</summary>
    public Preset ToPreset() => PresetTree.FromJson(_document);

    /// <summary>Mêmes réglages.</summary>
    public bool IsSame(PresetSnapshot other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Text == other.Text;
    }

    /// <summary>Ce qui a changé depuis <paramref name="before"/>.</summary>
    public IReadOnlyList<PresetDifference> ChangesSince(PresetSnapshot before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return PresetComparison.Compare(before._document, _document, includeHeader: true);
    }
}
