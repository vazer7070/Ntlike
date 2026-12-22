using Ntlike.App.Services;
using Ntlike.App.Services.Finish;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Page « Appliquer » avant et après la création d'une clé USB.</summary>
internal sealed class UsbScenarios : IGuiScenarioSource
{
    private const string Media = @"C:\NTLike\Media";

    private static readonly DateTimeOffset Start = new(2026, 12, 22, 14, 5, 0, TimeSpan.FromHours(1));

    private const long Gigabyte = 1024L * 1024 * 1024;

    public IReadOnlyList<Type> Pages => [typeof(OutputViewModel), typeof(ApplyViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        // Image construite : elle peut être mise sur une clé.
        new("image-construite", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.Get<IFileSystem>().CreateDirectory(Media);
            var run = Show(host, host.Get<BuildService>().CreatePreviewPlan(), new PlanRunOptions
            {
                MediaFolder = Media,
                Artifacts = [new RunArtifact("Image d'installation", Media + @"\sources\install.wim")],
            }, int.MaxValue);
            run.Complete(new ExecutionResult { Success = true, Completed = true, Duration = TimeSpan.FromMinutes(47.5) });
        }),

        // Clé en cours de création.
        new("cle-usb", static (host, _) => Copying(host)),
    ];

    public static UsbDisk Key { get; } = new()
    {
        Number = 2,
        Model = "SanDisk Ultra USB 3.0",
        SerialNumber = "4C530001230512114263",
        SizeBytes = 30_784_094_208,
        Bus = UsbDiskBus.Usb,
        BusName = "USB",
        DevicePath = @"\\?\usbstor#disk&ven_sandisk&prod_ultra",
        Partitions = [new UsbPartition { Number = 1, Letter = 'E', Label = "DONNEES", FileSystem = "FAT32", SizeBytes = 28 * Gigabyte, FreeBytes = 18 * Gigabyte, AccessPaths = [@"E:\"] }],
    };

    public static IReadOnlyList<UsbDisk> Disks { get; } =
    [
        new()
        {
            Number = 0,
            Model = "Samsung SSD 980 PRO 1TB",
            SizeBytes = 931 * Gigabyte,
            Bus = UsbDiskBus.Other,
            BusName = "NVMe",
            IsSystem = true,
            Partitions = [new UsbPartition { Number = 3, Letter = 'C', Label = "Système", FileSystem = "NTFS", SizeBytes = 930 * Gigabyte, FreeBytes = 200 * Gigabyte, Content = UsbVolumeContent.Windows, AccessPaths = [@"C:\"] }],
        },
        Key,
        new()
        {
            Number = 3,
            Model = "Kingston DataTraveler Max avec un nom de modèle particulièrement long",
            SizeBytes = 256 * Gigabyte,
            Bus = UsbDiskBus.Usb,
            BusName = "USB",
            DevicePath = @"\\?\usbstor#2",
            Partitions =
            [
                new UsbPartition { Number = 1, Letter = 'F', Label = "WIN11", FileSystem = "FAT32", SizeBytes = 30 * Gigabyte, FreeBytes = 24 * Gigabyte, Content = UsbVolumeContent.Setup, AccessPaths = [@"F:\"] },
                new UsbPartition { Number = 2, Letter = 'G', Label = "Sauvegardes", FileSystem = "exFAT", SizeBytes = 220 * Gigabyte, FreeBytes = 100 * Gigabyte, AccessPaths = [@"G:\"] },
            ],
        },
        new() { Number = 4, Model = "Generic SD/MMC", SizeBytes = 58 * Gigabyte, Bus = UsbDiskBus.Sd, BusName = "SD", DevicePath = @"\\?\sd#1" },
    ];

    /// <summary>Création arrêtée au milieu de la copie.</summary>
    public static PlanRun Copying(TestHost host)
    {
        var plan = UsbKeyPlanner.BuildPlan(new UsbKeyRequest { Source = Media, Disk = Key, Label = "WIN11" });
        var run = Show(host, plan, new PlanRunOptions(), 3);
        host.Get<PlanRunService>().IsRunning = true;
        run.OnStepStarted(plan.Steps[3]);
        run.OnActionStarted(plan.Steps[3], plan.Steps[3].Actions[0]);
        run.OnProgress(42);
        return run;
    }

    /// <summary>Exécution dont les premières étapes sont faites ; rien n'est exécuté.</summary>
    private static PlanRun Show(TestHost host, BuildPlan plan, PlanRunOptions options, int doneSteps)
    {
        var run = new PlanRun(plan, options, Start, @"C:\NTLike\Logs\ntlike-20261222-140500.log");
        host.Get<PlanRunService>().Current = run;
        foreach (var step in plan.Steps.Take(doneSteps))
        {
            run.OnStepStarted(step);
            run.OnStepCompleted(step, StepOutcome.Succeeded, TimeSpan.FromSeconds(4), null, []);
        }

        return run;
    }
}
