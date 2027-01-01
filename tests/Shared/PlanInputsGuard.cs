using System.Reflection;
using Ntlike.Core.Planning;

namespace Ntlike.Tests.Shared;

/// <summary>
/// Membres de <see cref="IPlanInputs"/> qu'une lecture du produit ne transmet pas. Ils ont une valeur par défaut, prévue pour les tests : dans le
/// produit, elle cacherait ce que le disque dit.
/// </summary>
internal static class PlanInputsGuard
{
    /// <summary>Membres oubliés d'un assemblage, <c>Type.Membre</c>.</summary>
    public static IReadOnlyList<string> Missing(Assembly assembly) =>
    [
        .. assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IPlanInputs)) && t != typeof(NoPlanInputs))
            .SelectMany(t => t.GetInterfaceMap(typeof(IPlanInputs)) is var map
                ? map.InterfaceMethods.Zip(map.TargetMethods).Where(m => m.Second.DeclaringType == typeof(IPlanInputs)).Select(m => $"{t.Name}.{m.First.Name}")
                : [])
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>Lectures d'un assemblage.</summary>
    public static IReadOnlyList<string> Types(Assembly assembly) =>
        [.. assembly.GetTypes().Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IPlanInputs))).Select(t => t.Name).Order(StringComparer.Ordinal)];
}
