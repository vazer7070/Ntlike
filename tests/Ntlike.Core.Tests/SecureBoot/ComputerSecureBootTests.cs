using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Tests.Deployment.Reports;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.SecureBoot;

/// <summary>Secure Boot d'un ordinateur : le script lit de vraies listes de signatures, données par des doublures de Windows.</summary>
public sealed class ComputerSecureBootTests
{
    /// <summary>Doublures des commandes de Windows ; les variables du micrologiciel sont des fichiers.</summary>
    internal const string Doubles = """
        function Get-SecureBootUEFI {
            [CmdletBinding()] param([string]$Name)
            $file = Join-Path $TestRoot ($Name + '.bin')
            if (-not [System.IO.File]::Exists($file)) { throw 'Variable absente' }
            return [pscustomobject]@{ Name = $Name; Bytes = [System.IO.File]::ReadAllBytes($file) }
        }
        function Get-ItemProperty {
            [CmdletBinding()] param([string]$LiteralPath, [string]$Name)
            $entry = $TestWindows.registry.PSObject.Properties[($LiteralPath -replace '^.*\\', '') + '|' + $Name]
            if (-not $entry) { throw 'Valeur absente' }
            return [pscustomobject]@{ $Name = $entry.Value }
        }
        function Get-WinEvent {
            [CmdletBinding()] param($FilterHashtable, $MaxEvents)
            foreach ($id in 1801, 1036, 1801, 1795) { [pscustomobject]@{ Id = $id; TimeCreated = [datetime]('2026-12-0' + (1 + ($id % 7))) } }
        }
        function Get-ScheduledTask { [CmdletBinding()] param($TaskPath, $TaskName) return [pscustomobject]@{ State = 'Ready' } }
        """;

    /// <summary>La date d'un événement et celle du micrologiciel ne dépendent ni du séparateur de l'heure, ni du calendrier de la région.</summary>
    [UnixPowerShellTheory]
    [InlineData("fr-FR")]
    [InlineData("fi-FI")]
    [InlineData("th-TH")]
    public void Dates_are_the_same_in_every_region(string culture)
    {
        var region = "\n[System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo('" + culture + "')";
        var bios = "\nfunction Get-CimInstance { [CmdletBinding()] param($ClassName, $OperationTimeoutSec) [pscustomobject]@{ SMBIOSBIOSVersion = 'N2XET42W'; ReleaseDate = [datetime]'2026-03-09' } }";
        using var computer = new ReportSandbox(new Preset { Name = "Postes" }, Doubles + bios + region).Done();
        Variable(computer, "db", Microsoft(BootAuthority.WindowsPca2011));

        var state = computer.Report().SecureBoot;

        Assert.NotNull(state);
        Assert.Equal(["2026-12-01", "2026-12-04", "2026-12-03"], state.Events.OrderBy(e => e.Id).Select(e => e.Date!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal("N2XET42W 2026-03-09", state.Firmware);
    }

    [UnixPowerShellFact]
    public void Report_reads_the_databases_like_the_core()
    {
        using var computer = new ReportSandbox(new Preset { Name = "Postes" }, Doubles).Done();
        computer.Registry["Servicing|UEFICA2023Status"] = "InProgress";
        computer.Registry["Servicing|UEFICA2023Error"] = 2;
        computer.Registry["Servicing|UEFICA2023ErrorEvent"] = 1795;
        computer.Registry["SecureBoot|AvailableUpdates"] = 0x5104;
        Variable(computer, "PK", TestSignatureList.Certificates(TestBoot.Site.Certificate));
        Variable(computer, "KEK", Microsoft(BootAuthority.MicrosoftKek2011, BootAuthority.MicrosoftKek2023));
        Variable(computer, "db", [.. Microsoft(BootAuthority.WindowsPca2011), .. Microsoft(BootAuthority.WindowsUefiCa2023, BootAuthority.MicrosoftUefiCa2011)]);
        byte[] dbx =
        [
            .. TestSignatureList.Hashes(new byte[32], [.. Enumerable.Repeat((byte)7, 32)], TestSignatureList.SecurityVersion(new Guid("9d132b61-59d5-4388-ab1c-185c3cb2eb92"), 7, 1)),
            .. Microsoft(BootAuthority.WindowsPca2011),
        ];
        Variable(computer, "dbx", dbx);

        var state = computer.Report().SecureBoot;

        Assert.NotNull(state);
        var core = SignatureDatabase.Read(dbx);
        Assert.Equal((true, false, core.HashCount), (state.Enabled, state.SetupMode, state.RevokedFiles));
        Assert.Equal([BootAuthority.WindowsPca2011, BootAuthority.WindowsUefiCa2023, BootAuthority.MicrosoftUefiCa2011], state.Trusted.Select(c => c.Authority));
        Assert.Equal([BootAuthority.MicrosoftKek2011, BootAuthority.MicrosoftKek2023], state.KeyExchange.Select(c => c.Authority));
        Assert.Equal(BootAuthority.Other, Assert.Single(state.PlatformKey).Authority);
        Assert.Equal("7.1", state.Svn["bootmgr"]);
        Assert.Equal(core.SecurityVersions, state.Trust!.MinimumVersions);
        Assert.Equal(FirmwareTrust.Revoked2011, state.Family);
        Assert.Equal("actif, 2011 révoqué", state.Summary);
        Assert.Equal((0x5104, "Ready", "InProgress"), (state.Pending, state.Task, state.Status));
        Assert.Equal([1036, 1795, 1801], state.Events.Select(e => e.Id).Order());
        Assert.Contains(state.Lines(), l => l is { Label: "Erreur", Value: "code 2, événement 1795", IsProblem: true });
    }

    [UnixPowerShellFact]
    public void Report_of_a_bios_computer_has_no_secure_boot()
    {
        using var computer = new ReportSandbox(new Preset { Name = "Postes" }, Doubles).Done();
        computer.Registry.Remove("State|UEFISecureBootEnabled");

        Assert.Null(computer.Report().SecureBoot);
    }

    [Theory]
    [InlineData("Updated", "0", false)]
    [InlineData("Updated", "", false)]
    [InlineData("Updated", "2", true)]
    [InlineData("InProgress", "0", true)]
    public void An_error_that_Windows_has_overcome_is_not_shown(string status, string error, bool isShown)
    {
        var state = State(BootAuthority.WindowsUefiCa2023) with { Status = status, Error = error, Events = [new() { Id = 1808 }, new() { Id = 1796 }] };

        Assert.Equal(isShown, state.Lines().Any(l => l is { Label: "Dernier blocage", Value.Length: > 0 }));
    }

    [Fact]
    public void Fleet_gives_the_loader_every_model_starts()
    {
        Assert.Null(SecureBootFleet.Of([Entry("PC-0", "A", null)]).Loader);
        var old = Entry("PC-1", "A", State(BootAuthority.WindowsPca2011));
        var current = Entry("PC-2", "B", State(BootAuthority.WindowsPca2011, BootAuthority.WindowsUefiCa2023));
        var revoked = Entry("PC-3", "C", State(BootAuthority.WindowsUefiCa2023) with { Revoked = [Certificate(BootAuthority.WindowsPca2011)] });

        Assert.Equal((IsoBootCertificate.UefiCa2023, "1 modèle : 2011 et 2023 acceptés"), Advice(current));
        Assert.Equal((IsoBootCertificate.Pca2011, "1 modèle sur 2 ne fait confiance qu'à 2011"), Advice(old, current));
        Assert.Equal((IsoBootCertificate.Both, "1 modèle sur 3 ne fait confiance qu'à 2011, 1 modèle sur 3 refuse 2011"), Advice(old, current, revoked));

        // PC livré avec les seuls certificats de 2023.
        var recent = Entry("PC-4", "D", State(BootAuthority.WindowsUefiCa2023, BootAuthority.MicrosoftUefiCa2023));
        Assert.Equal("actif, 2023 seul", recent.SecureBoot);
        Assert.Equal((IsoBootCertificate.Both, "1 modèle sur 2 ne fait confiance qu'à 2011, 1 modèle sur 2 refuse 2011"), Advice(old, recent));

        static (IsoBootCertificate?, string) Advice(params ComputerReportEntry[] entries) => SecureBootFleet.Of(entries) is var fleet ? (fleet.Loader, fleet.Text) : default;
    }

    private static ComputerSecureBoot State(params BootAuthority[] trusted) => new() { Enabled = true, Read = true, Trusted = [.. trusted.Select(Certificate)] };

    private static FirmwareCertificate Certificate(BootAuthority authority) => new() { Name = authority.ToString(), Id = BootAuthorities.Fingerprint(BootAuthorities.Certificates[authority])[..16] };

    private static ComputerReportEntry Entry(string name, string model, ComputerSecureBoot? state) =>
        ComputerReportEntry.Of(ComputerReportSamples.Report(name) with { SecureBoot = state }) with { Model = model };

    private static byte[] Microsoft(params BootAuthority[] authorities) => [.. authorities.SelectMany(a => TestSignatureList.Certificates(BootAuthorities.Certificates[a]))];

    private static void Variable(ReportSandbox computer, string name, byte[] content) => File.WriteAllBytes(Path.Combine(computer.Root, name + ".bin"), content);
}
