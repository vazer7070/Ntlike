using Ntlike.App.Services.Conversion;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>Liste des constructions, en attente, en cours et terminée ; images de la fenêtre « Convertir ».</summary>
internal sealed class ConversionScenarios : IGuiScenarioSource
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 14, 5, 0, TimeSpan.FromHours(1));

    public IReadOnlyList<Type> Pages => [typeof(ApplyViewModel)];

    public IEnumerable<GuiScenario> Scenarios =>
    [
        new("liste-vide", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.Get<ApplyViewModel>().SelectedTab = ApplyViewModel.QueueTab;
        }),
        new("liste", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            Add(host, "Poste standard", BuildQueueState.Succeeded, 2880);
            Add(host, "Mise à jour du poste standard des salles de formation du bâtiment nord", BuildQueueState.Failed, 412, "Étape 14 « Installation des mises à jour » : code 0x800f0922.");
            Add(host, "Serveur de fichiers", BuildQueueState.Running);
            Add(host, "Poste nomade", BuildQueueState.Waiting);
            host.Get<ApplyViewModel>().SelectedTab = ApplyViewModel.QueueTab;
            host.Get<BuildQueueService>().IsRunning = true;
        }),
        new("liste-finie", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            Add(host, "Poste standard", BuildQueueState.Succeeded, 2880);
            Add(host, "Serveur de fichiers", BuildQueueState.CompletedWithErrors, 1931, "Deux étapes en échec.");
            Add(host, "Poste nomade", BuildQueueState.Cancelled, 65);
            Add(host, "Poste d'accueil", BuildQueueState.Waiting);
            var page = host.Get<ApplyViewModel>();
            page.SelectedTab = ApplyViewModel.QueueTab;
            page.Queue!.Reload();
            page.Queue.Selected = page.Queue.Rows[1];
        }),
    ];

    /// <summary>Images de la fenêtre « Convertir », d'après leur nom.</summary>
    public static ConversionSource Read(string path)
    {
        var images = SampleImage.Editions().Select(e => new ConversionImage(e) { DisplayName = e.Name, DisplayDescription = e.Name, Flags = e.EditionId }).ToList();
        var source = new ConversionSource { Path = path, Kind = ConversionSourceKind.Image, Format = InstallImageFormat.Wim, Images = images, ImageBytes = 5_214_000_000, Parts = [path] };
        if (path.EndsWith("Win10.iso", StringComparison.Ordinal))
        {
foreach (var info in images.Select(i => i.Info))
            {
                (info.Name, info.Build, info.ServicePackBuild, info.Version) = (info.Name.Replace("11", "10", StringComparison.Ordinal), 19045, 6456, "10.0.19045");
            }

            images = images.Select(i => i with { DisplayName = i.Info.Name, DisplayDescription = i.Info.Name }).ToList();
        }

        return Path.GetExtension(path) switch
        {
            ".iso" => source with
            {
                Kind = ConversionSourceKind.Iso,
                MediaImage = "install.wim",
                Images = images,
                OtherBytes = 1_100_000_000,
                EditionConfig = "[Channel]\r\nRetail",
                Setup = new SetupVersion(ImageArchitecture.Amd64, images[0].Info.Build, images[0].Info.ServicePackBuild),
            },
            ".vhdx" => source with { Kind = ConversionSourceKind.VirtualDisk, Format = null, Images = [new ConversionImage(new WimImageInfo { Index = 1, Name = string.Empty })], ImageBytes = 21_400_000_000 },
            ".wim" when !path.Contains("illisible", StringComparison.Ordinal) => source,
            _ => throw new ConversionSourceException($"Ce fichier n'est pas une image Windows : {path}"),
        };
    }

    private static void Add(TestHost host, string name, BuildQueueState state, double seconds = 0, string? error = null)
    {
        var queue = host.Get<BuildQueue>();
        var item = new BuildQueueItem { Preset = $@"C:\Presets\{name}.ntlike.json", Name = name, Source = @"D:\ISO\Win11_24H2_French_x64.iso" };
        item.Editions.Add(new BuildQueueEdition(6, "Windows 11 Professionnel", "Professional"));
        var id = queue.Add(item, @"C:\NTLike").Id;
        queue.Update(id, i =>
        {
            (i.State, i.Seconds, i.Error) = (state, seconds, error);
            if (state != BuildQueueState.Waiting)
            {
                i.Started = Start;
                i.Log = i.Workspace + @"\Logs\ntlike-20261222-140500.log";
                i.Report = state == BuildQueueState.Running ? null : i.Workspace + @"\Output\rapport.html";
            }
        });
    }
}
