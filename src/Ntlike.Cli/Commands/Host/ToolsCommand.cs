using System.ComponentModel;
using System.Runtime.InteropServices;
using Ntlike.Cli.Commands.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Platform.Windows;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Host;

/// <summary>dism.exe en JSON.</summary>
internal sealed record DismToolJson(string Path, string? Version, DismSource Source);

/// <summary>ADK en JSON.</summary>
internal sealed record AdkJson
{
    public required bool Installed { get; init; }

    public string? Root { get; init; }

    public string? Version { get; init; }

    public string? WinPEAddonVersion { get; init; }

    public required IReadOnlyList<string> WinPEArchitectures { get; init; }

    /// <summary>Composants utiles à NTLike absents de cet ordinateur (français).</summary>
    public string? Missing { get; init; }
}

/// <summary>Outils et droits de l'ordinateur en JSON.</summary>
internal sealed record ToolsJson
{
    public required string System { get; init; }

    public required bool IsWindows { get; init; }

    public required string Architecture { get; init; }

    public required bool Elevated { get; init; }

    public required bool CanElevate { get; init; }

    public required DismToolJson Dism { get; init; }

    /// <summary>dism.exe du système, s'il existe (utile quand celui de l'ADK est retenu).</summary>
    public DismToolJson? SystemDism { get; init; }

    public required string Reg { get; init; }

    public required string PowerShell { get; init; }

    public string? Oscdimg { get; init; }

    public string? WinPEAddon { get; init; }

    public required AdkJson Adk { get; init; }

    /// <summary>Système Linux qui construit les images Linux.</summary>
    public required LinuxStatusJson Linux { get; init; }

    /// <summary>Vrai si cet ordinateur peut construire une image Windows (Windows et droits d'administrateur).</summary>
    public required bool CanBuild { get; init; }
}

/// <summary>Affiche les outils détectés (DISM, ADK, oscdimg, PowerShell), les droits et le système.</summary>
internal sealed class ToolsCommand(IAnsiConsole console, IHostEnvironment host, WindowsToolLocator locator, ILinuxHostManager linux) : AsyncCommand<ToolsCommand.Settings>
{
    internal sealed class Settings : CommandSettings, ILinuxHostOptions
    {
        [CommandOption("--linux-host <HOTE>")]
        [Description(LinuxHostTexts.Host)]
        public string? LinuxHost { get; set; }

        [CommandOption("--linux-key <FICHIER>")]
        [Description(LinuxHostTexts.Key)]
        public string? LinuxKey { get; set; }

        [CommandOption("--linux-host-key <EMPREINTE>")]
        [Description(LinuxHostTexts.HostKey)]
        public string? LinuxHostKey { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (système, droits, chemins et versions des outils).")]
        public bool Json { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var tools = locator.Tools;
        var elevation = host.Elevation;
        var status = await linux.StatusAsync(cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(ToJson(tools, elevation, LinuxStatusJson.Of(status)));
            return ExitCodes.Success;
        }

        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Système", RuntimeInformation.OSDescription);
        table.AddTextRow("Architecture", RuntimeInformation.OSArchitecture.ToString());
        table.AddTextRow("Droits", elevation.Describe());
        table.AddTextRow("DISM", Describe(tools.DismPath, tools.DismVersion, tools.DismSource));
        if (tools.UsesAdkDism && tools.SystemDismPath is not null)
        {
            table.AddTextRow("DISM du système", Describe(tools.SystemDismPath, tools.SystemDismVersion, DismSource.System));
        }

        table.AddTextRow("reg.exe", tools.RegPath);
        table.AddTextRow("Windows PowerShell", tools.PowerShellPath);
        table.AddTextRow("oscdimg", tools.OscdimgPath ?? "absent : IMAPI2 est utilisé");
        table.AddTextRow("WinPE de l'ADK", tools.WinPEAddonPath ?? "absent : boot.wim du support");
        table.AddTextRow("ADK", DescribeAdk(tools.Adk));
        table.AddTextRow("Système Linux", $"{status.Name} : {status.Message}");
        if (status.System is not null)
        {
            table.AddTextRow("Programmes Linux", status.MissingPrograms.Count == 0 ? "tous présents" : "absents : " + string.Join(", ", status.MissingPrograms));
        }

        console.WriteFull(table);

        return ExitCodes.Success;
    }

    private static ToolsJson ToJson(WindowsToolSet tools, ElevationStatus elevation, LinuxStatusJson linux) => new()
    {
        System = RuntimeInformation.OSDescription,
        IsWindows = elevation.IsWindows,
        Architecture = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant(),
        Elevated = elevation.IsElevated,
        CanElevate = elevation.CanElevate,
        Dism = new DismToolJson(tools.DismPath, tools.DismVersion?.ToString(), tools.DismSource),
        SystemDism = tools.SystemDismPath is null ? null : new DismToolJson(tools.SystemDismPath, tools.SystemDismVersion?.ToString(), DismSource.System),
        Reg = tools.RegPath,
        PowerShell = tools.PowerShellPath,
        Oscdimg = tools.OscdimgPath,
        WinPEAddon = tools.WinPEAddonPath,
        Adk = new AdkJson
        {
            Installed = tools.Adk.IsInstalled,
            Root = tools.Adk.AdkRoot,
            Version = tools.Adk.Version?.ToString(),
            WinPEAddonVersion = tools.Adk.WinPEAddonVersion?.ToString(),
            WinPEArchitectures = tools.Adk.WinPEArchitectures,
            Missing = tools.Adk.MissingComponents == AdkComponents.None ? null : AdkInfo.DescribeComponents(tools.Adk.MissingComponents),
        },
        Linux = linux,
        CanBuild = elevation is { IsWindows: true, IsElevated: true },
    };

    private static string Describe(string path, Version? version, DismSource source) =>
        path
        + (version is null ? string.Empty : $" ({version})")
        + source switch
        {
            DismSource.Adk => " — ADK",
            DismSource.System => " — système",
            _ => " — recherché dans le PATH",
        };

    private static string DescribeAdk(AdkInfo adk)
    {
        if (!adk.IsInstalled)
        {
            return "non installé";
        }

        var text = adk.AdkRoot + (adk.Version is null ? string.Empty : $" ({adk.Version})");
        return adk.MissingComponents == AdkComponents.None
            ? text
            : $"{text} — absents : {AdkInfo.DescribeComponents(adk.MissingComponents)}";
    }
}
