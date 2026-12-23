using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Utilities;

namespace Ntlike.Platform.Windows.Wsl;

/// <summary>Lit l'état de WSL dans le registre et par CIM. Ne change rien ; droits d'administrateur inutiles.</summary>
public sealed class WindowsWslMachine(IProcessRunner processes) : IWslMachine
{
    private const string PackageKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Lxss\MSI";
    private const string DistributionsKey = @"Software\Microsoft\Windows\CurrentVersion\Lxss";
    private const string PolicyKey = @"SOFTWARE\Policies\WSL";
    private const string RestartKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";

    /// <summary>InstallState : 1 activée, 2 désactivée, 3 absente.</summary>
    private const string VirtualizationScript =
        "$c = Get-CimInstance Win32_ComputerSystem; $p = Get-CimInstance Win32_Processor | Select-Object -First 1; "
        + "$f = Get-CimInstance Win32_OptionalFeature -Filter 'Name=''VirtualMachinePlatform'''; "
        + "@{ platform = [int]$f.InstallState; hypervisor = [bool]$c.HypervisorPresent; firmware = [bool]$p.VirtualizationFirmwareEnabled; "
        + "machine = [string]$c.Manufacturer + ' ' + [string]$c.Model } | ConvertTo-Json -Compress";

    public WslFacts Read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new WslFacts();
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WslFacts
        {
            Program = FindProgram(),
            IsSystemAccount = identity.IsSystem,
            IsElevated = Elevation.IsElevated(),
            Build = Environment.OSVersion.Version.Build,
            IsForbidden = ReadValue(RegistryHive.LocalMachine, PolicyKey, "AllowWSL") is 0,
            PackageVersion = ReadPackageVersion(),
            RestartPending = Exists(RestartKey),
            Distributions = ReadDistributions(),
        };
    }

    public async Task<WslVirtualization> ReadVirtualizationAsync(CancellationToken cancellationToken)
    {
        var unknown = new WslVirtualization(null, true, false, null);
        if (!OperatingSystem.IsWindows())
        {
            return unknown;
        }

        try
        {
            var command = "[Console]::OutputEncoding = [Text.Encoding]::UTF8; $ErrorActionPreference = 'Stop'; " + VirtualizationScript;
            var result = await processes.RunAsync(
                new ProcessRequest("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{command}\"") { Timeout = TimeSpan.FromSeconds(60) },
                null,
                cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 ? Parse(result.StandardOutput) ?? unknown : unknown;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return unknown;
        }
    }

    public async Task<int> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var info = Elevation.IsElevated()
            ? new ProcessStartInfo(program, CommandLine.Join(arguments)) { UseShellExecute = false, CreateNoWindow = true }
            : Elevation.CreateElevatedStartInfo(program, arguments);
        info.WindowStyle = ProcessWindowStyle.Hidden;
        info.WorkingDirectory = Environment.SystemDirectory;
        try
        {
            using var process = Process.Start(info) ?? throw new LinuxHostException($"Impossible de démarrer « {program} ».");
            // Une installation commencée va à son terme : l'arrêter au milieu laisserait un composant à moitié posé.
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode;
        }
        catch (Win32Exception ex)
        {
            const int cancelled = 1223, denied = 5, elevationRequired = 740;
            throw ex.NativeErrorCode is cancelled or denied or elevationRequired
                ? new LinuxHostException("L'installation de WSL demande les droits d'administrateur.", ex) { State = LinuxHostState.RightsMissing }
                : new LinuxHostException($"Impossible de démarrer « {program} » : {ex.Message}", ex);
        }
    }

    internal static WslVirtualization? Parse(string json)
    {
        try
        {
            var start = json.IndexOf('{', StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }

            using var document = JsonDocument.Parse(json[start..].Trim());
            var root = document.RootElement;
            bool? platform = root.GetProperty("platform").GetInt32() switch { 1 => true, 0 => null, _ => false };
            return new WslVirtualization(
                platform, root.GetProperty("hypervisor").GetBoolean(), root.GetProperty("firmware").GetBoolean(), root.GetProperty("machine").GetString()?.Trim());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary><c>wsl.exe</c> n'existe qu'en 64 bits : un processus 32 bits le voit par Sysnative.</summary>
    private static string? FindProgram() => new[] { "Sysnative", "System32" }
        .Select(folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), folder, "wsl.exe"))
        .FirstOrDefault(File.Exists);

    [SupportedOSPlatform("windows")]
    private static string? ReadPackageVersion()
    {
        if (ReadValue(RegistryHive.LocalMachine, PackageKey, "Version") is string { Length: > 0 } version)
        {
            return version;
        }

        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
        return File.Exists(file) ? System.Diagnostics.FileVersionInfo.GetVersionInfo(file).ProductVersion ?? "?" : null;
    }

    [SupportedOSPlatform("windows")]
    private static List<WslDistribution> ReadDistributions()
    {
        var found = new List<WslDistribution>();
        try
        {
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(DistributionsKey);
            foreach (var name in root?.GetSubKeyNames() ?? [])
            {
                using var key = root!.OpenSubKey(name);
                if (key?.GetValue("DistributionName") is string { Length: > 0 } distribution)
                {
                    var folder = (key.GetValue("BasePath") as string)?.Replace(@"\\?\", string.Empty, StringComparison.Ordinal);
                    var item = new WslDistribution(distribution, folder, key.GetValue("Version") is int version ? version : 2);
                    found.Add(key.GetValue("VhdFileName") is string { Length: > 0 } disk ? item with { DiskFile = disk } : item);
                }
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // Registre illisible : aucune distribution connue.
        }

        return found;
    }

    [SupportedOSPlatform("windows")]
    private static object? ReadValue(RegistryHive hive, string path, string name)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool Exists(string path)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(path);
            return key is not null;
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return true;
        }
    }
}
