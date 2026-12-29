using Ntlike.Core.Execution;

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

    /// <summary>
    /// N'applique l'opération que si la clé existe déjà (ex. réglage d'un service absent de l'édition : ne pas créer de clé
    /// orpheline). Un fichier .reg ne sait pas exprimer cette condition : l'export PowerShell la traite à part.
    /// </summary>
    public bool OnlyIfKeyExists { get; set; }

    /// <summary>
    /// La donnée est un secret (mot de passe, clé de produit, jeton) : elle est masquée dans les journaux, l'aperçu et les
    /// messages, et absente du script PowerShell exporté, qui la demande au lancement comme le contenu d'un fichier sensible
    /// (<see cref="ScriptExportOptions.IncludeSensitiveContent"/>). Elle reste en clair dans le preset, puis dans le registre de
    /// l'image.
    /// </summary>
    public bool Sensitive { get; set; }

    /// <summary>La donnée ne doit pas être affichée : <see cref="Sensitive"/>, ou nom de valeur évoquant un secret.</summary>
    internal bool HidesData => Sensitive || SecretMasker.IsSensitiveName(Name);

    public static RegistryOperation SetDword(string key, string name, uint value) =>
        new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = RegistryValueType.DWord, Data = value.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    public static RegistryOperation SetString(string key, string? name, string value, RegistryValueType type = RegistryValueType.String) =>
        new() { Kind = RegistryOperationKind.SetValue, Key = key, Name = name, Type = type, Data = value };

    public static RegistryOperation DeleteValue(string key, string name) =>
        new() { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = name };

    public static RegistryOperation DeleteKey(string key) =>
        new() { Kind = RegistryOperationKind.DeleteKey, Key = key };

    /// <summary>Copie de l'opération (toutes ses propriétés) avec une autre clé.</summary>
    internal RegistryOperation CopyWithKey(string key)
    {
        var copy = (RegistryOperation)MemberwiseClone();
        copy.Key = key;
        return copy;
    }

    /// <summary>Texte de diagnostic ; la donnée est masquée si elle est sensible ou si le nom de la valeur évoque un secret.</summary>
    public override string ToString() => Kind switch
    {
        RegistryOperationKind.SetValue =>
            $"{Key}\\{(string.IsNullOrEmpty(Name) ? "(défaut)" : Name)} = {(HidesData ? SecretMasker.Mask : Data)} ({Type})",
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

    /// <summary>
    /// <c>Windows\System32\config\SYSTEM</c> → HKLM\SYSTEM. Hors ligne, <c>CurrentControlSet</c> n'existe pas :
    /// utiliser <see cref="OfflineHives.ControlSetToken"/> (résolu à l'exécution d'après <c>Select\Current</c>).
    /// </summary>
    System,

    /// <summary><c>Windows\System32\config\DEFAULT</c> → HKU\.DEFAULT.</summary>
    Default,

    /// <summary><c>Users\Default\NTUSER.DAT</c> → profil par défaut des nouveaux utilisateurs (HKCU).</summary>
    DefaultUser,

    Sam,

    Security,

    Components,

    Drivers,

    /// <summary><c>Windows\System32\config\ELAM</c> → HKLM\ELAM (pilotes anti-programme malveillant).</summary>
    Elam,
}

/// <summary>Emplacements et noms de montage des ruches hors ligne.</summary>
public static class OfflineHives
{
    /// <summary>Préfixe des clés de montage sous HKLM (évite toute collision avec le système hôte).</summary>
    public const string MountPrefix = "NTLIKE_";

    /// <summary>
    /// Jeton remplaçant <c>CurrentControlSet</c> dans les clés de la ruche SYSTEM hors ligne
    /// (<c>HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\…</c>). Résolu à l'exécution en <c>ControlSet00N</c>, N étant la
    /// valeur DWORD <c>Current</c> de <c>…\Select</c> : une image vierge utilise ControlSet001, une image capturée peut différer.
    /// </summary>
    public const string ControlSetToken = "{ControlSet}";

    /// <summary>Remplace <see cref="ControlSetToken"/> par <c>ControlSet00N</c>.</summary>
    public static string ResolveControlSet(string key, uint currentControlSet)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.Replace(
            ControlSetToken,
            "ControlSet" + currentControlSet.ToString("D3", System.Globalization.CultureInfo.InvariantCulture),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pour une clé contenant <see cref="ControlSetToken"/>, clé <c>Select</c> de la même ruche (ex.
    /// <c>HKLM\NTLIKE_SYSTEM\Select</c>), dont la valeur DWORD <c>Current</c> donne le jeu de contrôle. Null sinon.
    /// </summary>
    public static string? SelectKeyFor(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var index = key.IndexOf(@"\" + ControlSetToken, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : key[..index] + @"\Select";
    }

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
        OfflineHiveKind.Elam => @"Windows\System32\config\ELAM",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Nom de la clé de montage (ex. <c>NTLIKE_SOFTWARE</c>). <paramref name="scope"/> distingue plusieurs images (ex. <c>PE</c>).</summary>
    public static string MountKeyName(OfflineHiveKind kind, string? scope = null) =>
        MountPrefix + (string.IsNullOrEmpty(scope) ? string.Empty : scope.ToUpperInvariant() + "_") + kind.ToString().ToUpperInvariant();

    /// <summary>Chemin complet de montage pour reg.exe (ex. <c>HKLM\NTLIKE_SOFTWARE</c>).</summary>
    public static string MountedRoot(OfflineHiveKind kind, string? scope = null) => @"HKLM\" + MountKeyName(kind, scope);

    /// <summary>Toutes les clés de montage que NTLike peut utiliser (chaque ruche, avec et sans la portée de boot.wim).</summary>
    public static IReadOnlyList<string> AllMountedRoots { get; } =
        new[] { null, RegistryPlanner.BootImageHiveScope }
            .SelectMany(scope => Enum.GetValues<OfflineHiveKind>().Select(kind => MountedRoot(kind, scope)))
            .ToArray();

    /// <summary>Clé de l'ordinateur de construction qui associe chaque ruche chargée à son fichier.</summary>
    public const string LoadedHivesKey = @"HKLM\SYSTEM\CurrentControlSet\Control\hivelist";

    /// <summary>
    /// Nom de la valeur de <see cref="LoadedHivesKey"/> d'une ruche montée (<c>\REGISTRY\MACHINE\NTLIKE_SOFTWARE</c>), dont la
    /// donnée est le fichier de la ruche (<c>\Device\HarddiskVolume3\NTLike\Mount\…\SOFTWARE</c>).
    /// </summary>
    public static string LoadedHiveValueName(string mountedRoot)
    {
        ArgumentNullException.ThrowIfNull(mountedRoot);
        return LoadedHivePrefix + mountedRoot[(mountedRoot.IndexOf('\\') + 1)..];
    }

    private const string LoadedHivePrefix = @"\REGISTRY\MACHINE\";

    /// <summary>
    /// Racine (<c>HKLM\…</c>) d'une valeur de <see cref="LoadedHivesKey"/> dont la ruche peut rester d'une exécution interrompue ; null pour
    /// les autres. Ce sont les noms de NTLike et ceux de DISM (<see cref="IsDismRoot"/>).
    /// </summary>
    public static string? InterruptedRoot(string valueName)
    {
        ArgumentNullException.ThrowIfNull(valueName);
        if (!valueName.StartsWith(LoadedHivePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var root = @"HKLM\" + valueName[LoadedHivePrefix.Length..];
        return IsDismRoot(root) || AllMountedRoots.Contains(root, StringComparer.OrdinalIgnoreCase) ? root : null;
    }

    /// <summary>
    /// Vrai pour une ruche que DISM a chargée lui-même : <c>HKLM\{GUID}D:/Mount/Windows/System32/config/SOFTWARE</c>. DISM la décharge à la fin,
    /// mais elle reste chargée s'il est tué.
    /// </summary>
    public static bool IsDismRoot(string mountedRoot)
    {
        ArgumentNullException.ThrowIfNull(mountedRoot);
        var name = mountedRoot[(mountedRoot.IndexOf('\\') + 1)..];
        return name.Length > 38 && name[37] == '}' && Guid.TryParseExact(name[..38], "B", out _);
    }

    /// <summary>
    /// Vrai si le fichier d'une ruche chargée (chemin NT : <c>\Device\HarddiskVolume3\…</c> ou <c>\??\C:\…</c>) se trouve
    /// sous <paramref name="directory"/>. Le volume n'est pas comparé : un chemin NT ne donne pas la lettre de lecteur.
    /// </summary>
    public static bool IsLoadedFrom(string? hiveFile, string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (string.IsNullOrWhiteSpace(hiveFile))
        {
            return false;
        }

        var file = hiveFile.Trim();
        const string device = @"\Device\";
        const string dosDevices = @"\??\";
        if (file.StartsWith(device, StringComparison.OrdinalIgnoreCase))
        {
            var volumeEnd = file.IndexOf('\\', device.Length);
            file = volumeEnd < 0 ? string.Empty : file[volumeEnd..];
        }
        else if (file.StartsWith(dosDevices, StringComparison.Ordinal))
        {
            file = file[dosDevices.Length..];
        }

        file = WithoutDrive(file);
        var root = WithoutDrive(directory).TrimEnd('\\');
        return root.Length > 0 && file.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);

        static string WithoutDrive(string path) => path.Length >= 2 && path[1] == ':' ? path[2..] : path;
    }
}
