using Ntlike.Core.Planning;

namespace Ntlike.Platform.Windows;

/// <summary>
/// Localise dism.exe (ADK s'il est plus récent, sinon système), reg.exe, Windows PowerShell 5.1, djoin.exe, expand.exe,
/// icacls.exe, oscdimg.exe et le module WinPE de l'ADK (règles : <see cref="WindowsToolSet.Resolve"/>). La résolution est
/// faite au premier accès puis conservée ; <see cref="Refresh"/> la refait (après installation de l'ADK, par exemple).
/// </summary>
/// <remarks>
/// Utilisable hors Windows : les outils sont alors désignés par leur nom seul (<c>dism.exe</c>, <c>reg.exe</c>,
/// <c>powershell.exe</c>) et oscdimg comme le module WinPE sont absents. Aucune exception n'est levée par les accès à
/// l'hôte. Le constructeur sans paramètre est celui utilisé par l'injection de dépendances.
/// </remarks>
public sealed class WindowsToolLocator : IToolLocator
{
    private readonly ToolProbe _probe;
    private readonly Lock _gate = new();
    private WindowsToolSet? _tools;

    /// <summary>Localisateur de l'hôte courant.</summary>
    public WindowsToolLocator()
        : this(ToolProbe.ForCurrentHost())
    {
    }

    /// <summary>Localisateur utilisant les accès de <paramref name="probe"/> (tests, diagnostic).</summary>
    public WindowsToolLocator(ToolProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>Outils résolus (instantané, calculé au premier accès).</summary>
    public WindowsToolSet Tools
    {
        get
        {
            lock (_gate)
            {
                return _tools ??= WindowsToolSet.Resolve(_probe);
            }
        }
    }

    /// <inheritdoc />
    public string DismPath => Tools.DismPath;

    /// <inheritdoc />
    public string RegPath => Tools.RegPath;

    /// <inheritdoc />
    public string PowerShellPath => Tools.PowerShellPath;

    /// <inheritdoc />
    public string DjoinPath => Tools.DjoinPath;

    /// <inheritdoc />
    public string ExpandPath => Tools.ExpandPath;

    /// <inheritdoc />
    public string IcaclsPath => Tools.IcaclsPath;

    /// <inheritdoc />
    public string TakeownPath => Tools.TakeownPath;

    /// <inheritdoc />
    public string CommandProcessorPath => Tools.CommandProcessorPath;

    /// <inheritdoc />
    public string? OscdimgPath => Tools.OscdimgPath;

    /// <inheritdoc />
    public string? WinPEAddonPath => Tools.WinPEAddonPath;

    /// <summary>État de l'ADK.</summary>
    public AdkInfo Adk => Tools.Adk;

    /// <summary>Version de fichier du dism.exe retenu, si elle est connue.</summary>
    public Version? DismVersion => Tools.DismVersion;

    /// <summary>Vrai si le dism.exe de l'ADK est retenu.</summary>
    public bool UsesAdkDism => Tools.UsesAdkDism;

    /// <summary>Oublie la résolution : le prochain accès relit l'hôte.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            _tools = null;
        }
    }
}
