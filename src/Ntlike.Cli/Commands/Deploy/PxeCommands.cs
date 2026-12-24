using System.ComponentModel;
using System.Net;
using System.Text;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Pxe;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Serveurs DHCP, sous les noms de la ligne de commande.</summary>
internal static class DhcpNames
{
    private static readonly Dictionary<string, DhcpServerKinds> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["windows"] = DhcpServerKinds.Windows, ["isc"] = DhcpServerKinds.Isc, ["kea"] = DhcpServerKinds.Kea, ["dnsmasq"] = DhcpServerKinds.DnsmasqProxy,
        ["wds"] = DhcpServerKinds.Wds,
    };

    public static DhcpServerKinds? Parse(string name) => Known.TryGetValue(name.Trim(), out var kind) ? kind : null;
}

/// <summary>Écrit les configurations DHCP du démarrage réseau, sans construction.</summary>
internal sealed class PxeConfigCommand(IAnsiConsole console, IPxeProbeNetwork network) : AsyncCommand<PxeConfigCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<preset>")]
        [Description("Fichier preset (*.ntlike.json).")]
        public string PresetPath { get; set; } = string.Empty;

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier de sortie. Obligatoire.")]
        public string? Output { get; set; }

        [CommandOption("--dhcp <SERVEUR>")]
        [Description("windows, isc, kea, dnsmasq (proxyDHCP) ou wds ; répétable. Par défaut : ceux du preset.")]
        public string[] Dhcp { get; set; } = [];

        [CommandOption("--tftp <ADRESSE>")]
        [Description("Adresse ou nom du serveur TFTP, au lieu de celui du preset.")]
        public string? Tftp { get; set; }

        public override ValidationResult Validate() =>
            string.IsNullOrWhiteSpace(Output) ? ValidationResult.Error("L'option --output est obligatoire (dossier de sortie).")
            : Dhcp.FirstOrDefault(d => DhcpNames.Parse(d) is null) is { } unknown ? ValidationResult.Error($"--dhcp : « {unknown} » inconnu. Valeurs : windows, isc, kea, dnsmasq, wds.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var preset = PresetFiles.Load(settings.PresetPath).Preset;
        var deployment = preset.Deployment;
        if (settings.Tftp is not null)
        {
            deployment.Pxe.ServerAddress = settings.Tftp;
        }

        var pxe = PxeSettings.FromPreset(preset)
            ?? throw new CliException(ExitCodes.InvalidArguments, "Ce preset n'indique ni serveur PXE ni serveur FOG.", "Ajoutez --tftp <ADRESSE>.");
        var kinds = settings.Dhcp.Length == 0 ? deployment.Pxe.DhcpServers : settings.Dhcp.Aggregate(DhcpServerKinds.None, (all, d) => all | DhcpNames.Parse(d)!.Value);
        var files = PxePlanner.Files(pxe, kinds);
        if (!pxe.IsResolved && files.Any(f => f.Content.Contains(PxeSettings.ServerPlaceholder, StringComparison.Ordinal)))
        {
            // Ces fichiers demandent une adresse ; le script Windows garde le nom.
            var address = (await network.ResolveAsync(pxe.Server, cancellationToken).ConfigureAwait(false)).FirstOrDefault()
                ?? throw new CliException(ExitCodes.RemoteServiceFailed, $"Nom introuvable : {pxe.Server}.", "Ajoutez --tftp <ADRESSE IP>.");
            var resolved = PxePlanner.Files(pxe with { Server = address.ToString() }, kinds).ToDictionary(f => f.Name, StringComparer.Ordinal);
            files = files.Select(f => f.Content.Contains(PxeSettings.ServerPlaceholder, StringComparison.Ordinal) ? resolved[f.Name] : f).ToList();
        }

        if (files.Count == 0)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Aucun serveur DHCP choisi.", "Ajoutez --dhcp windows, isc, kea, dnsmasq ou wds.");
        }

        foreach (var file in files)
        {
            var encoding = file.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: true) : null;
            console.WriteRawLine(OutputFiles.WriteText(Path.Combine(HostPaths.ToAbsolute(settings.Output!), file.Name), file.Content, encoding));
        }

        if (kinds.HasFlag(DhcpServerKinds.Wds) && IpxePrograms.Files(pxe.BootFiles).Count > 0)
        {
            console.WriteNote($"Programmes iPXE : ntlike pxe files {settings.PresetPath} -o {Path.Combine(settings.Output!, DeploymentLayout.PxeProgramsFolder)}");
        }

        return ExitCodes.Success;
    }
}

/// <summary>Prépare l'installation par le réseau d'une ISO Linux : fichiers à servir et script iPXE, dans un dossier ou sur le serveur.</summary>
internal sealed class PxeLinuxCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner, FogSsh ssh)
    : PresetOperationCommand<PxeLinuxCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
    {
        [CommandOption("--iso <FICHIER>")]
        [Description("ISO à servir ; par défaut celle que le preset a produite.")]
        public string? Iso { get; set; }

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Écrit les fichiers dans ce dossier, au lieu de les envoyer.")]
        public string? Output { get; set; }

        [CommandOption("--url <URL>")]
        [Description("Adresse web du dossier servi ; remplace celle du preset.")]
        public string? Url { get; set; }

        [CommandOption("--nfs <PARTAGE>")]
        [Description("Lit le système sur ce partage NFS (serveur:/dossier).")]
        public string? Nfs { get; set; }

        [CommandOption("--host-key <EMPREINTE>")]
        [Description("Empreinte acceptée de la clé SSH du serveur (SHA256:…) ; remplace celle du preset.")]
        public string? HostKey { get; set; }

        public override ValidationResult Validate() => FogSsh.ValidateHostKey(HostKey) ?? base.Validate();
    }

    protected override string NothingToDo => "Ce preset n'indique pas de serveur (deployment.pxe.serverAddress ou deployment.pxe.linux.url).";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"{((HostedAction)steps[^1].Actions[0]).Summary} ?";

    protected override void Configure(PreparedContext prepared, Settings settings)
    {
        if (prepared.Preset.System != PresetSystem.Linux)
        {
            throw new CliException(ExitCodes.InvalidArguments, "Ce preset ne concerne pas une image Linux.");
        }

        var options = prepared.Preset.Deployment.Pxe.Linux;
        options.Enabled = true;
        options.Url = settings.Url ?? options.Url;
        if (settings.Output is not null)
        {
            (options.Folder, options.Publish) = (HostPaths.ToAbsolute(settings.Output), false);
        }

        if (settings.Nfs is not null)
        {
            (options.Source, options.NfsPath) = (LinuxNetworkSource.Nfs, settings.Nfs);
        }
    }

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings) =>
        [.. LinuxNetworkModule.CreateSteps(context, settings.Iso is null ? null : HostPaths.ToAbsolute(settings.Iso))];

    protected override async Task<List<PlanStep>> CompleteAsync(List<PlanStep> steps, Settings settings, CancellationToken cancellationToken)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Actions[0] is PublishLinuxNetworkAction action)
            {
                var trusted = await ssh.TrustAsync(action.Settings.Ssh!, settings.HostKey, Prompts, cancellationToken).ConfigureAwait(false);
                steps[i] = Step(steps[i].Id, action with { Settings = action.Settings with { Ssh = trusted } });
            }
        }

        return steps;
    }
}

/// <summary>Réunit les programmes iPXE que WDS doit servir : serveur FOG, versions publiées par FOG, dossier, archive ou adresse.</summary>
internal sealed class PxeFilesCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer, PlanRunner runner)
    : PresetOperationCommand<PxeFilesCommand.Settings>(console, errors, preparer, runner)
{
    internal sealed class Settings : PresetOperationSettings
    {
        [CommandOption("--from <ORIGINE>")]
        [Description("Dossier, archive (.zip, .tar.gz) ou adresse http, https, tftp ; remplace celle du preset.")]
        public string? From { get; set; }

        [CommandOption("-o|--output <DOSSIER>")]
        [Description("Dossier à remplir ; par défaut PXE\\ipxe dans la sortie du preset.")]
        public string? Output { get; set; }

        public override ValidationResult Validate() =>
            From is not null && (string.IsNullOrWhiteSpace(From) || !IpxePrograms.IsSource(From)) ? ValidationResult.Error("--from attend un dossier, une archive ou une adresse http, https ou tftp.") : base.Validate();
    }

    protected override bool NeedsSecrets => false;

    protected override string NothingToDo => "Ce preset n'indique aucun programme iPXE (deployment.pxe), ou pas de serveur.";

    protected override string Question(IReadOnlyList<PlanStep> steps) => $"Réunir les programmes iPXE dans {((CollectIpxeProgramsAction)steps[^1].Actions[0]).Folder} ?";

    protected override bool Concerns(ValidationIssue issue, Settings settings) => issue.Path?.StartsWith("deployment.pxe", StringComparison.Ordinal) == true;

    protected override List<PlanStep> CreateSteps(PlanContext context, Settings settings)
    {
        var from = settings.From is { } text ? (text.Contains("://", StringComparison.Ordinal) ? text.Trim() : HostPaths.ToAbsolute(text)) : null;
        var output = settings.Output is not null ? HostPaths.ToAbsolute(settings.Output) : WinPath.Combine(DeploymentLayout.PxeDirectory(context.Layout), DeploymentLayout.PxeProgramsFolder);
        return PxeSettings.FromPreset(context.Preset) is { } pxe ? [.. PxePlanner.ProgramSteps(context, pxe, from, output)] : [];
    }
}

/// <summary>Point vérifié par le diagnostic PXE en JSON.</summary>
internal sealed record PxeCheckJson(PxeCheckStatus Status, string Subject, string Message, string? Remedy);

/// <summary>Réponse DHCP reçue en JSON.</summary>
internal sealed record PxeOfferJson(string Client, string Server, string? Address, string? BootServer, string? BootFile, bool Proxy);

/// <summary>Diagnostic PXE (<c>pxe test --json</c>).</summary>
internal sealed record PxeTestJson(bool Success, IReadOnlyList<PxeCheckJson> Checks, IReadOnlyList<PxeOfferJson> Offers);

/// <summary>Joue le démarrage réseau de chaque type de poste, sans rien modifier.</summary>
internal sealed class PxeTestCommand(IAnsiConsole console, IPxeProbeNetwork network) : AsyncCommand<PxeTestCommand.Settings>
{
    private static readonly Dictionary<string, PxeProbeClient> Clients = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bios"] = PxeProbeClient.Bios, ["uefi-x64"] = PxeProbeClient.UefiX64, ["uefi-x86"] = PxeProbeClient.UefiX86,
        ["uefi-arm64"] = PxeProbeClient.UefiArm64, ["ipxe"] = PxeProbeClient.Ipxe, ["http"] = PxeProbeClient.HttpX64,
    };

    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[preset]")]
        [Description("Preset qui indique le serveur et les types de poste attendus.")]
        public string? PresetPath { get; set; }

        [CommandOption("--tftp <ADRESSE>")]
        [Description("Serveur TFTP attendu.")]
        public string? Tftp { get; set; }

        [CommandOption("--client <TYPE>")]
        [Description("Type de poste : bios, uefi-x64, uefi-x86, uefi-arm64, ipxe ou http ; répétable.")]
        public string[] Client { get; set; } = [];

        [CommandOption("--dhcp-timeout <SECONDES>")]
        [Description("Attente des réponses DHCP. Par défaut : 6.")]
        public int? DhcpTimeout { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON.")]
        public bool Json { get; set; }

        public override ValidationResult Validate() =>
            Client.FirstOrDefault(c => !Clients.ContainsKey(c.Trim())) is { } unknown ? ValidationResult.Error($"--client : « {unknown} » inconnu. Valeurs : {string.Join(", ", Clients.Keys)}.")
            : DhcpTimeout is < 1 or > 300 ? ValidationResult.Error("--dhcp-timeout attend 1 à 300 secondes.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var options = settings.PresetPath is null ? new PxeProbeOptions() : PxeProbeOptions.FromPreset(PresetFiles.Load(settings.PresetPath).Preset.Deployment);
        options = options with
        {
            ExpectedServer = settings.Tftp ?? options.ExpectedServer,
            Clients = settings.Client.Length > 0 ? settings.Client.Select(c => Clients[c.Trim()]).Distinct().ToList() : options.Clients,
            DhcpTimeout = settings.DhcpTimeout is { } seconds ? TimeSpan.FromSeconds(seconds) : options.DhcpTimeout,
        };
        var report = await new PxeProbe(options, network).RunAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (settings.Json)
        {
            console.WriteJson(new PxeTestJson(
                report.Succeeded,
                report.Checks.Select(c => new PxeCheckJson(c.Status, c.Subject, c.Message, c.Remedy)).ToList(),
                report.Offers.Select(o => new PxeOfferJson(o.Client.Name, o.Server, o.Packet.YourAddress.Equals(IPAddress.Any) ? null : o.Packet.YourAddress.ToString(), o.Packet.BootServer, o.Packet.BootFile, o.Packet.IsProxyOffer)).ToList()));
        }
        else
        {
            var table = ConsoleOutput.CreateTable("", "Point", "Constat", "Remède");
            foreach (var check in report.Checks)
            {
                table.AddTextRow(check.Status switch { PxeCheckStatus.Ok => "OK", PxeCheckStatus.Warning => "Avertissement", _ => "Erreur" }, check.Subject, check.Message, check.Remedy);
            }

            console.WriteFull(table);
        }

        return report.Succeeded ? ExitCodes.Success : ExitCodes.Error;
    }
}
