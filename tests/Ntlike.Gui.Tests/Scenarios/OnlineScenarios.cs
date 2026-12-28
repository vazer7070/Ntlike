using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États de l'onglet « En ligne » que les scénarios communs ne montrent pas ; aucun octet n'est transféré.</summary>
internal sealed class OnlineScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(UpdatesViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // Téléchargements dans chaque état, recherche à chaque construction.
        new("en-ligne", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.Session.Preset.Updates.Online = new OnlineUpdateOptions { Enabled = true, IncludePreviews = true, Folder = @"{preset}\MisesAJour" };
            var updates = host.UpdateCatalog.Updates;
            Add(host, updates[1]).Report(new DownloadProgress(DownloadStage.Download, 1_913_851_290, 4_600_000_000, 54_525_952, TimeSpan.FromSeconds(73)));
            var paused = Add(host, updates[2]);
            paused.State = DownloadItemState.Paused;
            paused.Percent = 12;
            paused.ProgressText = "8,9 Mo sur 70,9 Mo";
            var failed = Add(host, updates[5]);
            failed.State = DownloadItemState.Failed;
            failed.Message = "Le fichier reçu ne correspond pas à l'empreinte publiée : téléchargement à recommencer.";
        }),

        // Résultats d'une recherche, avec des titres longs.
        new("en-ligne-recherche", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.UpdateCatalog.HasMore = true;
            host.UpdateCatalog.AddUpdate(20, "Advanced Micro Devices, Inc. - Display - 31.0.24033.1003 - Radeon Pro WX Series pour stations de travail mobiles", "Drivers (Video)", "2024-05-14", 1_240_000_000, "a.cab");
            var online = host.Get<UpdatesViewModel>().Online;
            online.SearchText = "-";
            online.SearchCommand.Execute(null);
        }),

        // Antivirus, composants publiés à part, fichiers gardés, support terminé.
        new("composants", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            var updates = host.Session.Preset.Updates;
            updates.Defender = new DefenderUpdateOptions { InImage = true, AtFirstStart = true, Kit = @"{preset}\defender-update-kit-x64.zip" };
            updates.Components = [WindowsComponent.AppInstaller, WindowsComponent.PowerShell];
            updates.KeepServicedImage = true;
            updates.ResetBaseAtFirstStart = true;
            host.Session.Settings.WorkspaceRoot = Path.Combine(Path.GetTempPath(), "NTLike-composants");
            var folder = Path.Combine(host.Session.Settings.WorkspaceRoot, "Images", "Gardees");
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, $"poste-6-{new string('a', 32)}.wim"), new byte[3_400_000]);
            host.Get<UpdatesViewModel>().Online.Time = new Later();
        }),

        // Catalogue injoignable.
        new("en-ligne-panne", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            host.UpdateCatalog.Failure = new UpdateCatalogException(CatalogErrorKind.Network, "Catalogue Microsoft Update injoignable : vérifiez la connexion ou le proxy.", "https://catalogue.test/");
        }),
    ];

    private static DownloadItem Add(TestHost host, CatalogUpdate update)
    {
        var item = new DownloadItem(new Sample(update));
        host.Get<DownloadQueue>().Items.Add(item);
        return item;
    }

    /// <summary>Après la fin du support de toutes les versions de Windows 11 connues.</summary>
    private sealed class Later : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2036, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class Sample(CatalogUpdate update) : OnlineDownload(update)
    {
        public override Task RunAsync(IProgress<DownloadProgress> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
