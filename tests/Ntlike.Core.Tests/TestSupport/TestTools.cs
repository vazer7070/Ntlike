using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Outils externes configurables (chemins et version de DISM) ; par défaut, les noms seuls sans ADK.</summary>
public sealed class TestTools : IToolLocator
{
    /// <summary>Outils d'un Windows réel : chemins complets sous <c>C:\Windows\System32</c>.</summary>
    public static TestTools System32(string? dismVersion = null) => new()
    {
        DismPath = @"C:\Windows\System32\dism.exe",
        RegPath = @"C:\Windows\System32\reg.exe",
        PowerShellPath = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
        DjoinPath = @"C:\Windows\System32\djoin.exe",
        ExpandPath = @"C:\Windows\System32\expand.exe",
        IcaclsPath = @"C:\Windows\System32\icacls.exe",
        DismVersion = dismVersion is null ? null : Version.Parse(dismVersion),
    };

    public string DismPath { get; init; } = "dism.exe";

    public string RegPath { get; init; } = "reg.exe";

    public string PowerShellPath { get; init; } = "powershell.exe";

    public string DjoinPath { get; init; } = "djoin.exe";

    public string ExpandPath { get; init; } = "expand.exe";

    public string IcaclsPath { get; init; } = "icacls.exe";

    public string? OscdimgPath { get; init; }

    public string? WinPEAddonPath { get; init; }

    public Version? DismVersion { get; init; }
}
