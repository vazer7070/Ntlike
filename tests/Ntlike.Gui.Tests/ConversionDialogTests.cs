using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Finish;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Tests.Scenarios;
using Ntlike.Gui.Views.Conversion;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests;

/// <summary>Fenêtre « Convertir » affichée pour de vrai, dans chacun de ses états, et menu d'une édition de la page « Source ».</summary>
public class ConversionDialogTests
{
    private const string Iso = @"D:\ISO\Win11_24H2_French_x64.iso";

    private const string Wim = @"D:\Images\install.wim";

    private static readonly Size Normal = new(860, 680);

    private static readonly Size Minimum = new(720, 520);

    public static TheoryData<string> States => ["vide", "fichier", "swm", "iso", "reunion", "renommer", "disque", "capture", "linux", "illisible", "en-cours", "terminee", "echec", "occupe"];

    [Theory]
    [MemberData(nameof(States))]
    public void EveryStateIsShownWithoutErrorNorCutText(string state)
    {
        var problems = WpfHost.Run(() => new[] { Normal, Minimum }.SelectMany(size => Show(state, size)).ToList());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>Le bouton d'une ligne la choisit et ouvre le même menu que le clic droit, dont les commandes sont liées.</summary>
    [Fact]
    public void EditionButton_OpensTheMenuOfItsRow()
    {
        var (selected, isOpen, items) = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.Get(GuiScenario.Image), new Size(1320, 860));
            var page = session.Host.Main.Pages.OfType<SourceViewModel>().Single();
            session.Host.Main.SelectedPage = page;
            WpfHost.Pump(TimeSpan.FromMilliseconds(300));
            var grid = LayoutAudit.VisibleElements(session.Window).OfType<DataGrid>().First(g => g.Name == "EditionsGrid");
            var button = LayoutAudit.VisibleElements(grid).OfType<Button>().Last();
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            WpfHost.Pump(TimeSpan.FromMilliseconds(200));
            var menu = grid.ContextMenu!;
            var result = (page.SelectedEdition?.Index, menu.IsOpen, menu.Items.OfType<MenuItem>().Select(i => (i.Header.ToString(), i.Command is not null, i.IsEnabled)).ToList());
            menu.IsOpen = false;
            return result;
        });

        Assert.Equal((6, true), (selected, isOpen));
        Assert.Equal(["Convertir…", "Renommer…", "Dupliquer…", "Supprimer…", "Monter l'image"], items.Select(i => i.Item1));
        Assert.All(items, i => Assert.True(i.Item2));
        Assert.All(items.Take(4), i => Assert.True(i.Item3));
    }

    /// <param name="inspect">Gestes à faire dans la fenêtre ouverte.</param>
    internal static List<string> Show(string state, Size size, Action<Window, TestHost>? inspect = null)
    {
        using var listener = BindingErrorListener.Attach();
        using var host = new TestHost(services =>
        {
            services.AddSingleton<IUiDispatcher, WpfDispatcher>();
            services.AddSingleton<IFileSystem>(SampleImage.CreateFiles());
            services.AddSingleton<ConversionSourceRead>(ConversionScenarios.Read);
            services.AddSingleton<LinuxImageRead>((path, _, _) => path.EndsWith("ubuntu.iso", StringComparison.Ordinal) ? LinuxSamples.UbuntuDesktop() : null);
            services.AddSingleton<IPlanInputs>(NoPlanInputs.Instance);
        });
        var runs = host.Get<PlanRunService>();
        var viewModel = host.Get<ConversionViewModel>();
        var dialog = new ConversionDialog(viewModel)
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
            dialog.Show();
            _ = viewModel.LoadAsync(state switch
            {
                "vide" => new ConversionStart(),
                "iso" => new ConversionStart(Iso),
                "reunion" => new ConversionStart(Iso, @"D:\ISO\Win10.iso"),
                "renommer" => new ConversionStart(Wim) { Edition = 6, Change = EditionChange.Rename },
                "capture" => new ConversionStart(@"D:\VM\modele.vhdx"),
                "linux" => new ConversionStart(@"D:\ISO\ubuntu.iso"),
                "illisible" => new ConversionStart(Wim, @"D:\Images\illisible.wim"),
                _ => new ConversionStart(Wim),
            });
            WpfHost.PumpWhile(() => viewModel.IsReading, TimeSpan.FromSeconds(10));
            switch (state)
            {
                case "swm":
                    viewModel.Target = viewModel.Targets.First(t => t.Value.Format == InstallImageFormat.Swm).Value;
                    break;
                case "iso":
                case "reunion":
                    viewModel.Target = viewModel.Targets.First(t => t.Value.Result == ConversionResult.Iso).Value;
                    break;
                case "disque":
                    viewModel.Target = viewModel.Targets.First(t => t.Value.Result == ConversionResult.VirtualDisk).Value;
                    viewModel.Editions[1].IsChecked = viewModel.Editions[2].IsChecked = false;
                    break;
                case "en-cours" or "terminee" or "echec":
                    Run(state, runs, viewModel);
                    break;
                case "occupe":
                    runs.IsRunning = true;
                    break;
            }

            // Le contrôle attend la fin de la frappe.
            WpfHost.Pump(TimeSpan.FromMilliseconds(600));
            if (inspect is not null)
            {
                inspect(dialog, host);
                return [.. listener.TakeErrors()];
            }

            if (Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } folder)
            {
                Capture(dialog, Path.Combine(folder, $"Convertir-{state}-{size.Width:0}x{size.Height:0}.png"));
            }

            return [.. listener.TakeErrors(), .. LayoutAudit.Inspect((FrameworkElement)dialog.Content).Select(p => $"{state} {size.Width:0}x{size.Height:0} : {p}")];
        }
        finally
        {
            dialog.Close();
        }
    }

    /// <summary>Suivi d'une conversion dont rien n'est exécuté.</summary>
    private static void Run(string state, PlanRunService runs, ConversionViewModel viewModel)
    {
        var plan = ConversionPlanner.BuildPlan(viewModel.CreateRequest(viewModel.Destination), DefaultToolLocator.Instance, NoPlanInputs.Instance);
        var run = new PlanRun(plan, new PlanRunOptions(), new DateTimeOffset(2026, 12, 22, 14, 5, 0, TimeSpan.FromHours(1)), @"C:\NTLike\Logs\ntlike-20261222-140500.log");
        runs.Current = run;
        runs.IsRunning = true;
        viewModel.Follow(run, viewModel.Destination);
        run.OnStepStarted(plan.Steps[0]);
        run.OnStepCompleted(plan.Steps[0], StepOutcome.Succeeded, TimeSpan.FromSeconds(4), null, []);
        run.OnStepStarted(plan.Steps[1]);
        run.OnActionStarted(plan.Steps[1], plan.Steps[1].Actions[0]);
        run.OnProgress(42);
        if (state == "en-cours")
        {
            return;
        }

        run.Complete(state == "terminee"
            ? new ExecutionResult { Success = true, Completed = true, Duration = TimeSpan.FromMinutes(9) }
            : new ExecutionResult { Error = "Étape 2 « Édition 1 » : dism.exe a échoué (0x80070070). Espace disque insuffisant.", ErrorCode = ExecutionErrorCodes.StepFailed });
        runs.IsRunning = false;
    }

    private static void Capture(Window window, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
