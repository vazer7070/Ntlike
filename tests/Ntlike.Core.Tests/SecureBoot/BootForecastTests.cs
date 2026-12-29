using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.SecureBoot;

/// <summary>Prévision des chargeurs d'un preset, d'après les fichiers de sa source.</summary>
public sealed class BootForecastTests
{
    private static readonly BootFile Old = TestBoot.Read(new TestBootFile().SecurityVersion(5, 0).SignedBy(TestBoot.Windows2011));

    private static readonly BootFile New = TestBoot.Read(new TestBootFile().SecurityVersion(7, 0).SignedBy(TestBoot.Windows2023), "bootmgfw_EX.efi");

    [Theory]
    [InlineData(IsoBootCertificate.Auto, "ISO produite noo\nDisque des PC oon")]
    [InlineData(IsoBootCertificate.Pca2011, "ISO produite oon\nDisque des PC oon")]
    [InlineData(IsoBootCertificate.UefiCa2023, "ISO produite noo\nDisque des PC oon")]
    [InlineData(IsoBootCertificate.Both, "ISO produite noo\nISO produite · efi/boot2011 oon\nDisque des PC oon")]
    public void Iso_follows_the_choice(IsoBootCertificate choice, string expected)
    {
        var audit = BootForecast.Of(new Preset { Output = { CreateIso = true, IsoBootCertificate = choice } }, Source(Old, New));

        Assert.Equal(expected, Table(audit));
        Assert.Empty(audit.Problems);
    }

    [Fact]
    public void Disk_takes_the_2023_files_only_where_the_kit_asks_for_them()
    {
        var preset = new Preset { Deployment = { Network = { Enabled = true, UseBootEx = true, KitImageSource = NetworkKitImageSource.MediaBootImage, BootCertificate = IsoBootCertificate.UefiCa2023 } } };

        Assert.Equal("Kit réseau noo\nDisque des PC oon\nDisque des PC, par le kit réseau ooo", Table(BootForecast.Of(preset, Source(Old, New))));

        preset.Deployment.Network.ForceBootEx = true;
        Assert.EndsWith("par le kit réseau noo", Table(BootForecast.Of(preset, Source(Old, New))), StringComparison.Ordinal);

        preset.Deployment.Network.KitImageSource = NetworkKitImageSource.Adk;
        Assert.Contains("ADK", Assert.Single(BootForecast.Of(preset, Source(Old, New)).Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_source_lacks_and_what_updates_change_is_said()
    {
        var preset = new Preset { Output = { CreateIso = true, IsoBootCertificate = IsoBootCertificate.UefiCa2023 }, Updates = { Packages = [new() { Path = @"D:\kb.msu" }] } };

        var audit = BootForecast.Of(preset, Source(Old) with { Problems = ["install.esd : compression solide"] });

        Assert.Equal("Disque des PC oon", Table(audit));
        Assert.Equal(["ISO produite : boot.wim n'a pas le chargeur 2023.", "Une mise à jour cumulative peut remplacer ces fichiers : ils sont relus après la construction."], audit.Problems);
        Assert.Contains("Disque des PC : install.esd : compression solide", BootForecast.Of(new Preset(), new BootAudit { Source = "x", Families = FirmwareTrust.Families, Problems = ["install.esd : compression solide"] }).Problems);
    }

    private static BootAudit Source(params BootFile[] files) => new()
    {
        Source = "win.iso",
        Families = FirmwareTrust.Families,
        Rows = [.. new[] { "boot.wim #1-2", "install.wim #1-6" }.SelectMany(image => files.Select(f => Row($"{image} · Windows/Boot/{(f == Old ? "EFI" : "EFI_EX")}", f))), Row("install.wim #1-6 · WinRE · Windows/Boot/EFI", New)],
    };

    private static BootAuditRow Row(string place, BootFile file) => new() { Place = place, Files = [file], Results = [.. FirmwareTrust.Families.Select(f => f.Check(file))] };

    private static string Table(BootAudit audit) => string.Join('\n', audit.Rows.Select(r => $"{r.Place} {string.Concat(r.Results.Select(x => x.Starts ? 'o' : 'n'))}"));
}
