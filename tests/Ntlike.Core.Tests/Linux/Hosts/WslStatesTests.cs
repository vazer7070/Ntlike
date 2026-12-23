using System.Text;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Linux.Hosts;

public sealed class WslStatesTests
{
    /// <summary>Windows 11 neuf : virtualisation ouverte dans le microprogramme, rien d'activé.</summary>
    private static readonly WslFacts Fresh = new() { Program = @"C:\Windows\System32\wsl.exe", Build = 26100 };

    private static readonly WslVirtualization Open = new(false, false, true, "Ordinateur");

    private static readonly WslFacts Installed = Fresh with { PackageVersion = "2.6.3.0" };

    private static readonly WslVirtualization Running = new(true, true, false, "Ordinateur");

    private static readonly WslDistribution Ours = new("NTLike", @"C:\x", 2);

    public static TheoryData<string, WslFacts, WslVirtualization, LinuxHostState> Cases => new()
    {
        { "neuf", Fresh, Open, LinuxHostState.WslMissing },
        { "neuf avec Hyper-V", Fresh, Open with { HypervisorPresent = true, FirmwareEnabled = false }, LinuxHostState.WslMissing },
        { "virtualisation fermée", Fresh, Open with { FirmwareEnabled = false }, LinuxHostState.VirtualizationOff },
        { "plateforme désactivée", Installed, Open, LinuxHostState.PlatformOff },
        { "avant le redémarrage", Installed, Open with { PlatformEnabled = true }, LinuxHostState.RestartPending },
        { "activée, virtualisation fermée", Installed, Open with { PlatformEnabled = true, FirmwareEnabled = false }, LinuxHostState.VirtualizationOff },
        { "sans distribution", Installed, Running, LinuxHostState.DistributionMissing },
        { "autre distribution", Installed with { Distributions = [Ours with { Name = "Ubuntu" }] }, Running, LinuxHostState.DistributionMissing },
        { "WSL 1", Installed with { Distributions = [Ours with { Version = 1 }] }, Running, LinuxHostState.DistributionBroken },
        { "prêt", Installed with { Distributions = [Ours] }, Running, LinuxHostState.Ready },
        { "stratégie", Installed with { Distributions = [Ours], IsForbidden = true }, Running, LinuxHostState.ForbiddenByPolicy },
        { "Server 2019", Fresh with { Build = 17763 }, Open, LinuxHostState.WindowsTooOld },
        { "SYSTEM", Installed with { Distributions = [Ours], IsSystemAccount = true }, Running, LinuxHostState.SystemAccount },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void State_comes_from_the_facts(string name, WslFacts facts, WslVirtualization virtualization, LinuxHostState expected)
    {
        Assert.NotEmpty(name);
        Assert.Equal(expected, WslStates.Resolve(facts, virtualization, "NTLike"));
    }

    [Theory]
    [InlineData("Code d'erreur : Wsl/Service/CreateInstance/CreateVm/HCS/HCS_E_HYPERV_NOT_INSTALLED", "Wsl/Service/CreateInstance/CreateVm/HCS/HCS_E_HYPERV_NOT_INSTALLED", LinuxHostState.VirtualizationOff)]
    [InlineData("Fehlercode: 0x80370102.", "0x80370102", LinuxHostState.VirtualizationOff)]
    [InlineData("Error code: Wsl/Service/WSL_E_DISTRO_NOT_FOUND", "Wsl/Service/WSL_E_DISTRO_NOT_FOUND", LinuxHostState.DistributionMissing)]
    [InlineData("L'opération a réussi.", null, null)]
    public void Only_codes_are_read_in_translated_texts(string text, string? code, LinuxHostState? state)
    {
        Assert.Equal(code, WslText.ErrorCode(text));
        Assert.Equal(state, WslStates.FromCode(code));
        Assert.Equal(text, WslText.Decode(Encoding.Unicode.GetBytes(text)));
        Assert.Equal(text, WslText.Decode(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Every_state_has_a_short_sentence()
    {
        Assert.All(Enum.GetValues<LinuxHostState>(), s => Assert.InRange(LinuxHostStates.Message(s).Length, 3, 80));
    }

    [Theory]
    [InlineData(true, true, LinuxHostKind.Wsl)]
    [InlineData(false, true, LinuxHostKind.Ssh)]
    [InlineData(false, false, LinuxHostKind.Wsl)]
    public void Automatic_choice_prefers_a_ready_distribution(bool ready, bool ssh, LinuxHostKind expected)
    {
        var settings = new LinuxHostSettings();
        settings.Ssh.Host = ssh ? "srv" : null;
        var hosts = new LinuxHostSelector(new Machine(ready ? Installed with { Distributions = [Ours] } : Installed), SecretResolver.Basic, () => settings);

        Assert.Equal(expected, hosts.Kind);
        settings.Host = LinuxHostKind.Ssh;
        Assert.Equal(LinuxHostKind.Ssh, hosts.Kind);
    }

    [Fact]
    public void Local_computer_is_chosen_on_linux()
    {
        var hosts = new LinuxHostSelector(new NoWslMachine(), SecretResolver.Basic, () => new LinuxHostSettings());

        Assert.Equal(OperatingSystem.IsLinux() ? LinuxHostKind.Local : LinuxHostKind.Wsl, hosts.Kind);
    }

    private sealed class Machine(WslFacts facts) : IWslMachine
    {
        public WslFacts Read() => facts;

        public Task<WslVirtualization> ReadVirtualizationAsync(CancellationToken cancellationToken) => Task.FromResult(Running);

        public Task<int> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken) => Task.FromResult(0);
    }
}
