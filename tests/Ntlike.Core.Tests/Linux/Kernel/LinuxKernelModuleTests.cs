using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Kernel;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Linux.Kernel;

/// <summary>Noyaux, modules et pilotes d'une image Linux.</summary>
public sealed class LinuxKernelModuleTests
{
    [Fact]
    public void Parameters_are_split_outside_quotes() =>
        Assert.Equal(["quiet", "dyndbg=\"file a +p\"", "console=ttyS0", "x"], LinuxKernelModule.Words(["quiet dyndbg=\"file a +p\"", " console=ttyS0\tx "]));

    [Theory]
    [InlineData("linux-generic-hwe-24.04", null)]
    [InlineData(@"C:\noyau\linux-image-6.8_amd64.DEB", LinuxDriverKind.Deb)]
    [InlineData("/x/linux-6.9-1.pkg.tar.zst", LinuxDriverKind.Pacman)]
    [InlineData("/x/kernel.rpm", LinuxDriverKind.Rpm)]
    [InlineData("/x/r8125.ko.zst", LinuxDriverKind.Module)]
    [InlineData("/x/r8125-9.013.tar.bz2", LinuxDriverKind.Archive)]
    [InlineData("/x/r8125-9.013/", null)]
    public void Files_are_recognised_by_their_extension(string path, LinuxDriverKind? expected) => Assert.Equal(expected, LinuxKernelModule.KindOf(path));

    [Fact]
    public void Kernels_are_added_and_removed_by_the_same_script()
    {
        var steps = Steps(LinuxSamples.UbuntuServer(), k => (k.Install, k.Remove, k.Headers) = (["linux-virtual", @"C:\noyau\linux-image-essai_6.9_amd64.deb"], ["*-generic"], true));
        var step = Assert.Single(steps, s => s.Name == "kernels");

        Assert.Equal("ntl_kernel_install 'linux-virtual' \"$NTL_DIR/inputs/kernel-package-2.deb\"\nntl_kernel_remove '*-generic'\nntl_kernel_headers_all", step.Body);
        Assert.Equal("kernel-package-2.deb", Assert.Single(step.Inputs).Name);
        Assert.Equal(LinuxStage.Finish, Assert.Single(steps, s => s.Name == "kernel-initramfs").Stage);
    }

    [Fact]
    public void Drivers_keep_the_extension_that_tells_what_they_are()
    {
        var step = Assert.Single(Steps(LinuxSamples.UbuntuServer(), k =>
        {
            k.Firmware.Add(@"C:\fw\rtl_nic\");
            k.Drivers.AddRange([new() { Path = @"C:\p\R8125.KO", InInitramfs = true }, new() { Path = @"C:\p\r8168-8.055" }, new() { Package = "nvidia-driver-580" }]);
            (k.Signing.KeyFile, k.Signing.CertificateFile) = (@"C:\cle.pem", @"C:\cle.der");
        }), s => s.Name == "kernel-drivers");

        Assert.Equal("ntl_kernel_firmware kernel-firmware-1 'rtl_nic'\nntl_kernel_drivers kernel-driver-1.ko initramfs kernel-driver-2 - 'paquet:nvidia-driver-580' -", step.Body);
        Assert.Equal(["kernel-firmware-1", "kernel-driver-1.ko", "kernel-driver-2", "kernel-key", "kernel-certificate"], step.Inputs.Select(i => i.Name));
    }

    [Fact]
    public void The_private_key_never_joins_a_medium()
    {
        var steps = Steps(LinuxSamples.AlmaLinux(), k =>
        {
            k.Drivers.Add(new() { Path = @"C:\p\r8125.ko" });
            (k.Signing.KeyFile, k.Signing.CertificateFile, k.Signing.EnrollmentPassword) = (@"C:\cle.pem", @"C:\cle.der", SecretValue.FromPlain("S3cret du poste"));
        });

        Assert.DoesNotContain(steps.SelectMany(s => s.Inputs), i => i.Name == "kernel-key");
        var enroll = Assert.Single(steps, s => s.Moment == LinuxMoment.FirstBoot);
        Assert.Equal("S3cret du poste", enroll.Secrets["MOK_PASSWORD"]);
        Assert.DoesNotContain(steps, s => (s.Body + string.Join(' ', s.Lines)).Contains("S3cret", StringComparison.Ordinal));
    }

    [Fact]
    public void Parameters_wait_for_the_boot_loader_that_the_installer_writes()
    {
        static void Change(LinuxKernelOptions k) => (k.Parameters, k.RemoveParameters) = (["nomodeset pci=noaer"], ["splash"]);
        const string call = "ntl_kernel_parameters 'nomodeset\npci=noaer' 'splash'";

        Assert.Equal(call, Assert.Single(Steps(LinuxSamples.UbuntuServer(), Change)).Body);
        var late = Assert.Single(Steps(new() { Kind = LinuxImageKind.LiveOs, Family = LinuxFamily.RedHat }, Change));
        Assert.Equal((LinuxMoment.FirstBoot, call + "\nntl_kernel_restart"), (late.Moment, late.Body));
    }

    [Fact]
    public void The_live_session_keeps_its_kernel()
    {
        var image = LinuxSamples.UbuntuServer();
        var steps = Steps(image, k =>
        {
            (k.Install, k.Remove, k.Parameters, k.BlockModules, k.RecommendedDrivers) = (["linux-virtual"], ["*"], ["quiet"], ["nouveau"], true);
            k.Drivers.Add(new() { Path = @"C:\p\r8125.ko" });
        }, LinuxTargetKind.Live);

        Assert.Equal(["kernel-drivers", "kernel-settings", "kernel-initramfs"], steps.Select(s => s.Name));
    }

    [Theory]
    [InlineData("linux-virtual", "linux-virtual")]
    [InlineData("linux-generic-hwe-24.04=6.8.0.1", "linux-generic-hwe-24.04")]
    [InlineData(@"C:\n\linux-image-6.9-essai_6.9_amd64.deb", "linux-image-6.9-essai")]
    [InlineData("linux-headers-6.9", null)]
    public void The_installer_is_told_the_added_kernel(string install, string? expected)
    {
        var context = Context(LinuxSamples.UbuntuServer(), k => k.Install.Add(install));
        var content = new LinuxMediaContent();
        new LinuxKernelModule().PlanMedia(content, context);
        Assert.Equal(expected, content.InstalledKernel);
    }

    [Fact]
    public void Dracut_loads_the_modules_and_knows_those_that_are_blocked()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        using var trial = new LinuxStepTrial();
        trial.WithFile("/etc/dracut.conf.d/x.conf");
        var functions = "ntl_kernel_modules ntl_kernel_initramfs ntl_kernel_dracut ntl_kernel_dracut_items";
        LinuxStepTrial.Functions(
            $"eval \"$(declare -f {functions} | sed 's|/etc/|{trial.In("/etc/")}|g')\"",
            "ntl_kernel_modules block nouveau\nntl_kernel_modules options nvme_core io_timeout=99\nntl_kernel_initramfs vfio-pci dm_snapshot");

        Assert.Equal(
            $"install_items+=\" {trial.In("/etc/modprobe.d/ntlike-block.conf")} {trial.In("/etc/modprobe.d/ntlike-options.conf")} \"\nforce_drivers+=\" vfio-pci dm_snapshot \"\n",
            trial.Read("/etc/dracut.conf.d/90-ntlike.conf"));
    }

    [Fact]
    public void Changed_packages_refresh_the_initramfs_once()
    {
        var plan = LinuxStepTrial.Plan(l => l.Packages.Upgrade = Core.Linux.Packages.LinuxUpgrade.All);
        Assert.Single(LinuxStepTrial.Scripts(plan), s => s.Body == "ntl_kernel_finish");
    }

    [Fact]
    public void Headers_shared_by_the_flavours_of_a_kernel_leave_with_the_last_one()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        const string Tools = """
            dpkg-query() { printf 'installed %s\n' linux-image-7.0.0-56-generic linux-hwe-7.0-headers-7.0.0-56 linux-hwe-7.0-tools-7.0.0-56 linux-tools-common linux-libc-dev linux-firmware linux-headers-6.8.0-31; }
            """;
        Assert.Equal("linux-image-7.0.0-56-generic linux-hwe-7.0-headers-7.0.0-56 linux-hwe-7.0-tools-7.0.0-56\nlinux-image-7.0.0-56-generic\n", LinuxStepTrial.Functions(Tools, """
            NTL_KERNELS=(7.0.0-56-generic); ntl_kernel_owned 7.0.0-56-generic; echo "${NTL_FOUND[*]}"
            NTL_KERNELS=(7.0.0-56-generic 7.0.0-56-lowlatency); ntl_kernel_owned 7.0.0-56-generic; echo "${NTL_FOUND[*]}"
            """));
    }

    private static LinuxPlanContext Context(LinuxImageInfo image, Action<LinuxKernelOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Image.ModifyLive = true;
        change(preset.Linux.Kernel);
        var request = new BuildRequest { SourcePath = "/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        return new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout("/travail"), SecretResolver.Basic), image);
    }

    private static IReadOnlyList<LinuxStep> Steps(LinuxImageInfo image, Action<LinuxKernelOptions> change, LinuxTargetKind kind = LinuxTargetKind.Installed)
    {
        var context = Context(image, change);
        return context.PlanFor(context.Targets.First(t => t.Kind == kind), [new LinuxKernelModule()]);
    }
}
