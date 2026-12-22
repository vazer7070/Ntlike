using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Registry;

/// <summary>État d'un réglage dans l'image montée.</summary>
public enum TweakImageState
{
    /// <summary>Pas d'image, ruche illisible, ou valeurs écrites seulement à l'ouverture de session.</summary>
    Unknown,

    /// <summary>Aucune des valeurs n'existe.</summary>
    Absent,

    /// <summary>Une valeur existe avec une autre donnée.</summary>
    Different,

    /// <summary>Une partie des valeurs est en place.</summary>
    Partial,

    /// <summary>Toutes les valeurs sont en place.</summary>
    Applied,
}

/// <summary>Compare des opérations de registre au contenu de l'image.</summary>
public static class RegistryComparison
{
    /// <summary>L'opération ne changerait rien.</summary>
    public static bool IsInPlace(RegistryOperation operation, OfflineRegistryKey? key)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return operation.Kind switch
        {
            RegistryOperationKind.SetValue => Find(key, operation.Name) is { } value && SameData(operation, value),
            RegistryOperationKind.DeleteValue => Find(key, operation.Name) is null,
            RegistryOperationKind.CreateKey => key is not null,
            RegistryOperationKind.DeleteKey => key is null,
            _ => false,
        };
    }

    /// <summary>État d'un ensemble d'opérations ; <paramref name="read"/> donne les clés lues.</summary>
    public static TweakImageState Compare(IReadOnlyCollection<RegistryOperation> operations, Func<string, OfflineRegistryKey?> read)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(read);
        if (operations.Count == 0)
        {
            return TweakImageState.Unknown;
        }

        var inPlace = 0;
        var different = false;
        foreach (var operation in operations)
        {
            var key = read(operation.Key);
            if (IsInPlace(operation, key))
            {
                inPlace++;
            }
            else
            {
                different |= operation.Kind != RegistryOperationKind.SetValue || Find(key, operation.Name) is not null;
            }
        }

        return inPlace == operations.Count ? TweakImageState.Applied
            : inPlace > 0 ? TweakImageState.Partial
            : different ? TweakImageState.Different
            : TweakImageState.Absent;
    }

    /// <summary>Donnée actuelle de la valeur visée, sur une ligne ; null si l'opération ne porte pas sur une valeur.</summary>
    public static string? Describe(RegistryOperation operation, OfflineRegistryKey? key)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.Kind is RegistryOperationKind.CreateKey or RegistryOperationKind.DeleteKey)
        {
            return key is null ? "clé absente" : "clé présente";
        }

        return Find(key, operation.Name) is not { } value ? "absente"
            : IsSecret(value) ? SecretMasker.Mask
            : RegistryOperationPreview.FormatData(value.Type, value.Data);
    }

    /// <summary>Le nom de la valeur évoque un secret.</summary>
    public static bool IsSecret(OfflineRegistryValue value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return RegistryOperationPreview.LooksSecret(value.Name, value.Type, value.Data);
    }

    /// <summary>Clé où existent les valeurs « en ligne » : les ruches des utilisateurs à venir n'ont pas encore de <c>Software\Classes</c>.</summary>
    public static bool CanCompare(RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return OfflineRegistryTranslator.TranslateKey(operation.Key).Destination == RegistryKeyDestination.OfflineHive;
    }

    private static OfflineRegistryValue? Find(OfflineRegistryKey? key, string? name) =>
        key?.Values.FirstOrDefault(v => string.Equals(v.Name ?? string.Empty, name ?? string.Empty, StringComparison.OrdinalIgnoreCase));

    private static bool SameData(RegistryOperation operation, OfflineRegistryValue value)
    {
        if (operation.Type != value.Type)
        {
            return false;
        }

        try
        {
            return operation.Type switch
            {
                RegistryValueType.DWord => RegFileWriter.ParseDword(operation.Data ?? string.Empty) == RegFileWriter.ParseDword(value.Data),
                RegistryValueType.QWord => RegFileWriter.ParseQword(operation.Data ?? string.Empty) == RegFileWriter.ParseQword(value.Data),
                RegistryValueType.Binary or RegistryValueType.None =>
                    RegFileWriter.ParseBinary(operation.Data ?? string.Empty).SequenceEqual(RegFileWriter.ParseBinary(value.Data)),
                RegistryValueType.MultiString =>
                    RegistryValueEncoder.SplitMultiString(operation.Data ?? string.Empty).SequenceEqual(RegistryValueEncoder.SplitMultiString(value.Data)),
                _ => string.Equals(operation.Data ?? string.Empty, value.Data, StringComparison.Ordinal),
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return string.Equals(operation.Data, value.Data, StringComparison.Ordinal);
        }
    }
}
