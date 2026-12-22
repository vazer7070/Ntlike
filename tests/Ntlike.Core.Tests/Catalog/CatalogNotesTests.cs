using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.Tests.Catalog;

/// <summary>Les remarques des catalogues sont affichées telles quelles par l'interface et la ligne de commande.</summary>
public partial class CatalogNotesTests
{
    private const int MaxLength = 170;

    public static TheoryData<string> Files =>
        [.. EmbeddedCatalog.ListFiles().Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))];

    [Theory]
    [MemberData(nameof(Files))]
    public void Notes_are_short_and_written_for_the_user(string file)
    {
        using var catalog = JsonDocument.Parse(EmbeddedCatalog.ReadText(file));

        Assert.All(NotesOf(catalog.RootElement), notes =>
        {
            Assert.False(string.IsNullOrWhiteSpace(notes));
            Assert.InRange(notes.Length, 1, MaxLength);
            Assert.DoesNotMatch(DevelopmentNote(), notes);
        });
    }

    private static IEnumerable<string> NotesOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray().SelectMany(NotesOf),
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p =>
            p.NameEquals("notes") && p.Value.ValueKind == JsonValueKind.String ? [p.Value.GetString()!] : NotesOf(p.Value)),
        _ => [],
    };

    /// <summary>Renvois aux notes de recherche, noms des projets consultés et doutes de rédaction : leur place est dans <c>source</c>.</summary>
    [GeneratedRegex(
        @"\bRéf\.|\([A-Z][0-9]{2,3}\)|\bTableau [0-9]|VDOT|WDOT|winutil|Winhance|tiny11|privacy\.sexy|à confirmer|non confirmée?|non vérifiée?|non sourcée?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DevelopmentNote();
}
