using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using static Ntlike.Core.Validation.IssueSeverity;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règle d'un module Linux ; chaque domaine a sa source, dans son fichier (<c>PresetRuleCases.LinuxXxx.cs</c>).</summary>
internal static class LinuxRuleCase
{
    /// <param name="code">Code attendu.</param>
    /// <param name="severity">Gravité.</param>
    /// <param name="path">Propriété signalée, sans « linux. ».</param>
    /// <param name="change">Modification qui déclenche la règle.</param>
    /// <param name="image">Image choisie, si la règle en dépend.</param>
    public static RuleCase Of(string code, IssueSeverity severity, string path, Action<LinuxOptions> change, LinuxImageInfo? image = null) => new(
        code,
        severity,
        preset =>
        {
            preset.System = PresetSystem.Linux;
            change(preset.Linux);
        },
        "linux." + path,
        image is null ? null : new PresetValidationContext { LinuxImage = image });
}

/// <summary>Règles des fichiers.</summary>
internal sealed class LinuxFileRuleCases : IRuleCaseSource
{
    public IReadOnlyDictionary<string, RuleCase> Cases { get; } = new Dictionary<string, RuleCase>
    {
        ["LFIC-101 chemin"] = LinuxRuleCase.Of("NTL-LFIC-101", Error, "files.remove[0]", l => l.Files.Remove.Add("etc/motd")),
    };
}
