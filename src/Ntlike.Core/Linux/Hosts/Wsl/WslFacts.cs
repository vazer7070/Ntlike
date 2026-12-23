namespace Ntlike.Core.Linux.Hosts.Wsl;

/// <summary>Distribution WSL de l'utilisateur.</summary>
/// <param name="Name">Nom.</param>
/// <param name="Directory">Dossier Windows de son disque.</param>
/// <param name="Version">1 ou 2.</param>
public sealed record WslDistribution(string Name, string? Directory, int Version)
{
    /// <summary>Fichier du disque virtuel.</summary>
    public string DiskFile { get; init; } = "ext4.vhdx";
}

/// <summary>Ce que Windows dit de WSL, sans rien lancer : registre et identité du processus.</summary>
public sealed record WslFacts
{
    /// <summary>Chemin de <c>wsl.exe</c> ; null s'il est absent.</summary>
    public string? Program { get; init; }

    public bool IsSystemAccount { get; init; }

    public bool IsElevated { get; init; }

    public int Build { get; init; }

    /// <summary>WSL interdit par une stratégie.</summary>
    public bool IsForbidden { get; init; }

    /// <summary>Version du paquet WSL ; null s'il est absent ou s'il n'y a que la version livrée dans Windows.</summary>
    public string? PackageVersion { get; init; }

    /// <summary>Windows attend un redémarrage pour finir une installation de composant.</summary>
    public bool RestartPending { get; init; }

    public IReadOnlyList<WslDistribution> Distributions { get; init; } = [];
}

/// <summary>Virtualisation, lue par CIM : une seconde environ.</summary>
/// <param name="PlatformEnabled">Composant « Plateforme de machine virtuelle » ; null s'il n'a pas pu être lu.</param>
/// <param name="HypervisorPresent">Un hyperviseur tourne.</param>
/// <param name="FirmwareEnabled">Virtualisation ouverte dans le microprogramme ; toujours faux quand un hyperviseur tourne.</param>
/// <param name="Machine">Modèle de l'ordinateur ou de la machine virtuelle.</param>
public sealed record WslVirtualization(bool? PlatformEnabled, bool HypervisorPresent, bool FirmwareEnabled, string? Machine);

/// <summary>Windows, vu par ce qui installe et surveille WSL. Les tests le remplacent.</summary>
public interface IWslMachine
{
    WslFacts Read();

    Task<WslVirtualization> ReadVirtualizationAsync(CancellationToken cancellationToken);

    /// <summary>Exécute un programme avec les droits d'administrateur, demandés à l'utilisateur s'ils manquent ; rend son code de sortie.</summary>
    /// <exception cref="LinuxHostException">Droits refusés (<see cref="LinuxHostState.RightsMissing"/>).</exception>
    Task<int> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Machine sans WSL (NTLike hors de Windows).</summary>
public sealed class NoWslMachine : IWslMachine
{
    public WslFacts Read() => new();

    public Task<WslVirtualization> ReadVirtualizationAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new WslVirtualization(null, false, false, null));

    public Task<int> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        throw new LinuxHostException(LinuxHostStates.Message(LinuxHostState.WrongSystem)) { State = LinuxHostState.WrongSystem };
}

/// <summary>État de WSL d'après ces lectures, jamais d'après les textes de <c>wsl.exe</c>, qui sont traduits.</summary>
public static class WslStates
{
    /// <summary>Premier Windows où WSL 2 existe.</summary>
    public const int MinimumBuild = 19041;

    /// <summary>État, sans la virtualisation : ce qui suffit quand la distribution existe déjà.</summary>
    public static LinuxHostState Resolve(WslFacts facts, string distribution)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.IsSystemAccount)
        {
            return LinuxHostState.SystemAccount;
        }

        if (facts.IsForbidden)
        {
            return LinuxHostState.ForbiddenByPolicy;
        }

        if (facts.Build is > 0 and < MinimumBuild)
        {
            return LinuxHostState.WindowsTooOld;
        }

        if (facts.PackageVersion is null)
        {
            return LinuxHostState.WslMissing;
        }

        return Find(facts, distribution) switch
        {
            null => LinuxHostState.DistributionMissing,
            { Version: 1 } => LinuxHostState.DistributionBroken,
            _ => LinuxHostState.Ready,
        };
    }

    /// <summary>État complet.</summary>
    public static LinuxHostState Resolve(WslFacts facts, WslVirtualization virtualization, string distribution)
    {
        ArgumentNullException.ThrowIfNull(virtualization);
        var state = Resolve(facts, distribution);
        if (state is LinuxHostState.SystemAccount or LinuxHostState.ForbiddenByPolicy or LinuxHostState.WindowsTooOld)
        {
            return state;
        }

        if (!virtualization.HypervisorPresent)
        {
            // Sans hyperviseur actif, le processeur dit si la virtualisation est ouverte dans le microprogramme.
            if (!virtualization.FirmwareEnabled && !(virtualization.PlatformEnabled == true && facts.RestartPending))
            {
                return LinuxHostState.VirtualizationOff;
            }

            if (virtualization.PlatformEnabled == true)
            {
                return LinuxHostState.RestartPending;
            }
        }

        return virtualization.PlatformEnabled switch
        {
            _ when state == LinuxHostState.WslMissing => state,
            false => LinuxHostState.PlatformOff,
            _ => state,
        };
    }

    public static WslDistribution? Find(WslFacts facts, string distribution)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Distributions.FirstOrDefault(d => string.Equals(d.Name, distribution, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>État que désigne le code d'un échec de <c>wsl.exe</c>, ou null.</summary>
    public static LinuxHostState? FromCode(string? code) => code switch
    {
        null => null,
        _ when Has(code, "WSL_E_DISTRO_NOT_FOUND") => LinuxHostState.DistributionMissing,
        _ when Has(code, "HCS_E_HYPERV_NOT_INSTALLED") || Has(code, "0x80370102") => LinuxHostState.VirtualizationOff,
        _ when Has(code, "0x80370114") => LinuxHostState.PlatformOff,
        _ when Has(code, "0x8007019e") || Has(code, "WSL_E_WSL_OPTIONAL_COMPONENT_REQUIRED") => LinuxHostState.WslMissing,
        _ when Has(code, "0x800704ec") || Has(code, "ACCESS_DISABLED_BY_POLICY") => LinuxHostState.ForbiddenByPolicy,
        _ when Has(code, "REBOOT_REQUIRED") || Has(code, "0x80070bc2") || Has(code, "0x80070bca") => LinuxHostState.RestartPending,
        _ => null,
    };

    private static bool Has(string code, string part) => code.Contains(part, StringComparison.OrdinalIgnoreCase);
}
