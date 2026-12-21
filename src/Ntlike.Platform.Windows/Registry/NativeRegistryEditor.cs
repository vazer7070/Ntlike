using Ntlike.Core.Registry;

namespace Ntlike.Platform.Windows.Registry;

// MODULE B (Registre) : stub du squelette, à implémenter (P/Invoke advapi32 : AdjustTokenPrivileges SeBackupPrivilege et
// SeRestorePrivilege, RegCreateKeyEx avec REG_OPTION_BACKUP_RESTORE, RegSetValueEx, RegDeleteValue, RegDeleteTree…).

/// <summary>
/// Écriture native dans les ruches hors ligne chargées sous HKLM, depuis le processus NTLike (non concerné par UCPD),
/// avec les privilèges de sauvegarde/restauration pour modifier les clés protégées (TrustedInstaller).
/// </summary>
public sealed class NativeRegistryEditor : IRegistryEditor
{
    public bool IsAvailable => OperatingSystem.IsWindows();

    public bool KeyExists(string key) => throw new NotImplementedException();

    public uint? ReadDword(string key, string name) => throw new NotImplementedException();

    public string? ReadString(string key, string name) => throw new NotImplementedException();

    public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify) => throw new NotImplementedException();
}
