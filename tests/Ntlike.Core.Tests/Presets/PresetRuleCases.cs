using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

/// <summary>Règle du validateur : preset qui la déclenche, gravité et propriété signalée.</summary>
internal sealed record RuleCase(string Code, IssueSeverity Severity, Action<Preset> Arrange, string Path, PresetValidationContext? Context = null);

/// <summary>
/// Cas de règles d'un domaine, dans son propre fichier (<c>PresetRuleCases.Xxx.cs</c>). Découverts par réflexion : ils
/// rejoignent ceux de <see cref="PresetValidatorRuleTests"/> (règle, documentation, accord avec les planificateurs).
/// </summary>
internal interface IRuleCaseSource
{
    IReadOnlyDictionary<string, RuleCase> Cases { get; }
}

internal static class RuleCaseSources
{
    /// <summary>Ajoute les cas de tous les domaines ; un nom en double est une erreur.</summary>
    public static Dictionary<string, RuleCase> With(Dictionary<string, RuleCase> cases)
    {
        foreach (var type in typeof(IRuleCaseSource).Assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IRuleCaseSource))))
        {
            foreach (var (name, rule) in ((IRuleCaseSource)Activator.CreateInstance(type)!).Cases)
            {
                cases.Add(name, rule);
            }
        }

        return cases;
    }
}
