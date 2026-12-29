namespace Ntlike.Core.Registry;

/// <summary>
/// Écriture native dans des ruches chargées sous HKLM (ruches hors ligne montées par <c>reg load</c>).
/// Implémentation Windows : <c>Ntlike.Platform.Windows.Registry.NativeRegistryEditor</c> (privilèges de sauvegarde et de
/// restauration, <c>REG_OPTION_BACKUP_RESTORE</c>). <see cref="InMemoryRegistryEditor"/> sert aux tests et à la simulation.
/// Les clés sont complètes (<c>HKLM\NTLIKE_SOFTWARE\…</c>) et ne contiennent plus <see cref="OfflineHives.ControlSetToken"/>.
/// </summary>
public interface IRegistryEditor
{
    /// <summary>Vrai si l'éditeur peut être utilisé sur ce système.</summary>
    bool IsAvailable { get; }

    /// <summary>Vrai si la clé existe.</summary>
    bool KeyExists(string key);

    /// <summary>Lit une valeur DWORD ; null si la clé ou la valeur est absente.</summary>
    uint? ReadDword(string key, string name);

    /// <summary>Lit une valeur texte (REG_SZ, REG_EXPAND_SZ non développée) ; null si absente.</summary>
    string? ReadString(string key, string name);

    /// <summary>Lit les éléments d'une liste (REG_MULTI_SZ), ou une valeur texte seule ; vide si elle est absente. Membre facultatif.</summary>
    IReadOnlyList<string> ReadStrings(string key, string name) => ReadString(key, name) is { } text ? [text] : [];

    /// <summary>
    /// Applique les opérations dans l'ordre (supprimer une clé ou une valeur absente n'est pas une erreur ; une opération
    /// <see cref="RegistryOperation.OnlyIfKeyExists"/> dont la clé est absente est ignorée).
    /// Retourne les avertissements (ex. vérification échouée) ; lève une exception en cas d'échec d'écriture.
    /// </summary>
    IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify);

    /// <summary>
    /// Noms des sous-clés directes d'une clé (vide si la clé est absente). Membre facultatif : l'implémentation par défaut
    /// lève <see cref="NotSupportedException"/>.
    /// </summary>
    IReadOnlyList<string> GetSubKeyNames(string key) =>
        throw new NotSupportedException($"Cet éditeur de registre ({GetType().Name}) ne sait pas énumérer les sous-clés.");

    /// <summary>Noms des valeurs d'une clé (vide si la clé est absente). Membre facultatif, comme <see cref="GetSubKeyNames"/>.</summary>
    IReadOnlyList<string> GetValueNames(string key) =>
        throw new NotSupportedException($"Cet éditeur de registre ({GetType().Name}) ne sait pas énumérer les valeurs.");

    /// <summary>
    /// Rend supprimables les paquets CBS de la ruche SOFTWARE montée (<c>Visibility</c> = 1, sous-clés <c>Owners</c>
    /// supprimées) : voir <see cref="CbsPackages.Unhide"/>, utilisé par défaut avec <see cref="GetSubKeyNames"/>.
    /// </summary>
    /// <param name="softwareMountKey">Racine de la ruche (<c>HKLM\NTLIKE_SOFTWARE</c>).</param>
    /// <param name="cancellationToken">Vérifié entre deux paquets.</param>
    CbsUnhideResult UnhidePackages(string softwareMountKey, CancellationToken cancellationToken = default) =>
        CbsPackages.Unhide(this, softwareMountKey, cancellationToken);
}

/// <summary>Résolution du jeton <see cref="OfflineHives.ControlSetToken"/> commune à l'exécuteur et aux tests.</summary>
public static class ControlSetResolver
{
    /// <summary>
    /// Copie des opérations où <c>{ControlSet}</c> est remplacé par <c>ControlSet00N</c> (N lu par <paramref name="readCurrent"/>
    /// dans la clé <c>Select</c> de la même ruche ; 1 si absent).
    /// </summary>
    public static IReadOnlyList<RegistryOperation> Resolve(IEnumerable<RegistryOperation> operations, Func<string, uint?> readCurrent)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(readCurrent);
        var cache = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var result = new List<RegistryOperation>();
        foreach (var operation in operations)
        {
            var selectKey = OfflineHives.SelectKeyFor(operation.Key);
            if (selectKey is null)
            {
                result.Add(operation);
                continue;
            }

            if (!cache.TryGetValue(selectKey, out var current))
            {
                current = readCurrent(selectKey) is { } value and > 0 ? value : 1u;
                cache[selectKey] = current;
            }

            result.Add(operation.CopyWithKey(OfflineHives.ResolveControlSet(operation.Key, current)));
        }

        return result;
    }
}

/// <summary>Registre en mémoire (tests, simulation). Clés et noms insensibles à la casse.</summary>
public sealed class InMemoryRegistryEditor : IRegistryEditor
{
    private readonly Dictionary<string, Dictionary<string, (RegistryValueType Type, string? Data)>> _keys =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsAvailable => true;

    /// <summary>Clés existantes.</summary>
    public IReadOnlyCollection<string> Keys => _keys.Keys;

    /// <summary>Opérations appliquées, dans l'ordre.</summary>
    public List<RegistryOperation> Applied { get; } = new();

    public void Set(string key, string? name, RegistryValueType type, string? data)
    {
        EnsureKey(key)[name ?? string.Empty] = (type, data);
    }

    public bool TryGet(string key, string? name, out RegistryValueType type, out string? data)
    {
        if (_keys.TryGetValue(Normalize(key), out var values) && values.TryGetValue(name ?? string.Empty, out var value))
        {
            (type, data) = value;
            return true;
        }

        type = RegistryValueType.None;
        data = null;
        return false;
    }

    /// <inheritdoc />
    /// <remarks>Une clé dont une sous-clé existe existe elle-même, comme dans le registre de Windows.</remarks>
    public bool KeyExists(string key)
    {
        var normalized = Normalize(key);
        return _keys.ContainsKey(normalized) || _keys.Keys.Any(k => k.StartsWith(normalized + "\\", StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetSubKeyNames(string key)
    {
        var prefix = Normalize(key) + "\\";
        return _keys.Keys
            .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[prefix.Length..].Split('\\')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetValueNames(string key) => _keys.TryGetValue(Normalize(key), out var values) ? [.. values.Keys] : [];

    public uint? ReadDword(string key, string name) =>
        TryGet(key, name, out var type, out var data) && type == RegistryValueType.DWord && data is not null
            ? ParseDword(data)
            : null;

    public string? ReadString(string key, string name) =>
        TryGet(key, name, out var type, out var data) && type is RegistryValueType.String or RegistryValueType.ExpandString ? data : null;

    /// <inheritdoc />
    public IReadOnlyList<string> ReadStrings(string key, string name) =>
        TryGet(key, name, out var type, out var data) && type is RegistryValueType.MultiString or RegistryValueType.String or RegistryValueType.ExpandString ? RegistryValueEncoder.SplitMultiString(data) : [];

    public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify)
    {
        ArgumentNullException.ThrowIfNull(operations);
        foreach (var operation in operations)
        {
            if (operation.Key.Contains(OfflineHives.ControlSetToken, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Jeton {OfflineHives.ControlSetToken} non résolu : {operation.Key}");
            }

            if (operation.OnlyIfKeyExists && !KeyExists(operation.Key))
            {
                continue;
            }

            Applied.Add(operation);
            switch (operation.Kind)
            {
                case RegistryOperationKind.SetValue:
                    Set(operation.Key, operation.Name, operation.Type, operation.Data);
                    break;
                case RegistryOperationKind.CreateKey:
                    EnsureKey(operation.Key);
                    break;
                case RegistryOperationKind.DeleteValue:
                    if (_keys.TryGetValue(Normalize(operation.Key), out var values))
                    {
                        values.Remove(operation.Name ?? string.Empty);
                    }

                    break;
                case RegistryOperationKind.DeleteKey:
                    var prefix = Normalize(operation.Key);
                    foreach (var key in _keys.Keys.Where(k => k.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                                                              || k.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
                    {
                        _keys.Remove(key);
                    }

                    break;
            }
        }

        return [];
    }

    private Dictionary<string, (RegistryValueType, string?)> EnsureKey(string key)
    {
        var normalized = Normalize(key);
        if (!_keys.TryGetValue(normalized, out var values))
        {
            values = new Dictionary<string, (RegistryValueType, string?)>(StringComparer.OrdinalIgnoreCase);
            _keys[normalized] = values;
        }

        return values;
    }

    /// <summary>Clé sans séparateur final ; <c>/</c> est un caractère du nom, comme dans le registre de Windows.</summary>
    private static string Normalize(string key) => key.TrimEnd('\\');

    private static uint? ParseDword(string data)
    {
        var text = data.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(text[2..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex) ? hex : null;
        }

        return uint.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
