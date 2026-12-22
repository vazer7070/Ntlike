namespace Ntlike.Core.Inventory.Hives;

/// <summary>Clé d'une ruche ouverte par <see cref="RegistryHive"/>.</summary>
public sealed class RegistryHiveKey
{
    private const int Link = 0x10;

    private readonly RegistryHive _hive;
    private readonly RegistryHiveKey? _parent;
    private readonly int _depth;

    internal RegistryHiveKey(RegistryHive hive, RegistryHiveKey? parent, uint offset, string name, int flags)
    {
        _hive = hive;
        _parent = parent;
        _depth = parent is null ? 0 : parent._depth + 1;
        Offset = offset;
        Name = name;
        IsLink = (flags & Link) != 0;
    }

    /// <summary>Nom de la clé (celui de la racine est sans signification).</summary>
    public string Name { get; }

    /// <summary>Chemin depuis la racine de la ruche ; vide pour la racine.</summary>
    public string Path => _parent is null ? string.Empty : _parent._parent is null ? Name : _parent.Path + "\\" + Name;

    /// <summary>Lien vers une autre clé (valeur <c>SymbolicLinkValue</c>), jamais suivi.</summary>
    public bool IsLink { get; }

    public DateTimeOffset? LastWritten { get; internal init; }

    /// <summary>Nombre de sous-clés déclaré.</summary>
    public int SubKeyCount { get; internal init; }

    /// <summary>Nombre de valeurs déclaré.</summary>
    public int ValueCount { get; internal init; }

    internal uint Offset { get; }

    internal uint SubKeyList { get; init; }

    internal uint ValueList { get; init; }

    /// <summary>Sous-clés lues au fil du parcours, dans l'ordre du registre.</summary>
    public IEnumerable<RegistryHiveKey> EnumerateSubKeys()
    {
        if (_depth >= RegistryHive.MaxDepth)
        {
            yield break;
        }

        foreach (var (offset, _) in _hive.ReadSubKeyOffsets(this))
        {
            if (_hive.ReadKey(offset, this) is { } key)
            {
                yield return key;
            }
        }
    }

    /// <summary>Sous-clé désignée par un chemin relatif (séparateur <c>\</c>, casse indifférente) ; null si elle n'existe pas.</summary>
    public RegistryHiveKey? OpenSubKey(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var key = this;
        foreach (var name in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (key.FindSubKey(name) is not { } child)
            {
                return null;
            }

            key = child;
        }

        return key;
    }

    /// <summary>Valeurs, dans l'ordre du fichier ; leurs données sont lues à la demande.</summary>
    public IReadOnlyList<RegistryHiveValue> GetValues() => _hive.ReadValues(this);

    /// <summary>Valeur par nom (null ou vide = valeur par défaut) ; null si elle n'existe pas.</summary>
    public RegistryHiveValue? GetValue(string? name)
    {
        var wanted = string.IsNullOrEmpty(name) ? null : name;
        return GetValues().FirstOrDefault(v => string.Equals(v.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Texte d'une valeur <c>REG_SZ</c>, <c>REG_EXPAND_SZ</c> (sans développement) ou <c>REG_LINK</c> ; null sinon.</summary>
    public string? GetString(string? name) => GetValue(name)?.AsString();

    /// <summary>Nombre d'une valeur <c>REG_DWORD</c> ou <c>REG_QWORD</c> ; null sinon.</summary>
    public ulong? GetNumber(string? name) => GetValue(name)?.AsNumber();

    public override string ToString() => Path;

    private RegistryHiveKey? FindSubKey(string name)
    {
        if (_depth >= RegistryHive.MaxDepth)
        {
            return null;
        }

        // L'empreinte dépend de la table de majuscules de Windows : elle n'écarte une clé que pour un nom ASCII.
        uint? wanted = System.Text.Ascii.IsValid(name) ? Hash(name) : null;
        foreach (var (offset, hash) in _hive.ReadSubKeyOffsets(this))
        {
            if (wanted is not null && hash is not null && wanted != hash)
            {
                continue;
            }

            if (_hive.ReadKey(offset, this) is { } key && key.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return null;
    }

    private static uint Hash(string name)
    {
        uint hash = 0;
        foreach (var c in name)
        {
            hash = (hash * 37) + char.ToUpperInvariant(c);
        }

        return hash;
    }
}
