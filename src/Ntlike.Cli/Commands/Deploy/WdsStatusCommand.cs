using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Remise des fichiers de réponses aux clients non authentifiés (CVE-2026-0386).</summary>
internal enum WdsHandsFreeMode
{
    /// <summary>Valeur absente : bloquée sur un serveur à jour (avril 2026 ou ultérieur), autorisée sinon.</summary>
    NotSet,

    /// <summary>Valeur 0 : bloquée.</summary>
    Blocked,

    /// <summary>Valeur 1 : autorisée, non sûre.</summary>
    Allowed,

    /// <summary>Autre valeur.</summary>
    Unknown,
}

/// <summary>Image d'installation du serveur WDS.</summary>
internal sealed record WdsInstallImageJson(string? Group, string? Name, string? FileName, string? Version, bool? Enabled);

/// <summary>Image de démarrage du serveur WDS.</summary>
internal sealed record WdsBootImageJson(string? Name, string? FileName, string? Architecture, string? Version, bool? Enabled);

/// <summary>Programme que WDS donne aux postes d'une architecture ; <c>NoPrompt</c> sans attente de F12.</summary>
internal sealed record WdsBootProgramJson(string? Architecture, string? Program, string? NoPrompt);

/// <summary>État d'un serveur WDS en JSON.</summary>
internal sealed record WdsStatusJson
{
    public required string Server { get; init; }

    public string? System { get; init; }

    public string? Build { get; init; }

    /// <summary>Rôle WDS installé.</summary>
    public required bool Installed { get; init; }

    /// <summary>État du service <c>WDSServer</c> (<c>running</c>, <c>stopped</c>…).</summary>
    public string? Service { get; init; }

    /// <summary>Démarrage du service (<c>automatic</c>, <c>manual</c>, <c>disabled</c>).</summary>
    public string? StartType { get; init; }

    /// <summary>Dossier RemoteInstall (partage REMINST) ; absent tant que le serveur n'est pas initialisé.</summary>
    public string? RootFolder { get; init; }

    public required WdsHandsFreeMode HandsFree { get; init; }

    /// <summary>WDS occupe le port du serveur DHCP installé sur le même ordinateur.</summary>
    public required bool DhcpBlocked { get; init; }

    /// <summary>Module PowerShell WDS présent : les images sont lues.</summary>
    public required bool ModuleAvailable { get; init; }

    /// <summary>Programmes de démarrage, par architecture.</summary>
    public required IReadOnlyList<WdsBootProgramJson> BootPrograms { get; init; }

    public required IReadOnlyList<string> ImageGroups { get; init; }

    public required IReadOnlyList<WdsInstallImageJson> InstallImages { get; init; }

    public required IReadOnlyList<WdsBootImageJson> BootImages { get; init; }

    /// <summary>Échec de la lecture des images (droits insuffisants, serveur non initialisé…).</summary>
    public string? Error { get; init; }
}

/// <summary>Affiche l'état d'un serveur WDS sans rien modifier : service, dossier, mode mains libres, images.</summary>
internal sealed class WdsStatusCommand(IAnsiConsole console, IHostEnvironment host, IProcessRunner runner, IToolLocator tools) : AsyncCommand<WdsStatusCommand.Settings>
{
    private const string Marker = "NTLIKE-WDS=";

    private static readonly JsonSerializerOptions RawOptions = new() { PropertyNameCaseInsensitive = true };

    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--server <NOM>")]
        [Description("Serveur interrogé par WinRM. Par défaut : cet ordinateur.")]
        public string? Server { get; set; }

        [CommandOption("--json")]
        [Description("Sortie JSON (service, dossier, mode mains libres, programmes de démarrage, groupes et images).")]
        public bool Json { get; set; }

        public override ValidationResult Validate() => Server is not null && string.IsNullOrWhiteSpace(Server)
            ? ValidationResult.Error("--server attend le nom d'un serveur.")
            : ValidationResult.Success();
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        host.RequireWindows("L'interrogation d'un serveur WDS", "Les scripts et fichiers de réponses WDS se génèrent sur tout système : ntlike wds scripts <preset> -o <DOSSIER>.");
        var server = settings.Server?.Trim();
        var lines = await PowerShellInline.RunAsync(
            runner,
            tools.PowerShellPath,
            StatusScript(server),
            server is null ? "Lecture de l'état de WDS impossible" : $"Interrogation de {server} impossible",
            cancellationToken).ConfigureAwait(false);
        var status = Parse(lines);
        if (settings.Json)
        {
            console.WriteJson(status);
            return ExitCodes.Success;
        }

        Write(status, remote: server is not null);
        return ExitCodes.Success;
    }

    private void Write(WdsStatusJson status, bool remote)
    {
        var table = ConsoleOutput.CreatePropertyTable();
        table.AddTextRow("Serveur", status.Server);
        table.AddTextRow("Système", string.Join(", build ", new[] { status.System, status.Build }.Where(t => !string.IsNullOrWhiteSpace(t))));
        table.AddTextRow("Service WDS", status.Installed ? DescribeService(status) : "rôle non installé");
        if (status.Installed)
        {
            table.AddTextRow("Dossier RemoteInstall", status.RootFolder ?? "aucun : serveur non initialisé (wdsutil /Initialize-Server)");
        }

        table.AddTextRow("Mode mains libres", status.HandsFree switch
        {
            WdsHandsFreeMode.NotSet => "non défini : bloqué si le serveur a les mises à jour d'avril 2026 ou ultérieures",
            WdsHandsFreeMode.Blocked => "bloqué (AllowHandsFreeFunctionality = 0)",
            WdsHandsFreeMode.Allowed => "AUTORISÉ (AllowHandsFreeFunctionality = 1), non sûr",
            _ => "valeur inattendue (AllowHandsFreeFunctionality)",
        });
        if (status.BootPrograms.Count > 0)
        {
            table.AddTextRow("Programmes de démarrage", string.Join(", ", status.BootPrograms.Select(p => $"{p.Architecture} : {p.Program ?? p.NoPrompt}")));
        }

        table.AddTextRow("Groupes d'images", status.ImageGroups.Count == 0 ? "aucun" : string.Join(", ", status.ImageGroups));
        console.WriteFull(table);

        if (status.InstallImages.Count > 0)
        {
            var images = ConsoleOutput.CreateTable("Image d'installation", "Groupe", "Fichier", "Version", "État");
            foreach (var image in status.InstallImages)
            {
                images.AddTextRow(image.Name, image.Group, image.FileName, image.Version, DescribeEnabled(image.Enabled));
            }

            console.WriteFull(images);
        }

        if (status.BootImages.Count > 0)
        {
            var images = ConsoleOutput.CreateTable("Image de démarrage", "Architecture", "Fichier", "Version", "État");
            foreach (var image in status.BootImages)
            {
                images.AddTextRow(image.Name, image.Architecture, image.FileName, image.Version, DescribeEnabled(image.Enabled));
            }

            console.WriteFull(images);
        }

        if (status.HandsFree == WdsHandsFreeMode.Allowed)
        {
            console.WriteWarning("fichiers de réponses lisibles par tout le réseau local (CVE-2026-0386) : mettez AllowHandsFreeFunctionality à 0.");
        }

        if (status.DhcpBlocked)
        {
            console.WriteWarning("WDS occupe le port 67 du serveur DHCP de cet ordinateur : wdsutil /Set-Server /UseDhcpPorts:No /DhcpOption60:Yes, puis redémarrez les deux services.");
        }

        if (status.Error is not null)
        {
            console.WriteWarning($"images non lues : {status.Error}" + (remote || host.Elevation.IsElevated ? string.Empty : " (relancez en tant qu'administrateur)"));
        }
        else if (status is { Installed: true, ModuleAvailable: false })
        {
            console.WriteNote("Images non lues : Install-WindowsFeature WDS -IncludeManagementTools.");
        }
    }

    private static string DescribeService(WdsStatusJson status)
    {
        var state = status.Service switch
        {
            "running" => "démarré",
            "stopped" => "arrêté",
            null => "état inconnu",
            _ => status.Service,
        };
        var start = status.StartType switch
        {
            "automatic" => "démarrage automatique",
            "manual" => "démarrage manuel",
            "disabled" => "désactivé",
            _ => null,
        };
        return start is null ? state : $"{state} ({start})";
    }

    private static string? DescribeEnabled(bool? enabled) => enabled switch
    {
        true => "active",
        false => "désactivée",
        null => null,
    };

    /// <summary>Interprète la réponse du script (<see cref="StatusScript"/>).</summary>
    /// <exception cref="CliException">Réponse absente ou illisible.</exception>
    internal static WdsStatusJson Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var encoded = lines.FirstOrDefault(l => l.StartsWith(Marker, StringComparison.Ordinal))?[Marker.Length..];
        RawStatus? raw = null;
        try
        {
            raw = encoded is null ? null : JsonSerializer.Deserialize<RawStatus>(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)), RawOptions);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            // Traité comme une réponse absente.
        }

        if (raw is null)
        {
            throw new CliException(ExitCodes.ExecutionFailed, "La réponse de PowerShell sur l'état de WDS est illisible.");
        }

        return new WdsStatusJson
        {
            Server = raw.Computer ?? string.Empty,
            System = raw.System,
            Build = raw.Build,
            Installed = raw.Installed,
            Service = raw.Service?.ToLowerInvariant(),
            StartType = raw.StartType?.ToLowerInvariant(),
            RootFolder = raw.RootFolder,
            HandsFree = raw.HandsFree?.Trim() switch
            {
                null or "" => WdsHandsFreeMode.NotSet,
                "0" => WdsHandsFreeMode.Blocked,
                "1" => WdsHandsFreeMode.Allowed,
                _ => WdsHandsFreeMode.Unknown,
            },
            DhcpBlocked = raw is { Installed: true, RootFolder: not null, DhcpServer: true, UseDhcpPorts: not "0" },
            ModuleAvailable = raw.Module,
            BootPrograms = (raw.BootPrograms ?? []).Select(p => new WdsBootProgramJson(p.Architecture, p.Program, p.NoPrompt)).ToList(),
            ImageGroups = raw.Groups ?? [],
            InstallImages = (raw.InstallImages ?? []).Select(i => new WdsInstallImageJson(i.Group, i.Name, i.FileName, i.Version, ReadBoolean(i.Enabled))).ToList(),
            BootImages = (raw.BootImages ?? []).Select(i => new WdsBootImageJson(i.Name, i.FileName, i.Architecture, i.Version, ReadBoolean(i.Enabled))).ToList(),
            Error = string.IsNullOrWhiteSpace(raw.Error) ? null : raw.Error.Trim(),
        };
    }

    private static bool? ReadBoolean(string? text) => bool.TryParse(text, out var value) ? value : null;

    /// <summary>
    /// Script de lecture (aucune modification). La réponse est un JSON encodé en base64 : ni la page de codes de la console
    /// ni la largeur de la sortie ne peuvent l'altérer. Les noms de propriétés des images varient selon la version du module.
    /// </summary>
    internal static string StatusScript(string? server)
    {
        const string query = """
            $query = {
                $ErrorActionPreference = 'Stop'
                function Read-Value($Item, [string[]]$Names) {
                    foreach ($name in $Names) {
                        $property = $Item.PSObject.Properties[$name]
                        if ($property -and $null -ne $property.Value -and [string]$property.Value -ne '') { return [string]$property.Value }
                    }
                    return $null
                }
                $status = @{ computer = [string]$env:COMPUTERNAME; module = $false; bootPrograms = @(); groups = @(); installImages = @(); bootImages = @() }
                $windows = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
                $status.system = [string]$windows.ProductName
                $status.build = [string]$windows.CurrentBuildNumber + '.' + [string]$windows.UBR
                $service = Get-Service -Name 'WDSServer' -ErrorAction SilentlyContinue
                $status.installed = $null -ne $service
                if ($service) {
                    $status.service = [string]$service.Status
                    $status.startType = Read-Value $service @('StartType')
                }
                $tftp = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSTFTP' -ErrorAction SilentlyContinue
                if ($tftp) { $status.rootFolder = Read-Value $tftp @('RootFolder') }
                $unattend = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WdsServer\Providers\WdsImgSrv\Unattend' -ErrorAction SilentlyContinue
                if ($unattend) { $status.handsFree = Read-Value $unattend @('AllowHandsFreeFunctionality') }
                $status.dhcpServer = $null -ne (Get-Service -Name 'DHCPServer' -ErrorAction SilentlyContinue)
                $pxe = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE' -ErrorAction SilentlyContinue
                if ($pxe) { $status.useDhcpPorts = Read-Value $pxe @('UseDHCPPorts') }
                $programs = 'HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers\WDSPXE\Providers\BINLSVC\BootPrograms'
                $status.bootPrograms = @(foreach ($key in @(Get-ChildItem -LiteralPath $programs -ErrorAction SilentlyContinue)) {
                    $values = Get-ItemProperty -LiteralPath ($programs + '\' + $key.PSChildName)
                    if ($values -and (Read-Value $values @('Default', '.n12'))) {
                        @{ architecture = [string]$key.PSChildName; program = Read-Value $values @('Default'); noPrompt = Read-Value $values @('.n12') }
                    }
                })
                if (Get-Command -Name 'Get-WdsInstallImage' -ErrorAction SilentlyContinue) {
                    $status.module = $true
                    try {
                        $status.groups = @(Get-WdsInstallImageGroup | ForEach-Object { Read-Value $_ @('Name', 'ImageGroupName', 'ImageGroup') } | Where-Object { $_ })
                        $status.installImages = @(foreach ($group in $status.groups) {
                            foreach ($image in @(Get-WdsInstallImage -ImageGroup $group)) {
                                @{
                                    group = $group
                                    name = Read-Value $image @('Name', 'ImageName')
                                    fileName = Read-Value $image @('FileName')
                                    version = Read-Value $image @('Version')
                                    enabled = Read-Value $image @('Enabled')
                                }
                            }
                        })
                        $status.bootImages = @(foreach ($image in @(Get-WdsBootImage)) {
                            @{
                                name = Read-Value $image @('Name', 'ImageName')
                                fileName = Read-Value $image @('FileName')
                                architecture = Read-Value $image @('Architecture')
                                version = Read-Value $image @('Version')
                                enabled = Read-Value $image @('Enabled')
                            }
                        })
                    }
                    catch { $status.error = [string]$_.Exception.Message }
                }
                $status | ConvertTo-Json -Depth 4 -Compress
            }
            """;
        var call = server is null ? "& $query" : $"Invoke-Command -ComputerName {PowerShellInline.Quote(server)} -ScriptBlock $query";
        return $$"""
            {{query}}
            $json = {{call}}
            [Console]::Out.WriteLine('{{Marker}}' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$json)))
            """;
    }

    private sealed class RawStatus
    {
        public string? Computer { get; set; }

        public string? System { get; set; }

        public string? Build { get; set; }

        public bool Installed { get; set; }

        public string? Service { get; set; }

        public string? StartType { get; set; }

        public string? RootFolder { get; set; }

        public string? HandsFree { get; set; }

        public bool DhcpServer { get; set; }

        public string? UseDhcpPorts { get; set; }

        public bool Module { get; set; }

        public List<RawProgram>? BootPrograms { get; set; }

        public List<string>? Groups { get; set; }

        public List<RawImage>? InstallImages { get; set; }

        public List<RawImage>? BootImages { get; set; }

        public string? Error { get; set; }
    }

    private sealed class RawProgram
    {
        public string? Architecture { get; set; }

        public string? Program { get; set; }

        public string? NoPrompt { get; set; }
    }

    private sealed class RawImage
    {
        public string? Group { get; set; }

        public string? Name { get; set; }

        public string? FileName { get; set; }

        public string? Architecture { get; set; }

        public string? Version { get; set; }

        public string? Enabled { get; set; }
    }
}
