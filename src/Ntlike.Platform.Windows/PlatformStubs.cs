using Ntlike.Core.Planning;
using Ntlike.Core.Security;

namespace Ntlike.Platform.Windows;

// MODULE : Support/ISO & plateforme Windows. Stubs du squelette (signatures contractuelles) : à implémenter dans des
// fichiers propres au module, puis supprimer ce fichier.

/// <summary>Protecteur DPAPI (portée utilisateur courant) : identifiant <c>dpapi-user</c>.</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    public const string UserScopeId = "dpapi-user";

    public string Id => UserScopeId;

    public bool IsAvailable => OperatingSystem.IsWindows();

    public string Protect(string plainText) => throw new NotImplementedException();

    public string Unprotect(string payload) => throw new NotImplementedException();
}

/// <summary>Localise dism.exe (ADK ou système), oscdimg.exe et le module WinPE de l'ADK.</summary>
public sealed class WindowsToolLocator : IToolLocator
{
    public string DismPath => "dism.exe";

    public string RegPath => "reg.exe";

    public string PowerShellPath => "powershell.exe";

    public string? OscdimgPath => null;

    public string? WinPEAddonPath => null;
}

/// <summary>Élévation (droits administrateur), requise par DISM.</summary>
public static class Elevation
{
    public static bool IsElevated() => throw new NotImplementedException();
}
