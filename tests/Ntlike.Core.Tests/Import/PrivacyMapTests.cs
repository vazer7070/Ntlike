using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Import;

public sealed class PrivacyMapTests
{
    /// <summary>Un texte oublié dans la table est vidé par la copie anonyme, même s'il ne révèle rien : le preset copié ne ferait plus la même chose.</summary>
    [Fact]
    public void EveryText_HasItsKind()
    {
        const string mark = "Zyxwvut";
        var secrets = PresetSecrets.Find(PresetFiller.Full()).Select(s => PrivacyMap.WithoutIndexes(s.Path)).ToHashSet(StringComparer.Ordinal);
        var forgotten = PresetFiller.Paths
            .Where(p => PrivacyMap.Of(p) == PrivacyKind.Unknown && !secrets.Any(s => PresetParts.IsWithin(PrivacyMap.WithoutIndexes(p), s)))
            .Where(p => PresetSerializer.Save(PresetFiller.With(p, text: _ => mark)).Contains(mark, StringComparison.Ordinal))
            .ToList();

        Assert.True(forgotten.Count == 0, "À classer dans PrivacyMap : " + string.Join(", ", forgotten));
    }
}
