namespace Ntlike.Core.Registry;

public enum RegistryOperationKind
{
    SetValue,
    DeleteValue,
    CreateKey,
    DeleteKey,
}

public enum RegistryValueType
{
    String,
    ExpandString,
    MultiString,
    DWord,
    QWord,
    Binary,
    None,
}

/// <summary>
/// Opération de registre exprimée avec un chemin « en ligne » (comme sur un système démarré) :
/// <c>HKLM\SOFTWARE\...</c>, <c>HKLM\SYSTEM\CurrentControlSet\...</c>, <c>HKCU\...</c> (= profil utilisateur par défaut),
/// <c>HKU\.DEFAULT\...</c>, <c>HKCR\...</c>. Le module Registre la traduit vers les ruches hors ligne chargées.
/// </summary>
public sealed class RegistryOperation
{
    public RegistryOperationKind Kind { get; set; } = RegistryOperationKind.SetValue;

    public string Key { get; set; } = string.Empty;

    /// <summary>Nom de la valeur ; null ou vide = valeur par défaut de la clé.</summary>
    public string? Name { get; set; }

    public RegistryValueType Type { get; set; } = RegistryValueType.DWord;

    /// <summary>
    /// Donnée texte : DWORD/QWORD en décimal ou hexadécimal (<c>0x...</c>), MultiString avec des lignes séparées par <c>\n</c>,
    /// Binary en hexadécimal (<c>01,ff</c> ou <c>01ff</c>).
    /// </summary>
    public string? Data { get; set; }

    public string? Comment { get; set; }

    public static RegistryOperation SetDword(string key, string name, uint value) =>
        new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = RegistryValueType.DWord, Data = value.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    public static RegistryOperation SetString(string key, string? name, string value, RegistryValueType type = RegistryValueType.String) =>
        new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = type, Data = value };

    public static RegistryOperation DeleteValue(string key, string name) =>
        new() { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = name };

    public static RegistryOperation DeleteKey(string key) =>
        new() { Kind = RegistryOperationKind.DeleteKey, Key = key };

    public override string ToString() => Kind switch
    {
        RegistryOperationKind.SetValue => $"{Key}\\{(string.IsNullOrEmpty(Name) ? "(défaut)" : Name)} = {Data} ({Type})",
        RegistryOperationKind.DeleteValue => $"Supprimer {Key}\\{Name}",
        RegistryOperationKind.CreateKey => $"Créer {Key}",
        RegistryOperationKind.DeleteKey => $"Supprimer la clé {Key}",
        _ => Key,
    };
}

/// <summary>Ruches d'une image hors ligne.</summary>
public enum OfflineHiveKind
{
    /// <summary><c>Windows\System32\config\SOFTWARE</c> → HKLM\SOFTWARE.</summary>
    Software,

    /// <summary><c>Windows\System32\config\SYSTEM</c> → HKLM\SYSTEM (ControlSet001 hors ligne).</summary>
    System,

    /// <summary><c>Windows\System32\config\DEFAULT</c> → HKU\.DEFAULT.</summary>
    Default,

    /// <summary><c>Users\Default\NTUSER.DAT</c> → profil par défaut des nouveaux utilisateurs (HKCU).</summary>
    DefaultUser,

    Sam,

    Security,

    Components,

    Drivers,
}

/// <summary>Emplacements et noms de montage des ruches hors ligne.</summary>
public static class OfflineHives
{
    /// <summary>Préfixe des clés de montage sous HKLM (évite toute collision avec le système hôte).</summary>
    public const string MountPrefix = "NTLIKE_";

    /// <summary>Chemin du fichier de ruche relatif à la racine de l'image.</summary>
    public static string RelativeHivePath(OfflineHiveKind kind) => kind switch
    {
        OfflineHiveKind.Software => @"Windows\System32\config\SOFTWARE",
        OfflineHiveKind.System => @"Windows\System32\config\SYSTEM",
        OfflineHiveKind.Default => @"Windows\System32\config\DEFAULT",
        OfflineHiveKind.DefaultUser => @"Users\Default\NTUSER.DAT",
        OfflineHiveKind.Sam => @"Windows\System32\config\SAM",
        OfflineHiveKind.Security => @"Windows\System32\config\SECURITY",
        OfflineHiveKind.Components => @"Windows\System32\config\COMPONENTS",
        OfflineHiveKind.Drivers => @"Windows\System32\config\DRIVERS",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Nom de la clé de montage (ex. <c>NTLIKE_SOFTWARE</c>). <paramref name="scope"/> distingue plusieurs images (ex. <c>PE</c>).</summary>
    public static string MountKeyName(OfflineHiveKind kind, string? scope = null) =>
        MountPrefix + (string.IsNullOrEmpty(scope) ? string.Empty : scope.ToUpperInvariant() + "_") + kind.ToString().ToUpperInvariant();

    /// <summary>Chemin complet de montage pour reg.exe (ex. <c>HKLM\NTLIKE_SOFTWARE</c>).</summary>
    public static string MountedRoot(OfflineHiveKind kind, string? scope = null) => @"HKLM\" + MountKeyName(kind, scope);
}
