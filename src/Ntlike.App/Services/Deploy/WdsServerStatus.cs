using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ntlike.App.Services.Deploy;

/// <summary>Remise des fichiers de réponses aux clients non authentifiés (<c>AllowHandsFreeFunctionality</c>, CVE-2026-0386).</summary>
public enum WdsHandsFree
{
    /// <summary>Valeur absente : bloquée sur un serveur à jour (avril 2026 ou ultérieur), autorisée sinon.</summary>
    NotSet,

    /// <summary>Valeur 0.</summary>
    Blocked,

    /// <summary>Valeur 1 : non sûre.</summary>
    Allowed,

    /// <summary>Autre valeur.</summary>
    Unknown,
}

/// <summary>Image d'installation ou de démarrage du serveur.</summary>
/// <param name="Group">Groupe d'une image d'installation ; null pour une image de démarrage.</param>
/// <param name="Architecture">Architecture au format de wdsutil (<c>x64</c>…), ou null si elle est inconnue.</param>
public sealed record WdsServerImage(string? Group, string Name, string? FileName, string? Architecture, string? Version, bool? Enabled)
{
    public bool IsBoot => Group is null;
}

/// <summary>État d'un serveur WDS, lu à la demande.</summary>
public sealed record WdsServerStatus
{
    /// <summary>Nom NetBIOS de l'ordinateur interrogé.</summary>
    public string Computer { get; init; } = string.Empty;

    public string? System { get; init; }

    public string? Build { get; init; }

    /// <summary>Rôle WDS installé.</summary>
    public bool Installed { get; init; }

    /// <summary>État du service <c>WDSServer</c> (<c>Running</c>, <c>Stopped</c>…).</summary>
    public string? Service { get; init; }

    public string? StartType { get; init; }

    /// <summary>Dossier RemoteInstall ; null tant que le serveur n'est pas initialisé.</summary>
    public string? RootFolder { get; init; }

    public WdsHandsFree HandsFree { get; init; }

    /// <summary>Service DHCP installé sur le même serveur.</summary>
    public bool HasDhcpServer { get; init; }

    /// <summary>WDS écoute le port 67 (<c>UseDHCPPorts</c>, oui par défaut) : un serveur DHCP du même ordinateur ne répond plus aux postes.</summary>
    public bool ListensOnDhcpPort { get; init; }

    public bool BlocksDhcpServer => Installed && RootFolder is not null && HasDhcpServer && ListensOnDhcpPort;

    /// <summary>Module PowerShell WDS présent : les images ont pu être demandées.</summary>
    public bool ModuleAvailable { get; init; }

    public IReadOnlyList<string> Groups { get; init; } = [];

    public IReadOnlyList<WdsServerImage> InstallImages { get; init; } = [];

    public IReadOnlyList<WdsServerImage> BootImages { get; init; } = [];

    /// <summary>Échec de la lecture des images.</summary>
    public string? Error { get; init; }

    public bool IsRunning => string.Equals(Service, "Running", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lit le JSON écrit par le script d'état.</summary>
    /// <exception cref="JsonException">Réponse illisible.</exception>
    internal static WdsServerStatus Parse(string json)
    {
        var raw = JsonSerializer.Deserialize<Raw>(json, RawOptions) ?? throw new JsonException("Réponse vide.");
        return new WdsServerStatus
        {
            Computer = raw.Computer ?? string.Empty,
            System = raw.System,
            Build = raw.Build,
            Installed = raw.Installed,
            Service = raw.Service,
            StartType = raw.StartType,
            RootFolder = raw.RootFolder,
            HandsFree = raw.HandsFree switch
            {
                null or "" => WdsHandsFree.NotSet,
                "0" => WdsHandsFree.Blocked,
                "1" => WdsHandsFree.Allowed,
                _ => WdsHandsFree.Unknown,
            },
            HasDhcpServer = raw.DhcpServer,
            ListensOnDhcpPort = raw.UseDhcpPorts != "0",
            ModuleAvailable = raw.Module,
            Groups = raw.Groups ?? [],
            InstallImages = (raw.InstallImages ?? []).Select(i => Image(i, i.Group ?? string.Empty)).ToList(),
            BootImages = (raw.BootImages ?? []).Select(i => Image(i, null)).ToList(),
            Error = raw.Error,
        };
    }

    private static WdsServerImage Image(RawImage raw, string? group) => new(
        group,
        raw.Name ?? raw.FileName ?? string.Empty,
        raw.FileName,
        ArchitectureOf(raw.Architecture),
        raw.Version,
        bool.TryParse(raw.Enabled, out var enabled) ? enabled : null);

    /// <summary>Le module rend un nom (<c>X64</c>) ou, selon la version, le numéro <c>PROCESSOR_ARCHITECTURE</c>.</summary>
    private static string? ArchitectureOf(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "0" => "x86",
        "5" => "arm",
        "6" => "ia64",
        "9" or "amd64" => "x64",
        "12" => "arm64",
        var name => name,
    };

    private static readonly JsonSerializerOptions RawOptions = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };

    private sealed class Raw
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

        public List<string>? Groups { get; set; }

        public List<RawImage>? InstallImages { get; set; }

        public List<RawImage>? BootImages { get; set; }

        public string? Error { get; set; }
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
