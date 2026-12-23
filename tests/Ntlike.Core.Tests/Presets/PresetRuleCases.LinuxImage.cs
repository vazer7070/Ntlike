using Ntlike.Core.Linux.Images;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règles du choix des systèmes d'une image Linux.</summary>
internal sealed class LinuxImageRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LIMG-101 variante"] = LinuxRuleCase.Of("NTL-LIMG-101", Warning, "image.variants[1]", l => l.Image.Variants.AddRange(["ubuntu-server", "ubuntu-desktop"]), LinuxSamples.UbuntuServer()),
        ["LIMG-102 langue"] = LinuxRuleCase.Of("NTL-LIMG-102", Warning, "image.languages[0]", l => l.Image.Languages.Add("xx"), LinuxSamples.UbuntuDesktop()),
        ["LIMG-103 session live"] = LinuxRuleCase.Of("NTL-LIMG-103", Warning, "image.modifyLive", l => l.Image.ModifyLive = true, LinuxSamples.DebianInstaller()),
        ["LIMG-104 aucun système"] = LinuxRuleCase.Of("NTL-LIMG-104", Warning, "image.variants", l => l.Image.Variants.Add("ubuntu-desktop"), LinuxSamples.UbuntuServer()),
        ["LIMG-105 tout retiré"] = LinuxRuleCase.Of("NTL-LIMG-105", Warning, "image.removeOthers", l => { l.Image.Variants.Add("ubuntu-desktop"); l.Image.RemoveOthers = true; }, LinuxSamples.UbuntuServer()),
        ["LIMG-106 autres langues"] = LinuxRuleCase.Of("NTL-LIMG-106", Warning, "image.languages", l => { l.Image.Languages.Add("fr"); l.Image.RemoveOthers = true; }, WithOtherLanguages()),
        ["LIMG-107 couche de la session live"] = LinuxRuleCase.Of("NTL-LIMG-107", Info, "image.removeOthers", l => { l.Image.Variants.Add("ubuntu-server-minimal"); l.Image.RemoveOthers = true; }, LinuxSamples.UbuntuServer()),
    };

    /// <summary>Comme l'image officielle, qui a une couche pour les langues non livrées.</summary>
    private static LinuxImageInfo WithOtherLanguages()
    {
        var image = LinuxSamples.UbuntuDesktop();
        return image with
        {
            Layers = [.. image.Layers, new LinuxLayer("minimal.no-languages", 0, 4096)],
            Variants = [image.Variants[0] with { Languages = new Dictionary<string, string>(image.Variants[0].Languages) { ["no-languages"] = "minimal.no-languages" } }, image.Variants[1]],
        };
    }
}
