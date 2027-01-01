using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Import;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Views.Exchange;

namespace Ntlike.Gui.Tests;

/// <summary>Fenêtres d'import, de comparaison, de versions et de copie anonyme, affichées pour de vrai ; mêmes captures que <see cref="PagesTests"/>.</summary>
public class ExchangeWindowTests
{
    internal const string AnswerFile = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
          <settings pass="windowsPE">
            <component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <UILanguage>fr-FR</UILanguage><InputLocale>040c:0000040c</InputLocale><SystemLocale>fr-FR</SystemLocale><UserLocale>fr-FR</UserLocale>
            </component>
            <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <UserData><AcceptEula>true</AcceptEula><Organization>Lycée professionnel Marie-Curie</Organization></UserData>
              <Diagnostics><OptIn>false</OptIn></Diagnostics>
            </component>
          </settings>
          <settings pass="specialize">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <ComputerName>SALLE-204</ComputerName><TimeZone>Tokyo Standard Time</TimeZone>
              <OEMInformation><Manufacturer>Atelier du lycée</Manufacturer><SupportURL>https://aide.exemple.fr</SupportURL></OEMInformation>
            </component>
          </settings>
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <OOBE><HideEULAPage>true</HideEULAPage><ProtectYourPC>3</ProtectYourPC></OOBE>
              <UserAccounts><LocalAccounts><LocalAccount wcm:action="add"><Name>Atelier</Name><Group>Administrators</Group><Password><Value>*SENSITIVE*DATA*DELETED*</Value></Password></LocalAccount></LocalAccounts></UserAccounts>
              <FirstLogonCommands><SynchronousCommand wcm:action="add"><Order>1</Order><CommandLine>cmd /c mkdir C:\Atelier</CommandLine></SynchronousCommand></FirstLogonCommands>
            </component>
          </settings>
          <!-- écrit à la main -->
        </unattend>
        """;

    private const string Rules = """
        [Settings]
        Priority=Model,Default
        [Default]
        OSInstall=YES
        TimeZoneName=Romance Standard Time
        OrgName=Lycée Curie
        TaskSequenceID=W11-24H2
        BackupShare=\\serveur\sauvegardes$
        [Latitude 5440]
        TaskSequenceID=W11-PORTABLE
        """;

    private static readonly Size Normal = new(1060, 680);

    private static readonly Size Minimum = new(780, 480);

    public static TheoryData<string> States => ["import", "import-remplacer", "import-non-repris", "import-remarques", "import-rien", "comparer", "comparer-remarques", "comparer-rien", "modifications", "modifications-rien", "versions", "versions-aucune", "copie", "copie-relire",
        "windows-import", "windows-comparer", "windows-modifications", "windows-chercher", "windows-versions", "windows-copie", "windows-copie-relire", "linux-import", "linux-comparer", "linux-modifications", "linux-versions", "linux-copie", "linux-copie-relire", "import-introuvable"];

    [Theory]
    [MemberData(nameof(States))]
    public void EveryWindowIsShownWithoutErrorNorCutText(string state)
    {
        var problems = WpfHost.Run(() => new[] { Normal, Minimum }.SelectMany(size => Show(state, size)).ToList());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void AValidatedWindowCloses()
    {
        var closed = WpfHost.Run(() =>
        {
            using var host = new TestHost();
            var viewModel = Create("copie", host, new DirectoryInfo(Path.GetTempPath()));
            var window = new ExchangeWindow(viewModel) { ShowActivated = false };
            var result = false;
            window.Closed += (_, _) => result = true;
            window.Show();
            ((AnonymousCopyViewModel)viewModel).SaveCommand.Execute(null);
            WpfHost.Pump(TimeSpan.FromMilliseconds(100));
            return result;
        });

        Assert.True(closed);
    }

    [Fact]
    public void EnterInTheSearch_DoesNotValidateTheWindow()
    {
        var accepted = WpfHost.Run(() =>
        {
            using var host = new TestHost();
            var states = new List<bool>();
            foreach (var state in new[] { "import", "copie" })
            {
                var viewModel = Create(state, host, new DirectoryInfo(Path.GetTempPath()));
                var window = new ExchangeWindow(viewModel);
                window.Show();
                WpfHost.Pump(TimeSpan.FromMilliseconds(200));
                var search = Descendants(window).OfType<TextBox>().First(b => (string)b.GetValue(System.Windows.Automation.AutomationProperties.NameProperty) == "Rechercher");
                Keyboard.Focus(search);
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search)!, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
                WpfHost.Pump(TimeSpan.FromMilliseconds(100));
                states.Add(viewModel.IsAccepted);
                if (!viewModel.IsAccepted)
                {
                    window.Close();
                }
            }

            return states;
        });

        Assert.Equal([false, false], accepted);
    }

    [Fact]
    public void ThePresetMenuOpensUnderItsButton()
    {
        var (headers, enabled) = WpfHost.Run(() =>
        {
            using var host = new TestHost();
            var window = new MainWindow(host.Get<AppLifetime>()) { DataContext = host.Main, ShowActivated = false };
            window.Show();
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            var button = (Button)window.FindName("PresetMenuButton");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            WpfHost.Pump(TimeSpan.FromMilliseconds(300));
            var menu = button.ContextMenu!;
            if (menu.IsOpen && Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } output)
            {
                Capture(menu, Path.Combine(output, "Exchange-menu.png"));
            }

            var items = menu.Items.OfType<MenuItem>().ToList();
            var result = (items.Where(_ => menu.IsOpen).Select(i => (string)i.Header).ToList(), items.Where(i => i.IsEnabled).Select(i => (string)i.Header).ToList());
            menu.IsOpen = false;
            window.Close();
            return result;
        });

        Assert.Equal(8, headers.Count);

        // Aucune image montée, preset jamais enregistré : ni image à lire, ni versions.
        Assert.Contains("Importer un fichier…", enabled);
        Assert.DoesNotContain("Versions…", enabled);
        Assert.DoesNotContain("Importer l'image montée", enabled);
    }

    /// <param name="inspect">Gestes à faire dans la fenêtre ouverte.</param>
    internal static List<string> Show(string state, Size size, Action<Window, TestHost>? inspect = null)
    {
        using var listener = BindingErrorListener.Attach();
        using var host = new TestHost();
        var folder = Directory.CreateTempSubdirectory("ntlike-versions-");
        var window = new ExchangeWindow(Create(state, host, folder))
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowActivated = false,
            Left = 0,
            Top = 0,
            Width = size.Width,
            Height = size.Height,
        };
        try
        {
            window.Show();
            WpfHost.Pump(TimeSpan.FromMilliseconds(400));
            if (state.EndsWith("relire", StringComparison.Ordinal) && Descendants(window).OfType<TabControl>().FirstOrDefault() is { } tabs)
            {
                tabs.SelectedIndex = 1;
                WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            }

            if (inspect is not null)
            {
                inspect(window, host);
                return [.. listener.TakeErrors()];
            }

            if (Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } output)
            {
                Capture(window, Path.Combine(output, $"Exchange-{state}-{size.Width:0}x{size.Height:0}.png"));
            }

            return [.. listener.TakeErrors(), .. LayoutAudit.Inspect((FrameworkElement)window.Content).Select(p => $"{state} {size.Width:0}x{size.Height:0} : {p}")];
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    private static ExchangeWindowViewModel Create(string state, TestHost host, DirectoryInfo folder)
    {
        var current = Current();
        if (state.Split('-') is ["windows" or "linux", ..] parts)
        {
            return CreateFull(parts[0] == "linux" ? PresetSystem.Linux : PresetSystem.Windows, state[(parts[0].Length + 1)..], host, folder);
        }

        switch (state)
        {
            case "comparer":
                return new PresetComparisonViewModel(current, Read(AnswerFile, @"D:\Atelier\autounattend.xml").Preset, @"D:\Presets\salle-204.ntlike.json");
            case "comparer-remarques":
                var text = PresetSerializer.Save(Read(AnswerFile, @"D:\Atelier\autounattend.xml").Preset).Replace("\"timeZone\"", "\"timeZoen\"", StringComparison.Ordinal);
                var loaded = PresetSerializer.Load(text);
                return new PresetComparisonViewModel(current, loaded.Preset, @"D:\Presets\salle-204.ntlike.json", loaded.Issues);
            case "comparer-rien":
                return new PresetComparisonViewModel(current, Current(), @"D:\Presets\salle-204.ntlike.json");
            case "modifications":
                var changes = new PresetChangesViewModel(() => current, new Preset(), (_, _) => { });
                changes.Differences.SelectedRow = changes.Differences.SelectedPart!.Rows[0];
                return changes;
            case "modifications-rien":
                return new PresetChangesViewModel(() => new Preset(), null, (_, _) => { });
            case "versions" or "versions-aucune":
                var history = new PresetHistory(folder.FullName);
                var path = Path.Combine(folder.FullName, "salle-204.ntlike.json");
                if (state == "versions")
                {
                    history.Record(path, new Preset { Name = "Salle 204" }, BuildIdentity.For("Salle 204", new DateTimeOffset(2026, 12, 12, 9, 15, 0, TimeSpan.Zero), @"C:\NTLike"));
                    history.Record(path, Read(AnswerFile, "autounattend.xml").Preset, BuildIdentity.For("Salle 204", new DateTimeOffset(2026, 12, 20, 14, 5, 0, TimeSpan.Zero), @"C:\NTLike"));
                }

                return new PresetHistoryViewModel(history.List(path), current, @"D:\Presets\salle-204.ntlike.json", host.Dialogs);
            case "copie" or "copie-relire":
                return new AnonymousCopyViewModel(current);
        }

        var import = state switch
        {
            "import-non-repris" => Read(Rules, @"D:\DeploymentShare\Control\CustomSettings.ini"),
            "import-rien" => Read(PresetSerializer.Save(new Preset()), @"D:\Presets\vide.ntlike.json"),
            _ => Read(AnswerFile, @"D:\Atelier\autounattend.xml"),
        };
        var viewModel = new PresetImportViewModel(import, current, host.Dialogs);
        viewModel.SelectedTab = state == "import-non-repris" ? 1 : state == "import-remarques" ? 2 : 0;
        viewModel.SearchText = state == "import-introuvable" ? "bitlocker" : string.Empty;
        if (state == "import" && viewModel.SelectedPart is { } part)
        {
            part.Mode = PresetMergeMode.Complete;
        }

        return viewModel;
    }

    /// <summary>Mêmes fenêtres avec des presets dont chaque réglage est rempli.</summary>
    private static ExchangeWindowViewModel CreateFull(PresetSystem system, string state, TestHost host, DirectoryInfo folder)
    {
        var shown = system == PresetSystem.Linux ? "Linux : installation" : "Fichier de réponses";
        var (current, other) = (Full(system, 0), Full(system, 1));
        switch (state)
        {
            case "import":
                var import = new PresetImportViewModel(Read(PresetSerializer.Save(other), @"D:\Presets\complet.ntlike.json"), current, host.Dialogs);
                import.SelectedPart = import.Parts.Single(p => p.Title.StartsWith(shown, StringComparison.Ordinal));
                return import;
            case "comparer" or "chercher":
                var comparison = new PresetComparisonViewModel(current, other, @"D:\Presets\complet.ntlike.json");
                comparison.Differences.SelectedPart = comparison.Differences.Parts.Single(p => p.Title.StartsWith(shown, StringComparison.Ordinal));
                comparison.Differences.SearchText = state == "chercher" ? "mot de passe" : string.Empty;
                return comparison;
            case "modifications":
                var changes = new PresetChangesViewModel(() => current, null, (_, _) => { });
                changes.Differences.SelectedPart = changes.Differences.Parts.MaxBy(p => p.Rows.Count);
                return changes;
            case "versions":
                var history = new PresetHistory(folder.FullName);
                var path = Path.Combine(folder.FullName, "complet.ntlike.json");
                history.Record(path, new Preset { System = system }, BuildIdentity.For("Complet", new DateTimeOffset(2026, 12, 20, 14, 5, 0, TimeSpan.Zero), @"C:\NTLike"));
                return new PresetHistoryViewModel(history.List(path), current, @"D:\Presets\complet.ntlike.json", host.Dialogs);
            default:
                var copy = new AnonymousCopyViewModel(current);
                copy.Differences.SelectedPart = copy.Differences.Parts.FirstOrDefault(p => p.Title.StartsWith(shown, StringComparison.Ordinal)) ?? copy.Differences.SelectedPart;
                return copy;
        }
    }

    private static Preset Full(PresetSystem system, int variant)
    {
        var preset = PresetFiller.Full(variant, path => path.EndsWith("ommandLine", StringComparison.Ordinal) ? $@"cmd /c mkdir C:\Atelier{variant}" : path.EndsWith("ath", StringComparison.Ordinal) ? $@"D:\Atelier\fichier{variant}.dat" : $"Atelier {variant + 1}");
        preset.System = system;
        return preset;
    }

    private static PresetImport Read(string text, string source) => PresetImporter.Read(Encoding.UTF8.GetBytes(text), source);

    private static Preset Current() => new()
    {
        Name = "Salle 204",
        Description = "Postes de M. Dupont, salle 204.",
        Unattend =
        {
            Enabled = true,
            FirstLogonCommands = { new() { CommandLine = @"net use P: \\srv-curie\commun" } },
            TimeZone = "UTC",
            RegisteredOrganization = "Lycée Curie",
            LocalAccounts = { new() { Name = "Technicien", Password = SecretValue.FromPlain("Motdepasse1") } },
        },
        Registry = { Tweaks = { "disable-telemetry" } },
        Components = { RemoveAppx = { "Microsoft.BingNews" } },
    };

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var inner in Descendants(child))
            {
                yield return inner;
            }
        }
    }

    private static void Capture(FrameworkElement window, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
