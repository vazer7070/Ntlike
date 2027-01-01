using System.Globalization;
using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Pxe;

/// <summary>Configurations DHCP du démarrage réseau (<c>deployment.pxe</c>), écrites dans <c>{output}\PXE</c>.</summary>
public static class PxePlanner
{
    public static IEnumerable<PlanStep> CreateArtifacts(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Preset.Deployment.Pxe;
        if (!options.Enabled || PxeSettings.FromPreset(context.Preset) is not { } settings)
        {
            return [];
        }

        var directory = DeploymentLayout.PxeDirectory(context.Layout);
        var files = Files(settings, options.DhcpServers);
        if (files.Count == 0)
        {
            return [];
        }

        var actions = new List<PlanAction> { new CreateDirectoryAction(directory) { Description = "Dossier des configurations DHCP" } };
        var unresolved = new List<string>();
        foreach (var file in files)
        {
            var path = WinPath.Combine(directory, file.Name);
            actions.Add(new WriteTextFileAction(path, file.Content)
            {
                Encoding = file.Name.EndsWith(".ps1", StringComparison.Ordinal) ? TextFileEncoding.Utf8Bom : TextFileEncoding.Utf8,
                Description = file.Description,
            });
            if (file.Content.Contains(PxeSettings.ServerPlaceholder, StringComparison.Ordinal))
            {
                unresolved.Add(path);
            }
        }

        if (unresolved.Count > 0)
        {
            actions.Add(new PowerShellAction(ResolveScript(settings, unresolved)) { Description = $"Adresse de {settings.Server}", AllowFailure = true });
        }

        var steps = new List<PlanStep>
        {
            new()
            {
                Id = context.StepId("pxe-dhcp"),
                Title = options.DhcpServers == DhcpServerKinds.Wds ? "PXE : scripts pour WDS" : "PXE : configurations DHCP",
                Phase = PlanPhase.Artifacts,
                Actions = actions,
            },
        };
        steps.AddRange(ProgramSteps(context, settings, null, null));
        return steps;
    }

    /// <summary>Étape qui réunit les programmes iPXE pour WDS (<c>ntlike pxe files</c>) ; vide si WDS n'est pas choisi ou n'a rien à servir.</summary>
    /// <param name="context">Contexte.</param>
    /// <param name="settings">Paramètres.</param>
    /// <param name="source">Origine, au lieu de celle du preset.</param>
    /// <param name="folder">Dossier, au lieu de <c>{output}\PXE\ipxe</c>.</param>
    public static IReadOnlyList<PlanStep> ProgramSteps(PlanContext context, PxeSettings settings, string? source, string? folder)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(settings);
        var files = IpxePrograms.Files(settings.BootFiles, settings.Wds is { HasWindows: true });
        if ((folder is null && !context.Preset.Deployment.Pxe.DhcpServers.HasFlag(DhcpServerKinds.Wds)) || files.Count == 0)
        {
            return [];
        }

        source ??= settings.Wds?.Source is { } chosen ? context.ExpandTokens(chosen) : null;
        folder ??= WinPath.Combine(DeploymentLayout.PxeDirectory(context.Layout), DeploymentLayout.PxeProgramsFolder);
        return
        [
            new PlanStep
            {
                Id = context.StepId("pxe-ipxe"),
                Title = "PXE : programmes iPXE",
                Phase = PlanPhase.Artifacts,
                OnFailure = FailurePolicy.Continue,
                Actions = [new CollectIpxeProgramsAction(files, source, folder) { Work = WinPath.Combine(context.Layout.TempDirectory, "ipxe") }],
            },
        ];
    }

    /// <summary>Fichiers à écrire pour les serveurs DHCP choisis.</summary>
    /// <param name="settings">Paramètres.</param>
    /// <param name="servers">Serveurs DHCP.</param>
    public static IReadOnlyList<PxeFile> Files(PxeSettings settings, DhcpServerKinds servers)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var files = new List<PxeFile>();
        if (servers.HasFlag(DhcpServerKinds.Windows))
        {
            files.Add(new PxeFile(DeploymentLayout.PxeWindowsScriptFileName, WindowsScript(settings), "DHCP de Windows Server"));
        }

        if (servers.HasFlag(DhcpServerKinds.Isc))
        {
            files.Add(PxeConfigurations.IscConfiguration(settings) is { } complete
                ? new PxeFile("dhcpd.conf", Commented("/etc/dhcp/dhcpd.conf ; contrôle : dhcpd -t -cf dhcpd.conf", complete), "ISC dhcpd")
                : new PxeFile("dhcpd-pxe.conf", Commented("dhcpd.conf, global ou dans un bloc subnet : include \"/etc/dhcp/dhcpd-pxe.conf\";", PxeConfigurations.IscInclude(settings)), "ISC dhcpd"));
        }

        if (servers.HasFlag(DhcpServerKinds.Kea))
        {
            files.Add(PxeConfigurations.KeaConfiguration(settings) is { } complete
                ? new PxeFile("kea-dhcp4.conf", complete, "Kea DHCPv4")
                : new PxeFile("kea-client-classes.json", Commented("kea-dhcp4.conf, dans Dhcp4 : \"client-classes\": <?include \"/etc/kea/kea-client-classes.json\"?>", PxeConfigurations.KeaClientClasses(settings)), "Kea DHCPv4"));
        }

        if (servers.HasFlag(DhcpServerKinds.DnsmasqProxy))
        {
            files.Add(new PxeFile(DeploymentLayout.PxeDnsmasqFileName, Commented("/etc/dnsmasq.d ; le serveur DHCP du réseau reste inchangé", PxeConfigurations.DnsmasqProxy(settings)), "dnsmasq en proxyDHCP"));
        }

        if (servers.HasFlag(DhcpServerKinds.Wds) && settings.Wds is { } wds)
        {
            files.Add(new PxeFile(DeploymentLayout.PxeWdsScriptFileName, PxeWds.ServerScript(settings, wds), "WDS"));
            files.Add(new PxeFile(DeploymentLayout.PxeAutoexecFileName, PxeWds.Autoexec(settings, wds), "iPXE démarré par WDS"));
        }

        return files;
    }

    /// <summary>Script Windows PowerShell 5.1 du rôle DHCP.</summary>
    internal static string WindowsScript(PxeSettings settings)
    {
        var clients = new StringBuilder();
        foreach (var type in PxeClientType.All)
        {
            if (settings.BootFiles.For(type.Kind) is not { } file)
            {
                continue;
            }

            foreach (var architecture in type.Architectures)
            {
                AppendClient(clients, type, architecture, file, http: false);
            }

            if (settings.HttpBootUrl is not null && type.HttpArchitecture is { } http)
            {
                AppendClient(clients, type, http, PxeConfigurations.HttpUrl(settings, type), http: true);
            }
        }

        var script = ScriptText.Render("Pxe-WindowsDhcp.ps1", new Dictionary<string, string>
        {
            ["HEADER"] = ScriptText.GeneratedHeader(),
            ["SERVER"] = ScriptText.PsQuote(settings.Server),
            ["SCOPES"] = settings.Network is { } network ? ScriptText.PsQuote(network.Network.ToString()) : string.Empty,
            ["CLIENTS"] = clients.ToString().TrimEnd('\n'),
            ["IPXE"] = ScriptText.PsQuote(settings.BootFiles.Ipxe ?? string.Empty),
        });
        return ScriptText.Crlf(script);
    }

    private static void AppendClient(StringBuilder text, PxeClientType type, int architecture, string file, bool http)
    {
        var number = architecture.ToString("D5", CultureInfo.InvariantCulture);
        text.Append(CultureInfo.InvariantCulture, $"    @{{ Class = 'NTLike PXE {(http ? "HTTP " : string.Empty)}Arch {number}'; Data = '{PxeClientType.VendorClass(architecture, http)}'; ");
        text.Append(CultureInfo.InvariantCulture, $"Policy = 'NTLike PXE - {type.Name}{(http ? " HTTP" : string.Empty)} ({number})'; File = {ScriptText.PsQuote(file)}; Http = {ScriptText.PsBool(http)} }}\n");
    }

    private static string Commented(string usage, string content) => $"# {ScriptText.GeneratedHeader()}\n# {usage}\n{content}";

    /// <summary>Remplace dans les fichiers écrits le nom du serveur par son adresse, connue seulement au moment de la construction.</summary>
    private static string ResolveScript(PxeSettings settings, IReadOnlyList<string> paths)
    {
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $name = {{ScriptText.PsQuote(settings.Server)}}
            $mask = [System.Net.IPAddress]::Parse('{{settings.Mask}}').GetAddressBytes()
            $address = $null
            try {
                $address = @([System.Net.Dns]::GetHostAddresses($name) | Where-Object { $_.AddressFamily -eq 'InterNetwork' })[0]
            }
            catch {
                $address = $null
            }

            if ($null -eq $address) {
                Write-Warning ('Nom non résolu : ' + $name + '. Remplacez {{PxeSettings.ServerPlaceholder}} dans le dossier PXE.')
                return
            }

            $bytes = $address.GetAddressBytes()
            $network = (0..3 | ForEach-Object { $bytes[$_] -band $mask[$_] }) -join '.'
            foreach ($path in @({{string.Join(", ", paths.Select(ScriptText.PsQuote))}})) {
                $text = [System.IO.File]::ReadAllText($path)
                $text = $text.Replace('{{PxeSettings.ServerPlaceholder}}', $address.ToString()).Replace('{{PxeSettings.NetworkPlaceholder}}', $network)
                [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
            }
            """;
        return ScriptText.Crlf(script);
    }
}

/// <summary>Fichier de configuration généré.</summary>
/// <param name="Name">Nom dans <c>{output}\PXE</c>.</param>
/// <param name="Content">Contenu.</param>
/// <param name="Description">Serveur DHCP concerné.</param>
public sealed record PxeFile(string Name, string Content, string Description);
