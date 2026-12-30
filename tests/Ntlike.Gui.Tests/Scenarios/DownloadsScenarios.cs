using System.Windows;
using System.Windows.Controls;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Downloads;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Compose;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Linux;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Core.Validation;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États de la page « Télécharger » que les scénarios communs ne montrent pas ; aucun octet n'est transféré.</summary>
internal sealed class DownloadsScenarios : IGuiScenarioSource
{
    public IReadOnlyList<Type> Pages => [typeof(DownloadViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // Une image composée par état : nouveautés, à jour, à construire, refusée, arrêtée.
        new("compositions", static (host, _) =>
        {
            FillCompositions(host);
            var page = host.Get<ComposeViewModel>();
            Finish(page.RefreshAsync());
            Finish(page.CheckAllCommand.ExecuteAsync(null));
        }),

        // Construction en cours, et une autre image en cours de description.
        new("composition-en-cours", static (host, _) =>
        {
            FillCompositions(host);
            var page = host.Get<ComposeViewModel>();
            Finish(page.RefreshAsync());
            Finish(page.CheckAllCommand.ExecuteAsync(null));
            host.Compositions.Build = static async (_, options, token) =>
            {
                options.Progress!.Report(new CompositionProgress("Intégration des mises à jour dans Windows 11 Professionnel", 41.9, "Étape 5 sur 12"));
                await Task.Delay(Timeout.Infinite, token).ContinueWith(static _ => { }, TaskScheduler.Default);
                return new CompositionOutcome(CompositionOutcomeState.Cancelled);
            };
            page.UpdateCommand.Execute(page.Rows[^1]);
            Describe(page);
        }) { StaysBusy = true },

        // Première image à décrire, avec une erreur.
        new("composition-nouvelle", static (host, _) =>
        {
            var page = host.Get<ComposeViewModel>();
            Describe(page);
            page.Build = "dernier";
            page.SaveCommand.Execute(null);
        }),

        // Distribution Linux.
        new("composition-linux", static (host, _) =>
        {
            var page = host.Get<ComposeViewModel>();
            page.NewCommand.Execute(null);
            page.SelectedSystem = page.Systems.Single(s => s.Label == "Ubuntu");
            page.Variant = "Serveur";
        }),

        // Un téléchargement par état.
        new("telechargements", static (host, _) => FillQueue(host.Get<DownloadQueue>(), OpenLibrary(host))),

        // Dossier de support, fichier à préparer et ISO copiée à la main.
        new("images-presentes", static (host, _) => FillLibrary(OpenLibrary(host))),

        // Aucun catalogue ne répond, et la version choisie n'en a pas : page officielle à ouvrir.
        new("telechargement-indisponible", static (host, _) =>
        {
            ShowFiles(host);
            var catalogs = (FakeDownloadCatalogs)host.Get<IDownloadCatalogs>();
            catalogs.Images.RemoveAll(i => i.Family == WindowsFamily.Windows11);
        }),

        // Index des versions anciennes lu, version choisie sans catalogue.
        new("version-ancienne-absente", static (host, _) =>
        {
            var catalogs = (FakeDownloadCatalogs)host.Get<IDownloadCatalogs>();
            catalogs.Older.AddRange(["23H2", "21H2"]);
            catalogs.Missing.Add("21H2");
            Choose(host, choice => choice.SelectedVersion = choice.Versions[^1]);
            Choose(host, choice => choice.SelectedVersion = choice.Versions.Single(v => v.Label == "21H2"));
        }),

        // Évaluations de Windows Server lues dans toutes les langues.
        new("evaluations", static (host, _) =>
        {
            ((FakeDownloadCatalogs)host.Get<IDownloadCatalogs>()).UnreadEvaluations.Add("2025");
            Choose(host, choice => choice.SelectedFamily = choice.Families[2]);
        }),

        // Ubuntu choisi, une image Linux en cours, une autre déjà là à côté d'une image Windows.
        new("telechargement-linux", static (host, _) =>
        {
            var library = OpenLibrary(host);
            FillLinux(host.Get<DownloadQueue>(), library);
            ChooseLinux(host, FakeLinuxCatalogs.Ubuntu.Id);
        }),

        // Fichier sans empreinte publiée, et un site muet.
        new("telechargement-linux-sans-empreinte", static (host, _) =>
        {
            var catalogs = (FakeLinuxCatalogs)host.Get<ILinuxCatalogs>();
            catalogs.Files.RemoveAll(f => f.Checksum is not null && f.Version == "26.04");
            catalogs.Errors.Add("cdimage.ubuntu.com : Le serveur ne répond pas.");
            ChooseLinux(host, FakeLinuxCatalogs.Ubuntu.Id);
        }),

        // Éditeur sans liste publique : sa page officielle.
        new("telechargement-linux-page", static (host, _) => ChooseLinux(host, FakeLinuxCatalogs.RedHat.Id)),
    ];

    private static void ShowFiles(TestHost host) => host.Get<DownloadViewModel>().SelectedTab = DownloadViewModel.FilesTab;

    /// <summary>Laisse le fil de l'interface finir une lecture.</summary>
    private static void Finish(Task task) => WpfHost.PumpWhile(() => !task.IsCompleted, TimeSpan.FromSeconds(5));

    /// <summary>Description complète d'une image Windows, dans l'onglet « Image à jour ».</summary>
    private static void Describe(ComposeViewModel page)
    {
        page.PreferredLanguage = "fr-FR";
        page.NewCommand.Execute(null);
        page.Editions = "Pro ; Éducation";
        page.AddedLanguages = "en-US ; de-DE";
        page.Updates = CompositionUpdates.Build;
        page.Build = "26300.8246";
        page.Trial = CompositionTrial.WhenPossible;
        page.Preset = @"\\srv-images.contoso.local\presets\Poste comptabilité\poste-comptabilite-2026.json";
    }

    private static void FillCompositions(TestHost host)
    {
        const string preset = @"D:\Presets\poste-comptabilite.json";
        var kept = host.Compositions;
        var right = FakeCompositions.Image("26300.7019") with { Trial = TrialCheckState.Right };
        Add(new Composition { Version = "26H2", Languages = ["fr-FR"], Editions = ["Professional"], Preset = preset }, right, FakeCompositions.Look(912_000_000, "Mise à jour cumulative KB5099999", "Mise à jour .NET KB5098888"));
        Add(new Composition { Version = "26H2", Languages = ["fr-FR", "en-US"], Editions = ["Enterprise"] }, right with { Trial = null }, new CompositionLook());
        Add(new Composition { Family = WindowsFamily.Server, Version = "2025", Languages = ["fr-FR"], Evaluation = true }, null, FakeCompositions.Look(7_120_000_000));
        Add(new Composition { Version = "24H2", Languages = ["fr-FR"], Trial = CompositionTrial.Required }, null, FakeCompositions.Look() with
        {
            Issues = [new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.CannotTry, "Essai impossible sur cet ordinateur.") { Detail = "Hyper-V n'est pas activé." }],
        });
        Add(new Composition { System = PresetSystem.Linux, Distribution = "ubuntu", Version = "26.04", Variant = "Serveur" }, FakeCompositions.Image("26.04") with { Pending = new PendingComposition("20261229-1", "x", "y", []) }, null);

        void Add(Composition composition, CompositionState? state, CompositionLook? look)
        {
            var name = kept.Add(composition, state).Composition.Name;
            if (look is not null)
            {
                kept.Looks[name] = look;
            }
        }
    }

    private static void ChooseLinux(TestHost host, string id)
    {
        var page = host.Get<DownloadViewModel>();
        page.Choice.PreferredLanguage = "fr-FR";
        ShowFiles(host);
        page.SelectedSystem = page.SystemChoices.Single(s => s.Label == host.Get<ILinuxCatalogs>().Systems.Single(l => l.Id == id).Name);
    }

    private static void FillLinux(DownloadQueue queue, ImageLibrary library)
    {
        var server = FakeLinuxCatalogs.File("24.04", "24.04 LTS", "Serveur", "amd64", "ubuntu-24.04.4-live-server-amd64.iso", 3_350_000_000);
        var item = new DownloadItem(library, library.Describe(library.Add(server)), DownloadItemState.Waiting);
        queue.Items.Add(item);
        item.Report(new DownloadProgress(DownloadStage.Download, 1_340_000_000, 3_350_000_000, 48_000_000, TimeSpan.FromSeconds(42)));

        var cloud = FakeLinuxCatalogs.File("26.04", "26.04 LTS", "Serveur préinstallé", "arm64", "ubuntu-26.04-preinstalled-server-arm64+raspi.img.xz", 1_200_000_000);
        Write(library.FilePath(library.Add(cloud)), 3);
        Write(Path.Combine(library.Folder, "Win10_22H2_French_x64v1.iso"), 5);
    }

    /// <summary>Fait un choix une fois les listes lues, et attend celles qui en dépendent.</summary>
    private static void Choose(TestHost host, Action<DownloadChoiceViewModel> choose)
    {
        var choice = host.Get<DownloadViewModel>().Choice;
        choice.PreferredLanguage = "fr-FR";
        ShowFiles(host);
        _ = choice.EnsureLoadedAsync();
        choose(choice);
        if (choice.IsLoading)
        {
            throw new InvalidOperationException("Les catalogues d'essai répondent tout de suite.");
        }
    }

    private static ImageLibrary OpenLibrary(TestHost host)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-gui-").FullName;
        host.Get<AppLifetime>().AddShutdownTask("Images d'essai", _ =>
        {
            Directory.Delete(folder, recursive: true);
            return Task.CompletedTask;
        });
        host.Get<AppSettings>().ImagesFolder = folder;
        host.Get<DownloadViewModel>().Choice.PreferredLanguage = "fr-FR";
        ShowFiles(host);
        return new ImageLibrary(folder);
    }

    private static DownloadableImage Image(string id, string version = "26H2", string build = "26300.1234", string language = "fr-FR") =>
        FakeDownloadCatalogs.Image(version, build, language, DownloadEditionFamily.Consumer) with { Id = id };

    private static void FillQueue(DownloadQueue queue, ImageLibrary library)
    {
        const long size = 7_086_696_038;
        Add(library.Add(Image("a"))).Report(new DownloadProgress(DownloadStage.Download, 3_113_851_290, size, 54_525_952, TimeSpan.FromSeconds(73)));

        var business = Image("b") with { EditionFamily = DownloadEditionFamily.Business, EditionLabel = "Entreprise, Professionnel, Éducation" };
        Add(library.Add(business)).Report(new DownloadProgress(DownloadStage.Prepare, 0, null) { StagePercent = 62.4 });

        Add(library.Add(Image("c", "24H2", "26100.4349"))).Report(new DownloadProgress(DownloadStage.Verify, 6_000_000_000, size));

        var paused = Add(library.Add(@"\\srv-images.contoso.local\iso\fr-fr_windows_11_business_editions_version_25h2_updated_dec_2026_x64_dvd_2f3a9c1e.iso"));
        paused.State = DownloadItemState.Paused;
        paused.Percent = 12;
        paused.ProgressText = "812 Mo sur 6,6 Go";

        var failed = Add(library.Add("https://intranet.contoso.local/images/serveur-2025.iso"));
        failed.State = DownloadItemState.Failed;
        failed.Message = "Fichier introuvable sur le serveur : l'adresse a changé.";

        DownloadItem Add(LibraryEntry entry)
        {
            var item = new DownloadItem(library, library.Describe(entry), DownloadItemState.Waiting);
            queue.Items.Add(item);
            return item;
        }
    }

    private static void FillLibrary(ImageLibrary library)
    {
        Write(Path.Combine(library.MediaPath(library.Add(Image("d", language: "en-US"))), "sources", "install.wim"), 6);
        Write(library.FilePath(library.Add(Image("e", "24H2", "26100.4349", "de-DE"))), 4);
        Write(Path.Combine(library.Folder, "Win10_22H2_French_x64v1.iso"), 5);
    }

    private static void Write(string path, int megabytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        file.SetLength(megabytes * 1024L * 1024);
    }
}

public class DownloadPageTests
{
    /// <summary>Passer d'un onglet à l'autre ne change rien à la description commencée.</summary>
    [Fact]
    public void ADescriptionSurvivesTheOtherTab()
    {
        var (before, after, errors) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get("composition-nouvelle"), new Size(1320, 860));
            var page = session.Host.Get<DownloadViewModel>();
            session.Host.Main.SelectedPage = page;
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            var first = Texts();
            page.SelectedTab = DownloadViewModel.FilesTab;
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            page.SelectedTab = DownloadViewModel.ComposeTab;
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            return (first, Texts(), session.TakeExceptions());

            string Texts()
            {
                var compose = page.Compose;
                return string.Join(" | ", compose.SelectedSystem?.Label, compose.SelectedVersion?.Label, compose.Architecture, compose.Editions, compose.Language, compose.AddedLanguages, compose.Updates, compose.Build, compose.Result, compose.Trial, compose.Preset);
            }
        });

        Assert.Empty(errors);
        Assert.Equal(@"Windows 11 | La plus récente | Amd64 | Pro ; Éducation | fr-FR | en-US ; de-DE | Build | dernier | Iso | WhenPossible | \\srv-images.contoso.local\presets\Poste comptabilité\poste-comptabilite-2026.json", before);
        Assert.Equal(before, after);
    }

    /// <summary>Les vraies listes déroulantes suivent le choix fait dans l'une d'elles, sans jamais perdre leur sélection.</summary>
    [Fact]
    public void DropDownListsFollowEachOther()
    {
        var (steps, errors) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860));
            var page = session.Host.Get<DownloadViewModel>();
            page.Choice.PreferredLanguage = "fr-FR";
            page.SelectedTab = DownloadViewModel.FilesTab;
            session.Host.Main.SelectedPage = page;
            WpfHost.PumpWhile(() => page.IsBusy || page.Choice.Image is null, TimeSpan.FromSeconds(5));
            WpfHost.Pump(TimeSpan.FromMilliseconds(150));

            var window = Application.Current.Windows.OfType<MainWindow>().Single();
            var boxes = LayoutAudit.VisibleElements(window).OfType<ComboBox>().ToList();
            var texts = new List<string> { Texts() };
            Select(1, 2);
            Select(2, 0);
            Select(1, 1);
            Select(1, 0);
            Select(0, 1);
            Select(0, 0);
            return (texts, session.TakeExceptions());

            void Select(int box, int index)
            {
                boxes[box].SelectedIndex = index;
                WpfHost.PumpWhile(() => page.IsBusy, TimeSpan.FromSeconds(5));
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                texts.Add(Texts());
            }

            string Texts() => string.Join(" | ", boxes.Select(b => b.SelectedItem?.ToString() ?? "-"));
        });

        const string editions = "Famille, Professionnel, Éducation";
        Assert.Empty(errors);
        Assert.Equal(
            [
                $"Windows 11 | 26H2 | Français (France) | x64 | {editions}",
                $"Windows 11 | 24H2 | Français (France) | x64 | {editions}",
                $"Windows 11 | 24H2 | Allemand (Allemagne) | x64 | {editions}",
                "Windows 11 | 25H2 (indisponible) | - | - | -",
                $"Windows 11 | 26H2 | Allemand (Allemagne) | x64 | {editions}",
                $"Windows 10 | 22H2 | Français (France) | x64 | {editions}",
                $"Windows 11 | 26H2 | Allemand (Allemagne) | x64 | {editions}",
            ],
            steps);
    }

    /// <summary>« Versions plus anciennes… » n'est jamais affiché comme un choix : la liste revient à la version, s'enrichit et se rouvre.</summary>
    [Fact]
    public void OlderVersionsReopenTheList()
    {
        var (shown, items, isOpen, errors) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860));
            var catalogs = (FakeDownloadCatalogs)session.Host.Get<IDownloadCatalogs>();
            catalogs.Older.AddRange(["23H2", "21H2"]);
            var page = session.Host.Get<DownloadViewModel>();
            page.Choice.PreferredLanguage = "fr-FR";
            page.SelectedTab = DownloadViewModel.FilesTab;
            session.Host.Main.SelectedPage = page;
            WpfHost.PumpWhile(() => page.IsBusy || page.Choice.Image is null, TimeSpan.FromSeconds(5));
            WpfHost.Pump(TimeSpan.FromMilliseconds(150));

            var release = new TaskCompletionSource();
            catalogs.Before = _ => release.Task;
            var box = LayoutAudit.VisibleElements(Application.Current.Windows.OfType<MainWindow>().Single()).OfType<ComboBox>().ElementAt(1);
            var texts = new List<string?>();
            box.IsDropDownOpen = true;
            box.SelectedIndex = box.Items.Count - 1;
            box.IsDropDownOpen = false;
            WpfHost.Pump(TimeSpan.FromMilliseconds(150));
            texts.Add(box.SelectedItem?.ToString());
            release.SetResult();
            WpfHost.PumpWhile(() => page.IsBusy, TimeSpan.FromSeconds(5));
            WpfHost.Pump(TimeSpan.FromMilliseconds(150));
            texts.Add(box.SelectedItem?.ToString());
            var open = box.IsDropDownOpen;
            box.IsDropDownOpen = false;
            return (texts, box.Items.Cast<object>().Select(i => i.ToString()).ToList(), open, session.TakeExceptions());
        });

        Assert.Empty(errors);
        Assert.Equal(["26H2", "26H2"], shown);
        Assert.Equal(["26H2", "25H2 (indisponible)", "24H2", "23H2", "22H2", "21H2"], items);
        Assert.True(isOpen);
    }
}
