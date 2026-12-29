using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Tests.Execution;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.SecureBoot;

/// <summary>Changement de chargeur d'un support, et relecture de ce qui est produit.</summary>
public sealed class BootLoaderSwitchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-sb-").FullName;

    public BootLoaderSwitchTests()
    {
        Write("SOURCES/boot.wim", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "boot.wim")));
        Write("EFI/Boot/bootx64.efi", "ancien"u8.ToArray());
    }

    public void Dispose() => TestFolder.Delete(_folder);

    [Fact]
    public void Each_choice_replaces_the_previous_one()
    {
        Assert.Contains(@"efi\boot\bootx64.efi", BootLoaderSwitch.Apply(_folder, IsoBootCertificate.UefiCa2023));
        Assert.Equal(("chargeur-2023", "bootmgr-2023", "police-2023"), State());
        Assert.Equal("efisys-2023", Read("EFI/microsoft/boot/efisys_EX.bin"));
        Assert.Empty(BootLoaderSwitch.Apply(_folder, IsoBootCertificate.Auto));

        Assert.Equal([@"efi\boot2011\bootx64.efi"], BootLoaderSwitch.Apply(_folder, IsoBootCertificate.Both));
        Assert.Equal("chargeur-2011", Read("EFI/boot2011/bootx64.efi"));

        Assert.Contains(@"efi\boot2011", BootLoaderSwitch.Apply(_folder, IsoBootCertificate.Pca2011));
        Assert.Equal(("chargeur-2011", "bootmgr-2011", "police-2011"), State());
        Assert.False(Directory.Exists(Path.Combine(_folder, "EFI", "boot2011")));
    }

    [Fact]
    public void Nothing_changes_without_the_asked_loader()
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "SecureBoot", "none.wim"), Path.Combine(_folder, "SOURCES", "boot.wim"), overwrite: true);

        Assert.Throws<IOException>(() => BootLoaderSwitch.Apply(_folder, IsoBootCertificate.UefiCa2023));
        File.Delete(Path.Combine(_folder, "SOURCES", "boot.wim"));
        Assert.Throws<FileNotFoundException>(() => BootLoaderSwitch.Apply(_folder, IsoBootCertificate.Pca2011));

        Assert.Equal("ancien", Read("EFI/Boot/bootx64.efi"));
    }

    [Fact]
    public async Task Created_media_is_read_again_and_reported()
    {
        Write("EFI/Boot/bootx64.efi", new TestBootFile().SecurityVersion(5, 0).SignedBy(TestBoot.Windows2011).ToArray());
        var plan = TestPlans.Plan(TestPlans.Step("a", new VerifyBootFilesAction(_folder, "Win11.iso", IsoBootCertificate.UefiCa2023), new VerifyBootFilesAction(Path.Combine(_folder, "absent"), "Autre")));
        var observer = new RecordingObserver();
        var executor = new PlanExecutor(new FakeProcessRunner(), new Ntlike.Core.Execution.PhysicalFileSystem(), new FakeDismService(), services: new Services());

        var result = await executor.ExecuteAsync(plan, null, observer, CancellationToken.None);

        Assert.True(result.Success, result.Error);
        var line = Assert.Single(result.Steps.SelectMany(x => x.Report), e => e.Section == ReportSections.SecureBoot);
        Assert.Equal(("EFI/Boot : bootx64.efi", "Win11.iso", "Windows Production PCA 2011 ; SVN 5.0 ; refusé par : 2011 révoqué"), (line.Name, line.Image, line.Detail));
        Assert.Contains(result.Warnings, w => w.Contains("et non Windows UEFI CA 2023", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Kit_media_takes_the_asked_loader()
    {
        var plan = TestPlans.Plan(TestPlans.Step("a", new SwitchMediaLoaderAction(_folder, "Kit réseau", IsoBootCertificate.UefiCa2023)));
        var executor = new PlanExecutor(new FakeProcessRunner(), new Ntlike.Core.Execution.PhysicalFileSystem(), new FakeDismService(), services: new Services());

        var result = await executor.ExecuteAsync(plan, null, new RecordingObserver(), CancellationToken.None);

        Assert.True(result.Success, result.Error);
        Assert.Equal(("chargeur-2023", "bootmgr-2023", "police-2023"), State());
        Assert.Contains(result.Steps.SelectMany(x => x.Report), e => e is { Section: ReportSections.SecureBoot, Name: @"efi\boot\bootx64.efi", Image: "Kit réseau" });
    }

    private sealed class Services : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(BootAuditor) ? new BootAuditor(TestBoot.Reader()) : null;
    }

    private (string Loader, string Manager, string Font) State() => (Read("EFI/Boot/bootx64.efi"), Read("bootmgr.efi"), Read("EFI/microsoft/boot/fonts/segoe_slboot.ttf"));

    private string Read(string name) => File.ReadAllText(Path.Combine([_folder, .. name.Split('/')]));

    private void Write(string name, byte[] content)
    {
        var path = Path.Combine([_folder, .. name.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }
}
