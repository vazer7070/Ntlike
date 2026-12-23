using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Platform.Windows;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États des pages « Source » et « Espace de travail » que les scénarios communs ne montrent pas.</summary>
internal sealed class SourceScenarios : IGuiScenarioSource
{
    private const string Esd = @"E:\sources\install.esd";
    private const string BackupImage = @"D:\Images\Contoso-Poste-Référence-2026.wim";

    public IReadOnlyList<Type> Pages => [typeof(HomeViewModel), typeof(SourceViewModel), typeof(DownloadViewModel), typeof(WorkspaceViewModel)];

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // ISO en ESD, onze éditions (deux cochées), build et architecture à signaler, rien de monté.
        new("source-esd", static (host, _) =>
        {
            var session = host.Session;
            session.MediaRoot = @"E:\";
            session.InstallImagePath = Esd;
            session.SourcePath = @"D:\ISO\fr-fr_windows_11_business_editions_version_25h2_updated_dec_2026_x64_dvd_2f3a9c1e.iso";
            foreach (var edition in ManyEditions())
            {
                session.Editions.Add(edition);
            }

            session.SelectedIndexes.Add(3);
            session.SelectedIndexes.Add(5);
            session.SelectedEdition = session.Editions[4];
        }),

        // Édition montée en lecture-écriture, une autre sélectionnée ; montages laissés de côté ; preset avec des erreurs.
        new("source-restes", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            var session = host.Session;
            session.Mounted = session.Mounted! with { ReadOnly = false };
            session.SelectedEdition = session.Editions[1];
            session.Settings.WorkspaceRoot = @"C:\NTLike";
            session.Settings.RecentSources.AddRange([SampleImage.MediaRoot, BackupImage]);
            session.Settings.RecentPresets.AddRange([@"D:\Presets\postes-accueil-et-salles-de-reunion-2026.ntlike.json", @"D:\Presets\Portables.ntlike.json"]);
            host.Get<WorkspaceViewModel>().AdkRootInput = @"D:\Outils\ADK";
            dism.Mounted.AddRange(
            [
                Mounted(@"C:\NTLike\Mount\Browse2", SampleImage.InstallImage, 1, readWrite: false, "Needs Remount"),
                Mounted(@"C:\NTLike\Mount\Install", @"C:\NTLike\Media\sources\install.wim", 6, readWrite: true, "Invalid"),
                Mounted(@"D:\MDT\Montage", BackupImage, 1, readWrite: true, "Ok"),
            ]);
            ((FakeFileSystem)host.Get<IFileSystem>()).AddFile(@"C:\NTLike\Mount\Boot\Windows\System32\config\SYSTEM");

            // Preset à corriger, au nom trop long pour la barre latérale : avis sous la barre d'outils.
            var preset = new Preset { Name = "Postes de l'accueil et des salles de réunion 2026" };
            preset.Unattend.Enabled = true;
            preset.Unattend.TimeZone = "Fuseau inexistant";
            session.LoadPreset(preset, @"D:\Presets\postes-accueil-et-salles-de-reunion-2026.ntlike.json");
            session.MarkDirty();
            host.Get<PresetDocumentService>().CheckHealth();
        }),
    ];

    private static IEnumerable<WimImageInfo> ManyEditions()
    {
        string[] names =
        [
            "Windows 11 Éducation", "Windows 11 Éducation N", "Windows 11 Entreprise", "Windows 11 Entreprise N", "Windows 11 Professionnel",
            "Windows 11 Professionnel N", "Windows 11 Professionnel Éducation", "Windows 11 Professionnel Éducation N",
            "Windows 11 Professionnel pour les Stations de travail", "Windows 11 Professionnel N pour les Stations de travail",
        ];
        string[] ids =
        [
            "Education", "EducationN", "Enterprise", "EnterpriseN", "Professional", "ProfessionalN", "ProfessionalEducation",
            "ProfessionalEducationN", "ProfessionalWorkstation", "ProfessionalWorkstationN",
        ];
        for (var i = 0; i < names.Length; i++)
        {
            yield return new WimImageInfo
            {
                Index = i + 1,
                Name = names[i],
                Description = names[i],
                SizeBytes = 17_400_000_000 + (i * 91_000_000L),
                Architecture = i == 9 ? ImageArchitecture.Unknown : ImageArchitecture.Amd64,
                Version = "10.0.26200",
                Build = i == 8 ? 26100 : 26200,
                ServicePackBuild = 7462,
                EditionId = ids[i],
                InstallationType = "Client",
                Languages = i == 0 ? ["fr-FR", "en-US", "de-DE"] : ["fr-FR"],
                DefaultLanguage = "fr-FR",
                HasDetails = true,
            };
        }

        // Détails encore non lus : le résumé de DISM ne donne que le nom et la taille.
        yield return new WimImageInfo { Index = 11, Name = "Windows 11 IoT Entreprise", SizeBytes = 18_230_000_000 };
    }

    private static MountedImageInfo Mounted(string directory, string image, int index, bool readWrite, string status) =>
        new() { MountDir = directory, ImageFile = image, Index = index, ReadWrite = readWrite, Status = status };
}

/// <summary>Boîtes de dialogue des presets et dépôt de fichiers dans la vraie fenêtre.</summary>
public sealed class SourceWindowTests
{
    private const string LongPath = @"\\fichiers.contoso.lan\deploiement\presets\postes-accueil-et-salles-de-reunion-2026.ntlike.json";

    private static readonly PresetProperties Properties = new("Postes de l'accueil", "Sans applications grand public.", null)
    {
        Details = $"{LongPath}\nCréé le 4 mars 2026, enregistré le 5 mars 2026 à 09:05",
    };

    private static readonly PresetSaveWarning Warning = new(
        LongPath,
        ["Propriétés inconnues de cette version, qui seront perdues : components.futur.", "Le fichier contiendra des mots de passe ou des jetons en clair."],
        ReplacesFile: true);

    [Fact]
    public void TheTemplateDialogOffersEveryTemplate()
    {
        var templates = PresetTemplates.List();
        var (choice, problems) = Answer(d => d.ChooseTemplate(templates), dialog =>
        {
            var list = Find<ListBox>(dialog);
            Assert.Equal(templates.Count, list.Items.Count);
            if (Environment.GetEnvironmentVariable("NTLIKE_CAPTURES") is { Length: > 0 } captures)
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)dialog.ActualWidth, (int)dialog.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(dialog);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
                using var stream = System.IO.File.Create(System.IO.Path.Combine(captures, "modeles.png"));
                encoder.Save(stream);
            }

            Assert.Equal(templates[0].Name, Find<TextBox>(dialog).Text);
            list.SelectedIndex = 1;
            Assert.Equal(templates[1].Name, Find<TextBox>(dialog).Text);

            // Un nom saisi n'est pas remplacé par celui du modèle choisi ensuite ; sans nom, rien ne peut être créé.
            Find<TextBox>(dialog).Text = string.Empty;
            Assert.False(Button(dialog, "Créer").IsEnabled);
            Find<TextBox>(dialog).Text = "  Postes 2026 ";
            list.SelectedIndex = 2;
            Click(dialog, "Créer");
        });

        Assert.Equal(new PresetTemplateChoice(templates[2].Id, "Postes 2026"), choice);
        Assert.Empty(problems);
    }

    [Fact]
    public void ThePropertiesDialogReturnsTheEditedTexts()
    {
        var (edited, problems) = Answer(d => d.EditProperties(Properties), dialog =>
        {
            var fields = LayoutAudit.VisibleElements(dialog).OfType<TextBox>().ToList();
            Assert.Equal(["Postes de l'accueil", string.Empty, "Sans applications grand public."], fields.Select(f => f.Text));
            fields[0].Text = " ";
            Assert.False(Button(dialog, "OK").IsEnabled);
            fields[0].Text = "Accueil";
            fields[1].Text = "Service informatique";
            Click(dialog, "OK");
        });

        Assert.Equal(new PresetProperties("Accueil", "Sans applications grand public.", "Service informatique"), edited);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("Enregistrer sous…", true, PresetSaveChoice.SaveAs)]
    [InlineData("Enregistrer", true, PresetSaveChoice.Save)]
    [InlineData("Enregistrer", false, PresetSaveChoice.Save)]
    [InlineData(null, true, PresetSaveChoice.Cancel)]
    public void TheSaveWarningReturnsTheDecision(string? button, bool replacesFile, PresetSaveChoice expected)
    {
        var (choice, problems) = Answer<PresetSaveChoice?>(d => d.ConfirmSave(Warning with { ReplacesFile = replacesFile }), dialog =>
        {
            // Le bouton par défaut ne perd jamais rien.
            var safe = LayoutAudit.VisibleElements(dialog).OfType<Button>().Single(b => b.IsDefault);
            Assert.Equal(replacesFile ? "Enregistrer sous…" : "Annuler", safe.Content);
            if (button is not null)
            {
                Click(dialog, button);
            }
        });

        Assert.Equal(expected, choice);
        Assert.Empty(problems);
    }

    /// <summary>
    /// Message envoyé par l'Explorateur à une fenêtre élevée : la page reçoit le dépôt par ses événements WPF habituels. Vérifie aussi que
    /// le constructeur interne de WPF utilisé par <see cref="ElevatedFileDrop"/> existe toujours.
    /// </summary>
    [Fact]
    public void AFileDroppedByWindowsReachesThePage()
    {
        var (source, errors) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Empty), new Size(1320, 860));
            session.Host.Main.SelectedPage = session.Host.Get<SourceViewModel>();
            WpfHost.Pump(TimeSpan.FromMilliseconds(150));

            var window = Application.Current.Windows.OfType<MainWindow>().Single();
            Assert.True(ElevatedFileDrop.Attach(window));
            Assert.True(PostMessage(new WindowInteropHelper(window).Handle, 0x0233, CreateDrop(700, 400, SampleImage.MediaRoot), IntPtr.Zero));
            WpfHost.PumpWhile(() => session.Host.Session.SourcePath is null, TimeSpan.FromSeconds(5));
            WpfHost.PumpWhile(() => session.Host.Main.Busy.IsBusy, TimeSpan.FromSeconds(5));
            return (session.Host.Session.SourcePath, session.TakeExceptions());
        });

        Assert.Empty(errors);
        Assert.Equal(SampleImage.MediaRoot, source);
    }

    /// <summary>Outils et droits de la vraie machine (Windows de l'intégration continue) : aucune hypothèse sur l'ADK ni sur les droits.</summary>
    [Fact]
    public void TheToolsOfThisMachineAreDescribed()
    {
        using var host = new TestHost();
        var provider = new WindowsToolStatusProvider(WindowsToolStatusProvider.CreateLocator(() => null), host.Session);

        var report = provider.GetTools();
        var elevation = provider.GetElevation();

        Assert.Equal(["DISM", "Windows PowerShell", "oscdimg", "Module WinPE"], report.Items.Select(i => i.Name));
        Assert.All(report.Items, i => Assert.False(string.IsNullOrWhiteSpace(i.Summary + i.Path)));
        Assert.All(report.Items, i => Assert.NotEqual(ToolAvailability.Unknown, i.Availability));
        Assert.Equal(ToolAvailability.Available, report.Items[0].Availability);
        Assert.DoesNotContain("prochain démarrage", report.Items[0].Summary, StringComparison.Ordinal);
        Assert.NotNull(report.IsAdkInstalled);
        Assert.Equal(!elevation.IsElevated, elevation.CanRestartElevated);
        Assert.Equal(report.Items, provider.GetTools(refresh: true).Items);
    }

    [Fact]
    public void TheChosenAdkFolderIsUsed()
    {
        const string Adk = @"D:\Outils\ADK\Assessment and Deployment Kit\Deployment Tools\amd64";
        const string SystemDism = @"C:\Windows\System32\dism.exe";
        string? chosen = null;
        var machine = new ToolProbe
        {
            SystemRoot = @"C:\Windows",
            FileExists = path => path is SystemDism or Adk + @"\DISM\dism.exe" or Adk + @"\Oscdimg\oscdimg.exe",
            DirectoryExists = path => Adk.StartsWith(path, StringComparison.OrdinalIgnoreCase),
            GetFileVersion = path => new Version(10, 0, path == SystemDism ? 22621 : 26100, 1),
        };
        var locator = new WindowsToolLocator(WindowsToolStatusProvider.WithAdkRoot(machine, () => chosen));
        using var host = new TestHost();
        var provider = new WindowsToolStatusProvider(locator, host.Session);
        Assert.Equal(("10.0.22621.1, Windows", false), (provider.GetTools().Items[0].Summary, provider.GetTools().IsAdkInstalled));

        chosen = @"D:\Outils\ADK\Assessment and Deployment Kit";
        var report = provider.GetTools(refresh: true);

        // DismService garde le DISM trouvé au démarrage : la page le dit.
        Assert.Equal(
            "10.0.26100.1, ADK (Windows : 10.0.22621.1), au prochain démarrage de NTLike",
            report.Items[0].Summary);
        Assert.Equal((true, Adk + @"\Oscdimg\oscdimg.exe"), (report.IsAdkInstalled, locator.OscdimgPath));
        Assert.Contains("sans module WinPE", report.AdkSummary, StringComparison.Ordinal);
    }

    /// <summary>Ouvre une boîte modale, laisse <paramref name="act"/> y répondre, puis la ferme si elle est encore ouverte.</summary>
    /// <returns>La réponse de la boîte et ses défauts : liaisons fausses, textes coupés.</returns>
    private static (T? Result, List<string> Problems) Answer<T>(Func<WpfPresetDialogs, T?> show, Action<Window> act) => WpfHost.Run(() =>
    {
        var problems = new List<string>();
        Exception? failure = null;
        using var listener = BindingErrorListener.Attach();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.GetType().Namespace == "Ntlike.Gui.Dialogs") is not { } dialog)
            {
                return;
            }

            timer.Stop();
            try
            {
                problems.AddRange(LayoutAudit.Inspect((FrameworkElement)dialog.Content));
                act(dialog);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (dialog.IsVisible)
            {
                dialog.Close();
            }
        };
        timer.Start();
        var result = show(new WpfPresetDialogs());
        timer.Stop();
        problems.AddRange(listener.TakeErrors());
        return failure is null ? (result, problems) : throw new InvalidOperationException("Échec dans la boîte de dialogue : " + failure.Message, failure);
    });

    private static T Find<T>(Window dialog)
        where T : FrameworkElement => LayoutAudit.VisibleElements(dialog).OfType<T>().First();

    private static Button Button(Window dialog, string text) =>
        LayoutAudit.VisibleElements(dialog).OfType<Button>().Single(b => text.Equals(b.Content));

    private static void Click(Window dialog, string text) => Button(dialog, text).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    /// <summary>Mémoire partagée d'un <c>WM_DROPFILES</c> : structure DROPFILES, puis les chemins terminés par deux zéros.</summary>
    private static IntPtr CreateDrop(int x, int y, params string[] files)
    {
        const int HeaderSize = 20;
        const uint Movable = 2;
        var paths = Encoding.Unicode.GetBytes(string.Join('\0', files) + "\0\0");
        var memory = GlobalAlloc(Movable, (nuint)(HeaderSize + paths.Length));
        var data = GlobalLock(memory);
        Marshal.WriteInt32(data, 0, HeaderSize);
        Marshal.WriteInt32(data, 4, x);
        Marshal.WriteInt32(data, 8, y);
        Marshal.WriteInt32(data, 12, 0);
        Marshal.WriteInt32(data, 16, 1);
        Marshal.Copy(paths, 0, data + HeaderSize, paths.Length);
        _ = GlobalUnlock(memory);
        return memory;
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, nuint size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr memory);
}
