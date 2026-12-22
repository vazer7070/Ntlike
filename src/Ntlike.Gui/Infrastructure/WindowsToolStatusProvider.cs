using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Ntlike.Platform.Windows;

namespace Ntlike.Gui.Infrastructure;

/// <summary>
/// Outils et droits de la machine pour la page « Espace de travail » : origine et version de DISM, état de l'ADK, relance de
/// NTLike en administrateur.
/// </summary>
public sealed class WindowsToolStatusProvider : IToolStatusProvider
{
    /// <summary>Code Windows renvoyé quand l'utilisateur refuse l'invite du contrôle de compte d'utilisateur.</summary>
    private const int ErrorCancelled = 1223;

    private readonly WindowsToolLocator _locator;
    private readonly ProjectSession _session;

    /// <summary>DISM de cette session : <c>IDismService</c> le garde jusqu'à la fermeture, même si l'ADK est installé entre-temps.</summary>
    private readonly string _sessionDism;

    public WindowsToolStatusProvider(WindowsToolLocator locator, ProjectSession session)
    {
        _locator = locator ?? throw new ArgumentNullException(nameof(locator));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _sessionDism = locator.DismPath;
    }

    /// <summary>
    /// Localisateur d'outils de cette machine, qui cherche d'abord l'ADK dans le dossier choisi par l'utilisateur
    /// (<see cref="AppSettings.AdkRoot"/>).
    /// </summary>
    /// <param name="adkRoot">Dossier choisi, relu à chaque recherche ; null : emplacement connu de Windows.</param>
    public static WindowsToolLocator CreateLocator(Func<string?> adkRoot) => new(WithAdkRoot(ToolProbe.ForCurrentHost(), adkRoot));

    /// <summary>
    /// Accès à la machine où la racine des kits lue dans le registre est remplacée par <paramref name="adkRoot"/> lorsque ce dossier
    /// contient l'ADK. L'utilisateur peut désigner la racine des kits ou le dossier « Assessment and Deployment Kit » lui-même.
    /// </summary>
    public static ToolProbe WithAdkRoot(ToolProbe host, Func<string?> adkRoot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(adkRoot);
        return new ToolProbe
        {
            FileExists = host.FileExists,
            DirectoryExists = host.DirectoryExists,
            GetFileVersion = host.GetFileVersion,
            GetMachineSubKeyNames = host.GetMachineSubKeyNames,
            SystemRoot = host.SystemRoot,
            ProgramFilesX86 = host.ProgramFilesX86,
            OSArchitecture = host.OSArchitecture,
            Is64BitProcess = host.Is64BitProcess,
            ReadMachineString = (key, name) =>
                key == AdkLocator.InstalledRootsKeyWow64
                && name == AdkLocator.KitsRootValueName
                && AdkFolder.FindKitsRoot(adkRoot(), host.DirectoryExists) is { } root
                    ? root
                    : host.ReadMachineString(key, name),
        };
    }

    public ToolStatusReport GetTools(bool refresh = false)
    {
        if (refresh)
        {
            _locator.Refresh();
        }

        var tools = _locator.Tools;
        return new ToolStatusReport(
            [
                DescribeDism(tools),
                DescribePowerShell(tools),
                LocatorToolStatusProvider.OscdimgStatus(tools.OscdimgPath),
                DescribeWinPE(tools),
            ],
            OperatingSystem.IsWindows() ? tools.Adk.IsInstalled : null,
            DescribeAdk(tools.Adk));
    }

    public ElevationReport GetElevation()
    {
        var status = Elevation.GetStatus();
        return new ElevationReport(status.IsElevated, status is { IsWindows: true, IsElevated: false }, status.Describe());
    }

    public bool RestartElevated()
    {
        if (!OperatingSystem.IsWindows() || Environment.ProcessPath is not { Length: > 0 } executable)
        {
            throw new InvalidOperationException("La relance en administrateur n'est possible que sous Windows.");
        }

        var arguments = new List<string>();
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && Assembly.GetEntryAssembly()?.Location is { Length: > 0 } assembly)
        {
            // NTLike lancé par « dotnet NTLikeGui.dll » (développement).
            arguments.Add(assembly);
        }

        if (_session.PresetPath is { } preset)
        {
            arguments.Add(preset);
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(Elevation.CreateElevatedStartInfo(executable, arguments, AppContext.BaseDirectory));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or PlatformNotSupportedException)
        {
            throw new InvalidOperationException($"Windows n'a pas pu relancer NTLike en administrateur : {ex.Message}", ex);
        }

        // La commande en cours se termine d'abord : la fermeture pose ses questions habituelles.
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => Application.Current?.MainWindow?.Close());
        return true;
    }

    private ToolStatusItem DescribeDism(WindowsToolSet tools)
    {
        if (tools.DismSource == DismSource.SearchPath)
        {
            return OperatingSystem.IsWindows()
                ? new ToolStatusItem("DISM", ToolAvailability.Missing, "Introuvable dans le dossier système de Windows : aucune image ne peut être lue ni modifiée")
                : new ToolStatusItem("DISM", ToolAvailability.Unknown, "Non vérifié : DISM n'existe que sous Windows");
        }

        var version = tools.DismVersion is { } known ? $"Version {known}" : "Version inconnue";
        var origin = tools.DismSource == DismSource.Adk
            ? tools.SystemDismVersion is { } system ? $"fournie par l'ADK (celle de Windows : {system})" : "fournie par l'ADK"
            : "fournie par Windows";
        var next = WinPath.EqualsPath(tools.DismPath, _sessionDism) ? string.Empty : " ; sera utilisée au prochain démarrage de NTLike";
        return new ToolStatusItem("DISM", ToolAvailability.Available, $"{version}, {origin}{next}", tools.DismPath);
    }

    private static ToolStatusItem DescribePowerShell(WindowsToolSet tools)
    {
        const string Name = "Windows PowerShell";
        if (!OperatingSystem.IsWindows())
        {
            return new ToolStatusItem(Name, ToolAvailability.Unknown, "Non vérifié : Windows PowerShell n'existe que sous Windows");
        }

        return File.Exists(tools.PowerShellPath)
            ? new ToolStatusItem(Name, ToolAvailability.Available, "Ouverture des ISO et scripts", tools.PowerShellPath)
            : new ToolStatusItem(Name, ToolAvailability.Missing, "Introuvable : les fichiers ISO ne pourront pas être ouverts");
    }

    private static ToolStatusItem DescribeWinPE(WindowsToolSet tools)
    {
        var item = LocatorToolStatusProvider.WinPEStatus(tools.WinPEAddonPath);
        return tools.Adk.WinPEArchitectures is { Count: > 0 } architectures
            ? item with { Summary = $"{item.Summary} ; architectures : {string.Join(", ", architectures)}" }
            : item;
    }

    private static string DescribeAdk(AdkInfo adk)
    {
        if (!adk.IsInstalled)
        {
            return adk.KitsRoot is null
                ? "ADK Windows non installé. Il est facultatif : il fournit oscdimg (création d'ISO), parfois un DISM plus récent, et le module WinPE du kit réseau."
                : $"Les kits Windows sont installés dans {adk.KitsRoot}, mais sans l'ADK (dossier « {AdkLocator.AdkFolderName} »).";
        }

        var version = adk.Version is { } known ? $"ADK Windows {known}" : "ADK Windows";
        var missing = adk.MissingComponents == AdkComponents.None ? string.Empty : $" Composants absents : {AdkInfo.DescribeComponents(adk.MissingComponents)}.";
        return $"{version} installé dans {adk.AdkRoot}.{missing}";
    }
}
