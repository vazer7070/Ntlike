using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Ntlike.Core.Registry;

namespace Ntlike.Platform.Windows.Registry;

/// <summary>
/// Opération prête pour l'API Win32 : sous-clé relative à HKLM, nom de valeur, type natif et octets encodés.
/// Préparation indépendante de l'OS (validée avant toute écriture, testable hors Windows).
/// </summary>
internal sealed class NativeRegistryOperation
{
    private NativeRegistryOperation(RegistryOperation source, string subKey, int nativeType, byte[] data)
    {
        Source = source;
        SubKey = subKey;
        NativeType = nativeType;
        Data = data;
    }

    /// <summary>Opération d'origine.</summary>
    public RegistryOperation Source { get; }

    /// <summary>Nature de l'opération.</summary>
    public RegistryOperationKind Kind => Source.Kind;

    /// <summary>Clé complète d'origine (pour les messages).</summary>
    public string Key => Source.Key;

    /// <summary>Sous-clé relative à HKLM (ex. <c>NTLIKE_SOFTWARE\Policies\Microsoft</c>).</summary>
    public string SubKey { get; }

    /// <summary>Nom de la valeur (null = valeur par défaut).</summary>
    public string? ValueName => Source.Name;

    /// <summary>Type natif <c>REG_*</c> (écriture de valeur uniquement).</summary>
    public int NativeType { get; }

    /// <summary>Octets à écrire (écriture de valeur uniquement).</summary>
    public byte[] Data { get; }

    /// <summary>Libellé de la valeur pour les messages.</summary>
    public string ValueLabel => string.IsNullOrEmpty(ValueName) ? "(par défaut)" : $"« {ValueName} »";

    /// <summary>
    /// Convertit une clé complète (<c>HKLM\…</c> ou <c>HKEY_LOCAL_MACHINE\…</c>) en sous-clé relative à HKLM.
    /// Si <paramref name="requireOfflineMount"/>, seules les ruches chargées sous <c>HKLM\NTLIKE_*</c> sont acceptées
    /// (le registre de l'ordinateur de construction n'est jamais modifié).
    /// </summary>
    /// <exception cref="ArgumentException">Clé vide, hors de HKLM, mal formée ou hors des montages NTLike.</exception>
    public static string ToMachineSubKey(string key, bool requireOfflineMount) =>
        TryGetMachineSubKey(key, requireOfflineMount, out var subKey, out var error) ? subKey : throw new ArgumentException(error, nameof(key));

    /// <summary>Variante sans exception de <see cref="ToMachineSubKey"/> (message d'erreur en français).</summary>
    public static bool TryGetMachineSubKey(string? key, bool requireOfflineMount, [NotNullWhen(true)] out string? subKey, [NotNullWhen(false)] out string? error)
    {
        subKey = null;
        if (string.IsNullOrWhiteSpace(key))
        {
            error = "clé de registre vide.";
            return false;
        }

        var text = key.Trim().TrimEnd('\\');
        string? rest = null;
        foreach (var root in new[] { @"HKLM\", @"HKEY_LOCAL_MACHINE\" })
        {
            if (text.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                rest = text[root.Length..];
                break;
            }
        }

        if (string.IsNullOrEmpty(rest))
        {
            error = $"clé « {key} » refusée : seules les clés de HKEY_LOCAL_MACHINE (ruches chargées) sont prises en charge.";
            return false;
        }

        if (rest.StartsWith('\\') || rest.Contains(@"\\", StringComparison.Ordinal) || rest.Any(char.IsControl))
        {
            error = $"clé « {key} » mal formée (nom de clé vide ou caractère de contrôle).";
            return false;
        }

        if (requireOfflineMount && !rest.StartsWith(OfflineHives.MountPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = $"écriture refusée dans « {key} » : seules les ruches hors ligne chargées sous HKLM\\{OfflineHives.MountPrefix}* peuvent être modifiées.";
            return false;
        }

        subKey = rest;
        error = null;
        return true;
    }

    /// <summary>Valide et encode une opération (clé de montage NTLike, jeton de jeu de contrôle résolu, donnée conforme au type).</summary>
    /// <exception cref="ArgumentException">Opération invalide ou refusée (message en français).</exception>
    public static NativeRegistryOperation Prepare(RegistryOperation operation) =>
        TryPrepare(operation, out var prepared, out var error) ? prepared : throw new ArgumentException(error, nameof(operation));

    /// <summary>Variante sans exception de <see cref="Prepare"/>.</summary>
    public static bool TryPrepare(RegistryOperation? operation, [NotNullWhen(true)] out NativeRegistryOperation? prepared, [NotNullWhen(false)] out string? error)
    {
        prepared = null;
        if (operation is null)
        {
            error = "opération nulle.";
            return false;
        }

        if (RegistryValueEncoder.Validate(operation) is { } invalid)
        {
            error = $"opération invalide ({operation}) : {invalid}";
            return false;
        }

        if (operation.Key.Contains(OfflineHives.ControlSetToken, StringComparison.OrdinalIgnoreCase))
        {
            error = $"jeton {OfflineHives.ControlSetToken} non résolu dans la clé « {operation.Key} ».";
            return false;
        }

        if (!TryGetMachineSubKey(operation.Key, requireOfflineMount: true, out var subKey, out error))
        {
            return false;
        }

        if (operation.Name is { } name && name.Contains('\0'))
        {
            error = $"nom de valeur invalide (caractère nul) dans « {operation.Key} ».";
            return false;
        }

        if (operation.Kind == RegistryOperationKind.DeleteKey && OfflineRegistryTranslator.IsEssentialMountedKey(@"HKLM\" + subKey))
        {
            error = $"suppression de la clé « {operation.Key} » refusée : racine de ruche ou clé essentielle (l'image deviendrait inutilisable).";
            return false;
        }

        prepared = operation.Kind == RegistryOperationKind.SetValue
            ? new NativeRegistryOperation(operation, subKey, RegistryValueEncoder.NativeType(operation.Type), RegistryValueEncoder.Encode(operation.Type, operation.Data))
            : new NativeRegistryOperation(operation, subKey, RegistryValueEncoder.RegNone, []);
        error = null;
        return true;
    }

    /// <summary>Prépare un lot complet ; aucune écriture n'a lieu si une opération est invalide (tous les problèmes sont listés).</summary>
    /// <exception cref="ArgumentException">Au moins une opération invalide.</exception>
    public static IReadOnlyList<NativeRegistryOperation> PrepareAll(IReadOnlyList<RegistryOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        var prepared = new List<NativeRegistryOperation>(operations.Count);
        var problems = new List<string>();
        for (var i = 0; i < operations.Count; i++)
        {
            if (TryPrepare(operations[i], out var operation, out var error))
            {
                prepared.Add(operation);
            }
            else
            {
                problems.Add($"n° {(i + 1).ToString(CultureInfo.InvariantCulture)} : {error}");
            }
        }

        if (problems.Count > 0)
        {
            throw new ArgumentException(
                "Opérations de registre refusées, aucune écriture effectuée :" + Environment.NewLine + string.Join(Environment.NewLine, problems),
                nameof(operations));
        }

        return prepared;
    }

    /// <summary>
    /// Écart entre la valeur écrite et la valeur relue (vérification après écriture) ; null si elles sont identiques.
    /// <paramref name="actualType"/> null = valeur absente.
    /// </summary>
    public string? DescribeMismatch(int? actualType, ReadOnlySpan<byte> actualData)
    {
        if (actualType is null)
        {
            return $"Vérification : valeur {ValueLabel} de « {Key} » absente après écriture.";
        }

        if (actualType.Value != NativeType)
        {
            return $"Vérification : valeur {ValueLabel} de « {Key} » de type {TypeName(actualType.Value)} au lieu de {TypeName(NativeType)}.";
        }

        return actualData.SequenceEqual(Data)
            ? null
            : $"Vérification : valeur {ValueLabel} de « {Key} » relue ({actualData.Length.ToString(CultureInfo.InvariantCulture)} octets) différente de la valeur écrite ({Data.Length.ToString(CultureInfo.InvariantCulture)} octets).";
    }

    /// <summary>Nom d'un type natif pour les messages (ex. <c>REG_DWORD</c>).</summary>
    public static string TypeName(int nativeType) => nativeType switch
    {
        RegistryValueEncoder.RegNone => "REG_NONE",
        RegistryValueEncoder.RegSz => "REG_SZ",
        RegistryValueEncoder.RegExpandSz => "REG_EXPAND_SZ",
        RegistryValueEncoder.RegBinary => "REG_BINARY",
        RegistryValueEncoder.RegDword => "REG_DWORD",
        RegistryValueEncoder.RegMultiSz => "REG_MULTI_SZ",
        RegistryValueEncoder.RegQword => "REG_QWORD",
        _ => nativeType.ToString(CultureInfo.InvariantCulture),
    };
}
