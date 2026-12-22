using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static Ntlike.Platform.Windows.Registry.RegistryNativeMethods;

namespace Ntlike.Platform.Windows.Registry;

/// <summary>
/// Session d'accès natif au registre de HKLM : active SeBackupPrivilege et SeRestorePrivilege sur le jeton du processus
/// (état précédent restauré à la libération) et ouvre les clés avec <c>REG_OPTION_BACKUP_RESTORE</c>, ce qui permet
/// de modifier les clés protégées par leurs ACL (TrustedInstaller) sans changer ces ACL. Non réentrante : l'appelant
/// sérialise les sessions.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class Win32RegistrySession : IDisposable
{
    private const string SeBackupPrivilege = "SeBackupPrivilege";
    private const string SeRestorePrivilege = "SeRestorePrivilege";
    private const string SymbolicLinkValueName = "SymbolicLinkValue";

    private readonly IntPtr _token;
    private readonly List<TokenPrivileges> _previous = new();
    private bool _disposed;

    /// <param name="requirePrivileges">Lève une exception si les privilèges ne peuvent pas être activés (écritures).</param>
    public Win32RegistrySession(bool requirePrivileges)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out _token))
        {
            var code = Marshal.GetLastPInvokeError();
            if (requirePrivileges)
            {
                throw Failure("Ouverture du jeton du processus impossible", code);
            }

            _token = IntPtr.Zero;
            return;
        }

        var missing = new List<string>();
        foreach (var privilege in new[] { SeBackupPrivilege, SeRestorePrivilege })
        {
            if (!TryEnable(privilege))
            {
                missing.Add(privilege);
            }
        }

        PrivilegesEnabled = missing.Count == 0;
        if (!PrivilegesEnabled && requirePrivileges)
        {
            Dispose();
            throw new InvalidOperationException(
                $"Privilèges indisponibles ({string.Join(", ", missing)}) : NTLike doit être exécuté en tant qu'administrateur (élévation) pour modifier les ruches hors ligne.");
        }
    }

    /// <summary>Vrai si SeBackupPrivilege et SeRestorePrivilege sont actifs.</summary>
    public bool PrivilegesEnabled { get; }

    /// <summary>Vrai si la clé existe (une clé dont les ACL refusent la lecture existe).</summary>
    public bool KeyExists(string subKey)
    {
        var result = RegOpenKeyEx(HkeyLocalMachine, subKey, 0, KeyQueryValue, out var handle);
        switch (result)
        {
            case ErrorSuccess:
                RegCloseKey(handle);
                return true;
            case ErrorAccessDenied:
                return true;
            case ErrorFileNotFound or ErrorPathNotFound:
                return false;
            default:
                throw Failure($"Accès à la clé « HKLM\\{subKey} » impossible", result);
        }
    }

    /// <summary>Lit une valeur brute (type natif et octets) ; false si la clé ou la valeur est absente.</summary>
    public bool TryReadValue(string subKey, string? name, out int type, out byte[] data)
    {
        type = 0;
        data = [];
        var handle = OpenExisting(HkeyLocalMachine, subKey, write: false);
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            return TryQuery(handle, name, subKey, out type, out data);
        }
        finally
        {
            RegCloseKey(handle);
        }
    }

    /// <summary>Noms des sous-clés directes (vide si la clé est absente).</summary>
    public IReadOnlyList<string> GetSubKeyNames(string subKey)
    {
        var handle = OpenExisting(HkeyLocalMachine, subKey, write: false);
        if (handle == IntPtr.Zero)
        {
            return [];
        }

        try
        {
            return EnumerateSubKeys(handle, "HKLM\\" + subKey);
        }
        finally
        {
            RegCloseKey(handle);
        }
    }

    /// <summary>Écrit une valeur (la clé et ses parents sont créés si nécessaire).</summary>
    public void SetValue(string subKey, string? name, int type, byte[] data)
    {
        var handle = Create(HkeyLocalMachine, subKey);
        try
        {
            var result = RegSetValueEx(handle, name, 0, type, data, data.Length);
            if (result != ErrorSuccess)
            {
                throw Failure($"Écriture de la valeur {Label(name)} dans « HKLM\\{subKey} » impossible", result);
            }
        }
        finally
        {
            RegCloseKey(handle);
        }
    }

    /// <summary>Crée la clé (et ses parents) si elle n'existe pas.</summary>
    public void CreateKey(string subKey) => RegCloseKey(Create(HkeyLocalMachine, subKey));

    /// <summary>Supprime une valeur ; une clé ou une valeur absente n'est pas une erreur.</summary>
    public void DeleteValue(string subKey, string? name)
    {
        var handle = OpenExisting(HkeyLocalMachine, subKey, write: true);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var result = RegDeleteValue(handle, name);
            if (result is not (ErrorSuccess or ErrorFileNotFound))
            {
                throw Failure($"Suppression de la valeur {Label(name)} de « HKLM\\{subKey} » impossible", result);
            }
        }
        finally
        {
            RegCloseKey(handle);
        }
    }

    /// <summary>
    /// Supprime une clé et toutes ses sous-clés (une clé absente n'est pas une erreur). Un lien symbolique est supprimé
    /// lui-même, sans parcourir ni modifier sa cible.
    /// </summary>
    public void DeleteKeyTree(string subKey)
    {
        var separator = subKey.LastIndexOf('\\');
        if (separator <= 0)
        {
            throw new InvalidOperationException($"Suppression de « HKLM\\{subKey} » refusée : racine d'une ruche chargée.");
        }

        var parent = OpenExisting(HkeyLocalMachine, subKey[..separator], write: true);
        if (parent == IntPtr.Zero)
        {
            return;
        }

        try
        {
            DeleteChild(parent, subKey[(separator + 1)..], "HKLM\\" + subKey);
        }
        finally
        {
            RegCloseKey(parent);
        }
    }

    /// <summary>Restaure l'état précédent des privilèges et ferme le jeton du processus.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_token == IntPtr.Zero)
        {
            return;
        }

        for (var i = _previous.Count - 1; i >= 0; i--)
        {
            var state = _previous[i];
            RestoreTokenPrivileges(_token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
        }

        _previous.Clear();
        CloseHandle(_token);
    }

    private static string Label(string? name) => string.IsNullOrEmpty(name) ? "(par défaut)" : $"« {name} »";

    private static InvalidOperationException Failure(string what, int win32Error) =>
        new($"{what} (erreur Win32 {win32Error.ToString(CultureInfo.InvariantCulture)} : {new Win32Exception(win32Error).Message}).");

    /// <summary>Ouvre une clé existante (accès normal, puis droits de sauvegarde/restauration si les ACL refusent l'accès) ; zéro si absente.</summary>
    private static IntPtr OpenExisting(IntPtr parent, string subKey, bool write)
    {
        var result = RegOpenKeyEx(parent, subKey, 0, write ? KeyAllAccess : KeyRead, out var handle);
        switch (result)
        {
            case ErrorSuccess:
                return handle;
            case ErrorFileNotFound or ErrorPathNotFound:
                return IntPtr.Zero;
            case ErrorAccessDenied:
                // La clé existe : RegCreateKeyEx l'ouvre (sans la créer) avec les droits de sauvegarde/restauration.
                return Create(parent, subKey);
            default:
                throw Failure($"Ouverture de la clé « {subKey} » impossible", result);
        }
    }

    /// <summary>Ouvre ou crée une clé (et ses parents) avec les droits de sauvegarde/restauration.</summary>
    private static IntPtr Create(IntPtr parent, string subKey)
    {
        var result = RegCreateKeyEx(parent, subKey, 0, null, RegOptionBackupRestore, KeyAllAccess, IntPtr.Zero, out var handle, out _);
        if (result != ErrorSuccess)
        {
            throw Failure($"Ouverture ou création de la clé « {subKey} » impossible", result);
        }

        return handle;
    }

    private static bool TryQuery(IntPtr handle, string? name, string subKey, out int type, out byte[] data)
    {
        type = 0;
        data = [];
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var size = 0;
            var result = RegQueryValueEx(handle, name, IntPtr.Zero, out type, null, ref size);
            if (result is ErrorFileNotFound)
            {
                return false;
            }

            if (result is not (ErrorSuccess or ErrorMoreData))
            {
                throw Failure($"Lecture de la valeur {Label(name)} de « HKLM\\{subKey} » impossible", result);
            }

            var buffer = new byte[size];
            result = RegQueryValueEx(handle, name, IntPtr.Zero, out type, buffer, ref size);
            switch (result)
            {
                case ErrorSuccess:
                    data = size == buffer.Length ? buffer : buffer[..size];
                    return true;
                case ErrorFileNotFound:
                    return false;
                case ErrorMoreData:
                    continue;
                default:
                    throw Failure($"Lecture de la valeur {Label(name)} de « HKLM\\{subKey} » impossible", result);
            }
        }

        throw new InvalidOperationException($"Lecture de la valeur {Label(name)} de « HKLM\\{subKey} » impossible : valeur modifiée pendant la lecture.");
    }

    /// <summary>Supprime récursivement la sous-clé <paramref name="name"/> de <paramref name="parent"/>.</summary>
    private static void DeleteChild(IntPtr parent, string name, string fullName)
    {
        if (IsSymbolicLink(parent, name))
        {
            var linkResult = RegOpenKeyEx(parent, name, RegOptionOpenLink, Delete, out var link);
            if (linkResult is ErrorFileNotFound or ErrorPathNotFound)
            {
                return;
            }

            if (linkResult != ErrorSuccess)
            {
                throw Failure($"Ouverture du lien « {fullName} » impossible", linkResult);
            }

            try
            {
                DeleteHandle(link, fullName);
            }
            finally
            {
                RegCloseKey(link);
            }

            return;
        }

        var handle = OpenExisting(parent, name, write: true);
        if (handle == IntPtr.Zero)
        {
            return;
        }

        try
        {
            foreach (var child in EnumerateSubKeys(handle, fullName))
            {
                DeleteChild(handle, child, fullName + "\\" + child);
            }

            DeleteHandle(handle, fullName);
        }
        finally
        {
            RegCloseKey(handle);
        }
    }

    private static void DeleteHandle(IntPtr handle, string fullName)
    {
        var status = NtDeleteKey(handle);
        if (status != 0)
        {
            throw Failure($"Suppression de la clé « {fullName} » impossible (NTSTATUS 0x{status.ToString("X8", CultureInfo.InvariantCulture)})", RtlNtStatusToDosError(status));
        }
    }

    /// <summary>Vrai si la sous-clé est un lien symbolique (valeur <c>SymbolicLinkValue</c> de type REG_LINK).</summary>
    private static bool IsSymbolicLink(IntPtr parent, string name)
    {
        var result = RegOpenKeyEx(parent, name, RegOptionOpenLink, KeyQueryValue, out var probe);
        if (result != ErrorSuccess)
        {
            // Clé absente ou protégée par ses ACL (les liens du système ne le sont pas) : traitée comme une clé ordinaire.
            return false;
        }

        try
        {
            var size = 0;
            var query = RegQueryValueEx(probe, SymbolicLinkValueName, IntPtr.Zero, out var type, null, ref size);
            return query is ErrorSuccess or ErrorMoreData && type == RegLink;
        }
        finally
        {
            RegCloseKey(probe);
        }
    }

    private static List<string> EnumerateSubKeys(IntPtr handle, string fullName)
    {
        var names = new List<string>();
        var buffer = new char[256];
        for (var index = 0; ; index++)
        {
            var length = buffer.Length;
            var result = RegEnumKeyEx(handle, index, buffer, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (result == ErrorNoMoreItems)
            {
                return names;
            }

            if (result == ErrorMoreData)
            {
                buffer = new char[buffer.Length * 4];
                index--;
                continue;
            }

            if (result != ErrorSuccess)
            {
                throw Failure($"Énumération des sous-clés de « {fullName} » impossible", result);
            }

            names.Add(new string(buffer, 0, length));
        }
    }

    private bool TryEnable(string privilege)
    {
        if (!LookupPrivilegeValue(null, privilege, out var luid))
        {
            return false;
        }

        var state = new TokenPrivileges { PrivilegeCount = 1, Luid = luid, Attributes = SePrivilegeEnabled };
        if (!AdjustTokenPrivileges(_token, false, ref state, Marshal.SizeOf<TokenPrivileges>(), out var previous, out _))
        {
            return false;
        }

        var error = Marshal.GetLastPInvokeError();
        if (previous.PrivilegeCount > 0)
        {
            _previous.Add(previous);
        }

        return error != ErrorNotAllAssigned;
    }
}
