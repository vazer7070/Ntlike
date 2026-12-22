using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Registry;

/// <summary>Choix fait pour un réglage du catalogue.</summary>
public enum TweakChoice
{
    None,

    /// <summary>Appliqué (<c>registry.tweaks</c>).</summary>
    Apply,

    /// <summary>Annulé : les valeurs de Windows sont remises (<c>registry.operations</c>).</summary>
    Revert,
}

/// <summary>
/// Écrit les choix de la page « Réglages » dans le preset. <c>registry.tweaks</c> ne connaît que les réglages appliqués tels quels :
/// l'annulation d'un réglage et ses valeurs personnalisées sont des opérations de <c>registry.operations</c>, appliquées après les
/// réglages et reconnues à l'identifiant qui termine leur commentaire.
/// </summary>
public static class TweakChoices
{
    private const string RevertPrefix = "Annule : ";
    private const string ValuePrefix = "Valeur : ";

    public static bool SameId(string? id, string other) => string.Equals(id?.Trim(), other, StringComparison.OrdinalIgnoreCase);

    public static bool IsApplied(Preset preset, string id) => preset.Registry.Tweaks.Any(t => SameId(t, id));

    public static TweakChoice Get(Preset preset, string id)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(id);
        return IsApplied(preset, id) ? TweakChoice.Apply
            : preset.Registry.Operations.Any(o => IsMarked(o, RevertPrefix, id)) ? TweakChoice.Revert
            : TweakChoice.None;
    }

    /// <summary>Écrit un choix ; faux si le preset l'exprimait déjà.</summary>
    /// <param name="entry">Réglage du catalogue ; null pour un identifiant inconnu, qui ne peut être qu'appliqué ou retiré.</param>
    public static bool Set(Preset preset, string id, TweakEntry? entry, TweakChoice choice)
    {
        if (Get(preset, id) == choice)
        {
            return false;
        }

        var tweaks = preset.Registry.Tweaks;
        var operations = preset.Registry.Operations;
        tweaks.RemoveAll(t => SameId(t, id));
        operations.RemoveAll(o => IsMarked(o, RevertPrefix, id) || (choice != TweakChoice.Apply && IsMarked(o, ValuePrefix, id)));
        if (choice == TweakChoice.Apply)
        {
            tweaks.Add(id);
        }
        else if (choice == TweakChoice.Revert && entry is not null)
        {
            operations.AddRange(entry.GetRevertOperations().Select(o => Mark(o, RevertPrefix, entry)));
        }

        return true;
    }

    /// <summary>Opération du preset qui fixe la valeur écrite par un réglage : la dernière sur cette valeur, d'où qu'elle vienne.</summary>
    public static RegistryOperation? FindValue(Preset preset, RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(operation);
        return preset.Registry.Operations.LastOrDefault(o => o is { Kind: RegistryOperationKind.SetValue } && SameValue(o, operation));
    }

    /// <summary>Change la donnée d'une valeur du réglage ; celle du catalogue (ou null) retire la personnalisation.</summary>
    public static void SetValue(Preset preset, TweakEntry entry, RegistryOperation operation, string? data)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var existing = FindValue(preset, operation);
        if (data is null || data == (operation.Data ?? string.Empty))
        {
            if (existing is not null)
            {
                preset.Registry.Operations.Remove(existing);
            }

            return;
        }

        if (existing is null)
        {
            existing = Mark(operation, ValuePrefix, entry);
            preset.Registry.Operations.Add(existing);
        }

        existing.Type = operation.Type;
        existing.Data = data;
    }

    /// <summary>Copies des opérations d'un réglage, modifiables une par une.</summary>
    public static IReadOnlyList<RegistryOperation> ToOperations(TweakEntry entry, IEnumerable<RegistryOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return operations.Select(o =>
        {
            var copy = OfflineRegistryTranslator.WithKey(o, o.Key);
            copy.Comment ??= entry.Name;
            return copy;
        }).ToList();
    }

    private static bool SameValue(RegistryOperation a, RegistryOperation b) =>
        string.Equals(OfflineRegistryTranslator.NormalizeKey(a.Key) ?? a.Key, OfflineRegistryTranslator.NormalizeKey(b.Key) ?? b.Key, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Name ?? string.Empty, b.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    private static RegistryOperation Mark(RegistryOperation operation, string prefix, TweakEntry entry)
    {
        var copy = OfflineRegistryTranslator.WithKey(operation, operation.Key);
        copy.Comment = $"{prefix}{entry.Name} ({entry.Id})";
        return copy;
    }

    private static bool IsMarked(RegistryOperation? operation, string prefix, string id) =>
        operation?.Comment is { } comment && comment.StartsWith(prefix, StringComparison.Ordinal)
        && comment.EndsWith($"({id})", StringComparison.OrdinalIgnoreCase);
}
