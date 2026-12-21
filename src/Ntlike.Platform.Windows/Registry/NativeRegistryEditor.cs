using System.Buffers.Binary;
using Ntlike.Core.Registry;

namespace Ntlike.Platform.Windows.Registry;

/// <summary>
/// Écriture native dans les ruches hors ligne chargées sous HKLM (<c>reg load</c>), depuis le processus NTLike (absent de
/// la liste des processus filtrés par UCPD, contrairement à reg.exe et powershell.exe), avec les privilèges de sauvegarde/restauration pour modifier les clés protégées (TrustedInstaller)
/// sans toucher à leurs ACL.
/// </summary>
/// <remarks>
/// <para>Écritures limitées aux montages <c>HKLM\NTLIKE_*</c> : le registre de l'ordinateur de construction n'est jamais
/// modifié. Les lectures acceptent toute clé de HKLM.</para>
/// <para>Le lot est entièrement validé avant la première écriture ; le jeton <c>{ControlSet}</c> éventuellement restant est
/// résolu d'après <c>Select\Current</c> de la ruche. La suppression d'une racine de ruche ou d'une clé essentielle est
/// refusée ; un lien symbolique est supprimé sans toucher à sa cible.</para>
/// <para>Les appels sont sérialisés (les privilèges du jeton du processus sont activés pendant l'appel puis restaurés).
/// Hors Windows, <see cref="IsAvailable"/> est faux et les méthodes lèvent <see cref="PlatformNotSupportedException"/>.</para>
/// </remarks>
public sealed class NativeRegistryEditor : IRegistryEditor
{
    private static readonly Lock Gate = new();

    /// <inheritdoc />
    /// <remarks>Vrai sous Windows uniquement ; les privilèges (élévation) ne sont vérifiés qu'à l'écriture.</remarks>
    public bool IsAvailable => OperatingSystem.IsWindows();

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Clé hors de HKLM ou mal formée.</exception>
    /// <exception cref="PlatformNotSupportedException">Système autre que Windows.</exception>
    public bool KeyExists(string key)
    {
        var subKey = NativeRegistryOperation.ToMachineSubKey(key, requireOfflineMount: false);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        lock (Gate)
        {
            using var session = new Win32RegistrySession(requirePrivileges: false);
            return session.KeyExists(subKey);
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Clé hors de HKLM ou mal formée.</exception>
    /// <exception cref="PlatformNotSupportedException">Système autre que Windows.</exception>
    public uint? ReadDword(string key, string name)
    {
        var subKey = NativeRegistryOperation.ToMachineSubKey(key, requireOfflineMount: false);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        lock (Gate)
        {
            using var session = new Win32RegistrySession(requirePrivileges: false);
            return session.TryReadValue(subKey, name, out var type, out var data) ? DecodeDword(type, data) : null;
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Clé hors de HKLM ou mal formée.</exception>
    /// <exception cref="PlatformNotSupportedException">Système autre que Windows.</exception>
    public string? ReadString(string key, string name)
    {
        var subKey = NativeRegistryOperation.ToMachineSubKey(key, requireOfflineMount: false);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        lock (Gate)
        {
            using var session = new Win32RegistrySession(requirePrivileges: false);
            return session.TryReadValue(subKey, name, out var type, out var data) ? DecodeString(type, data) : null;
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException">Opération invalide ou hors des montages NTLike (aucune écriture effectuée).</exception>
    /// <exception cref="InvalidOperationException">Privilèges indisponibles ou échec d'une écriture (code Win32 dans le message).</exception>
    /// <exception cref="PlatformNotSupportedException">Système autre que Windows.</exception>
    public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (!OperatingSystem.IsWindows())
        {
            throw NotSupported();
        }

        if (operations.Count == 0)
        {
            return [];
        }

        if (operations.Any(o => o is null))
        {
            throw new ArgumentException("Opération de registre nulle dans le lot : aucune écriture effectuée.", nameof(operations));
        }

        // Validation complète avant toute activation de privilège ou écriture (jeu de contrôle provisoire).
        _ = NativeRegistryOperation.PrepareAll(ControlSetResolver.Resolve(operations, _ => null));

        lock (Gate)
        {
            using var session = new Win32RegistrySession(requirePrivileges: true);
            var current = new Dictionary<string, uint?>(StringComparer.OrdinalIgnoreCase);
            foreach (var selectKey in operations.Select(o => OfflineHives.SelectKeyFor(o.Key)).OfType<string>())
            {
                if (!current.ContainsKey(selectKey))
                {
                    current[selectKey] = ReadSelectCurrent(session, selectKey);
                }
            }

            var prepared = NativeRegistryOperation.PrepareAll(ControlSetResolver.Resolve(operations, selectKey => current.GetValueOrDefault(selectKey)));
            var warnings = new List<string>();
            foreach (var operation in prepared)
            {
                if (operation.Source.OnlyIfKeyExists && !session.KeyExists(operation.SubKey))
                {
                    continue;
                }

                Execute(session, operation);
                if (verify && Verify(session, operation) is { } warning)
                {
                    warnings.Add(warning);
                }
            }

            return warnings;
        }
    }

    /// <summary>Valeur DWORD d'une donnée brute (REG_DWORD d'au moins 4 octets), ou null.</summary>
    internal static uint? DecodeDword(int type, byte[] data) =>
        type == RegistryValueEncoder.RegDword && data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : null;

    /// <summary>Texte d'une donnée brute REG_SZ ou REG_EXPAND_SZ (non développée), ou null.</summary>
    internal static string? DecodeString(int type, byte[] data) =>
        type is RegistryValueEncoder.RegSz or RegistryValueEncoder.RegExpandSz ? RegistryValueEncoder.DecodeString(data) : null;

    private static PlatformNotSupportedException NotSupported() =>
        new("L'écriture native du registre (NativeRegistryEditor) n'est disponible que sous Windows.");

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static uint? ReadSelectCurrent(Win32RegistrySession session, string selectKey)
    {
        var subKey = NativeRegistryOperation.ToMachineSubKey(selectKey, requireOfflineMount: true);
        return session.TryReadValue(subKey, "Current", out var type, out var data) ? DecodeDword(type, data) : null;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void Execute(Win32RegistrySession session, NativeRegistryOperation operation)
    {
        switch (operation.Kind)
        {
            case RegistryOperationKind.SetValue:
                session.SetValue(operation.SubKey, operation.ValueName, operation.NativeType, operation.Data);
                break;
            case RegistryOperationKind.CreateKey:
                session.CreateKey(operation.SubKey);
                break;
            case RegistryOperationKind.DeleteValue:
                session.DeleteValue(operation.SubKey, operation.ValueName);
                break;
            case RegistryOperationKind.DeleteKey:
                session.DeleteKeyTree(operation.SubKey);
                break;
            default:
                throw new InvalidOperationException($"Nature d'opération inconnue : {operation.Kind}.");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? Verify(Win32RegistrySession session, NativeRegistryOperation operation)
    {
        switch (operation.Kind)
        {
            case RegistryOperationKind.SetValue:
                return session.TryReadValue(operation.SubKey, operation.ValueName, out var type, out var data)
                    ? operation.DescribeMismatch(type, data)
                    : operation.DescribeMismatch(null, []);
            case RegistryOperationKind.CreateKey:
                return session.KeyExists(operation.SubKey) ? null : $"Vérification : clé « {operation.Key} » absente après création.";
            case RegistryOperationKind.DeleteValue:
                return session.TryReadValue(operation.SubKey, operation.ValueName, out _, out _)
                    ? $"Vérification : valeur {operation.ValueLabel} de « {operation.Key} » toujours présente après suppression."
                    : null;
            case RegistryOperationKind.DeleteKey:
                return session.KeyExists(operation.SubKey) ? $"Vérification : clé « {operation.Key} » toujours présente après suppression." : null;
            default:
                return null;
        }
    }
}
