using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

public sealed class LinuxKernelViewModelTests
{
    [Fact]
    public void The_kernels_of_the_image_are_removed_one_by_one_or_with_a_pattern() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxKernelViewModel>();
        Assert.Equal(["6.17.0-8-generic", "6.14.0-37-generic"], page.Kernels.Select(k => k.Version));
        Assert.False(bench.TakeDirty());

        page.Kernels[1].IsRemoved = true;
        Assert.Equal(["6.14.0-37-generic"], bench.Linux.Kernel.Remove);
        Assert.True(bench.TakeDirty());
        page.Kernels[1].IsRemoved = false;
        Assert.Empty(bench.Linux.Kernel.Remove);

        page.Remove.Text = "linux-image-*-generic";
        page.Remove.AddCommand.Execute(null);
        Assert.All(page.Kernels, k => Assert.True(k.IsRemoved));

        // Garder un noyau remplace le motif par les autres versions.
        page.Kernels[0].IsRemoved = false;
        Assert.Equal(["6.14.0-37-generic"], bench.Linux.Kernel.Remove);
        Assert.Equal("6.14.0-37-generic", Assert.Single(page.Remove.Rows).Value);
    });

    [Fact]
    public void Names_are_free_and_each_line_shows_its_remark() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        bench.Inputs.AddText(@"C:\Presets\linux-image.deb", "x");
        var page = await bench.OpenAsync<LinuxKernelViewModel>();

        page.Install.Text = @"linux-generic; {preset}\linux-image.deb; {preset}\absent.deb; deux mots";
        page.Install.AddCommand.Execute(null);
        await page.Inspection;

        Assert.Equal(["linux-generic", @"{preset}\linux-image.deb", @"{preset}\absent.deb", "deux mots"], bench.Linux.Kernel.Install);
        Assert.Equal(string.Empty, page.Install.Text);
        Assert.Null(page.Install.Rows[0].Issue);
        Assert.Null(page.Install.Rows[1].Issue);
        Assert.Equal("Fichier introuvable.", page.Install.Rows[2].Issue?.Message);
        Assert.Equal(IssueSeverity.Error, page.Install.Rows[3].Issue?.Severity);

        page.Install.Rows[3].Value = "linux-generic-hwe-24.04";
        await page.Inspection;
        Assert.Equal("linux-generic-hwe-24.04", bench.Linux.Kernel.Install[3]);
        Assert.Null(page.Install.Rows[3].Issue);
        page.Install.RemoveCommand.Execute(page.Install.Rows[2]);
        Assert.Equal(3, bench.Linux.Kernel.Install.Count);
        Assert.False(page.Install.AddCommand.CanExecute(null));
    });

    [Fact]
    public void Modules_and_parameters_are_proposed_by_the_image() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxKernelViewModel>();

        page.BlockModules.Text = "NOUV";
        Assert.Equal("nouveau", Assert.Single(page.BlockModules.Matches).Value);
        page.BlockModules.Add(["nouveau"]);
        page.BlockModules.Text = string.Empty;
        Assert.DoesNotContain(page.BlockModules.Matches, m => m.Value == "nouveau");
        page.LoadModules.Text = "nouveau  mon_module";
        page.LoadModules.AddCommand.Execute(null);
        Assert.Equal(["nouveau", "mon_module"], bench.Linux.Kernel.LoadModules);
        await page.Inspection;
        Assert.Equal(IssueSeverity.Warning, page.BlockModules.Rows[0].Issue?.Severity);

        Assert.Equal(["quiet", "splash"], page.RemoveParameters.Matches.Select(m => m.Value));
        page.Parameters.Text = "console=ttyS0 dyndbg=\"file a.c +p\"";
        page.Parameters.AddCommand.Execute(null);
        Assert.Equal("console=ttyS0", bench.Linux.Kernel.Parameters[0]);
        Assert.Equal(2, bench.Linux.Kernel.Parameters.Count);
        await page.Inspection;
        Assert.All(page.Parameters.Rows, r => Assert.Null(r.Issue));

        page.Options.Add([new LinuxModuleOption()]);
        var module = Assert.Single(((LinuxRowViewModel)page.Options.Items[0]).Fields.OfType<RowSuggestion>());
        Assert.Contains(module.Choices, c => c.Value == "iwlwifi");
        LinuxFilesViewModelTests.Fill(page.Options.Items[0], "iwlwifi", "power_save=0");
        Assert.Equal(("iwlwifi", "power_save=0"), (bench.Linux.Kernel.ModuleOptions[0].Module, bench.Linux.Kernel.ModuleOptions[0].Options));
    });

    [Fact]
    public void A_driver_is_a_file_or_a_package() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxKernelViewModel>();
        page.Drivers.AddPaths!([@"C:\Presets\r8125.tar.bz2"]);
        page.Drivers.Add([new LinuxDriver()]);
        Assert.Equal(@"{preset}\r8125.tar.bz2", bench.Linux.Kernel.Drivers[0].Path);
        var row = Assert.IsType<LinuxRowViewModel>(page.Drivers.Items[1]);
        var package = row.Fields.OfType<Ntlike.App.ViewModels.PostSetup.TextFieldViewModel>().Single(f => f.Label.StartsWith("Paquet", StringComparison.Ordinal));
        package.Text = "nvidia-driver-580";
        await page.Inspection;
        Assert.Equal("nvidia-driver-580", bench.Linux.Kernel.Drivers[1].Package);
        Assert.Null(row.Attention);
        Assert.Equal("Fichier introuvable.", page.Drivers.Items[0].Attention?.Message);

        // Un paquet du preset reste visible à côté d'un fichier : il peut être vidé.
        row.Fields.OfType<Ntlike.App.ViewModels.PostSetup.TextFieldViewModel>().First().Text = @"D:\a.ko";
        Assert.True(package.IsVisible);
        package.Text = string.Empty;
        row.Fields.OfType<Ntlike.App.ViewModels.PostSetup.TextFieldViewModel>().First().Text = @"D:\b.ko";
        Assert.False(package.IsVisible);
        page.RecommendedDrivers.IsChecked = true;
        page.Headers.IsChecked = true;
        Assert.True(bench.Linux.Kernel is { RecommendedDrivers: true, Headers: true });
    });

    [Fact]
    public void The_signing_password_is_never_clear_and_a_new_preset_is_reloaded() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench();
        var page = await bench.OpenAsync<LinuxKernelViewModel>();
        var input = page.EnrollmentPassword.Input;
        input.Keeping = SecretKeeping.Protected;
        input.Text = "motdepasse";
        Assert.Equal(SecretStorage.Protected, bench.Linux.Kernel.Signing.EnrollmentPassword?.Storage);
        Assert.DoesNotContain("motdepasse", Ntlike.Core.Serialization.NtlikeJson.Serialize(bench.Session.Preset), StringComparison.Ordinal);
        await page.Inspection;
        Assert.NotNull(page.CertificateFile.Issue);

        var preset = LinuxSystemSample.Preset();
        preset.Linux.Kernel.BlockModules.Add("nouveau");
        preset.Linux.Kernel.Signing.CertificateFile = @"D:\mok.der";
        bench.Session.LoadPreset(preset, @"C:\Presets\autre.ntlike.json");
        await page.Inspection;
        Assert.Equal(SecretKeeping.None, page.EnrollmentPassword.Input.Keeping);
        Assert.Equal("nouveau", Assert.Single(page.BlockModules.Rows).Value);
        Assert.Equal(@"D:\mok.der", page.CertificateFile.Text);
        Assert.Equal("Fichier introuvable.", page.CertificateFile.Issue?.Message);
        page.CertificateFile.Text = string.Empty;
        await page.Inspection;
        Assert.Null(page.CertificateFile.Issue);
    });

    [Fact]
    public void The_kernels_are_those_of_the_chosen_system() => UiThread.Run(async () =>
    {
        using var bench = new LinuxBench(reader: new FakeLinuxRootReader(t => t.Id == "ubuntu-minimal" ? new FakeLinuxRoot().Directory("/usr") : LinuxSystemSample.Create()));
        bench.Session.LinuxImage = LinuxSystemSample.TwoSystems;
        var page = await bench.OpenAsync<LinuxKernelViewModel>();
        Assert.True(page.Reading.HasChoice);
        Assert.True(page.HasKernels);

        page.Reading.Target = page.Reading.Targets[1];
        await page.Inspection;
        Assert.False(page.HasKernels);
    });

    [Fact]
    public void Without_an_image_everything_stays_editable_and_a_broken_image_is_said() => UiThread.Run(async () =>
    {
        using (var bench = new LinuxBench(withImage: false))
        {
            var page = await bench.OpenAsync<LinuxKernelViewModel>();
            Assert.False(page.HasKernels);
            page.Remove.Add(["*"]);
            Assert.Equal(["*"], bench.Linux.Kernel.Remove);
        }

        using var broken = new LinuxBench(reader: new FakeLinuxRootReader(_ => throw new IOException("Image illisible.")));
        var other = await broken.OpenAsync<LinuxKernelViewModel>();
        Assert.Contains("illisible", other.Reading.Error, StringComparison.Ordinal);
        broken.Session.LinuxImage = null;
        await other.Inspection;
        Assert.Null(other.Reading.Error);
    });
}
