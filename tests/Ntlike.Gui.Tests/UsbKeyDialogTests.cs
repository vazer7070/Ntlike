using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Usb;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Usb;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Tests.Scenarios;
using Ntlike.Gui.Views.Usb;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests;

/// <summary>Boîte « Clé USB » affichée pour de vrai, dans chacun de ses états ; mêmes captures que <see cref="PagesTests"/>.</summary>
public class UsbKeyDialogTests
{
    private const string Source = @"D:\Images\Windows 11 Professionnel 24H2 français x64.iso";

    private const string LinuxSource = @"D:\Images\ubuntu-24.04.5.1-desktop-amd64.iso";

    private static readonly Size Normal = new(740, 560);

    private static readonly Size Minimum = new(620, 480);

    public static TheoryData<string> States => ["cles", "tous", "erreur", "aucune", "lecture-refusee", "creation", "prete", "echec", "occupe", "linux", "linux-fichiers"];

    [Theory]
    [MemberData(nameof(States))]
    public void EveryStateIsShownWithoutErrorNorCutText(string state)
    {
        var problems = WpfHost.Run(() => new[] { Normal, Minimum }.SelectMany(size => Show(state, size)).ToList());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void ADiskInUseCannotBeSelected()
    {
        var enabled = WpfHost.Run(() =>
        {
            List<bool> result = [];
            Show("tous", Normal, (dialog, _) => result.AddRange(LayoutAudit.VisibleElements(dialog).OfType<ListBoxItem>().Select(i => i.IsEnabled)));
            return result;
        });

        Assert.Equal([false, true, true, true], enabled);
    }

    internal static List<string> Show(string state, Size size, Action<Window, TestHost>? inspect = null)
    {
        using var listener = BindingErrorListener.Attach();
        using var host = new TestHost(services =>
        {
            services.AddSingleton<Ntlike.App.Services.IUiDispatcher, WpfDispatcher>();
            services.AddSingleton<IUsbDiskReader>(new Reader(state));
            services.AddSingleton<IFileSystem>(SampleImage.CreateFiles());
            if (state.StartsWith("linux", StringComparison.Ordinal))
            {
                services.AddSingleton<LinuxImageRead>((_, _, _) => LinuxSamples.UbuntuDesktop());
            }

            if (state != "erreur")
            {
                // L'image n'existe pas : seul l'état « erreur » le montre.
                services.AddSingleton<IPlanInputs>(NoPlanInputs.Instance);
            }
        });
        var run = state is "creation" or "prete" or "echec" ? UsbScenarios.Copying(host) : null;
        var viewModel = host.Get<UsbKeyViewModel>();
        viewModel.ShowAllDisks = state == "tous";
        var dialog = new UsbKeyDialog(viewModel)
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
            _ = viewModel.LoadAsync(state.StartsWith("linux", StringComparison.Ordinal) ? LinuxSource : Source, "Windows 11 Professionnel");
            WpfHost.Pump(TimeSpan.FromMilliseconds(100));
            if (state is not ("aucune" or "lecture-refusee"))
            {
                viewModel.SelectedDisk = viewModel.Disks.First(d => d.CanSelect);
            }

            var service = host.Get<Ntlike.App.Services.Finish.PlanRunService>();
            switch (state)
            {
                case "linux-fichiers":
                    // Un choix fait pendant la lecture de l'image reste celui de l'utilisateur.
                    viewModel.Layout = UsbKeyLayout.GptFat32;
                    viewModel.IsPersistent = true;
                    break;
                case "erreur":
                    viewModel.Label = "A*B";
                    break;
                case "occupe":
                    service.IsRunning = true;
                    break;
                case "prete":
                    run!.OnWarning("Démarrage BIOS impossible : bootsect.exe est introuvable.");
                    run.Complete(new ExecutionResult { Success = true, Completed = true, Duration = TimeSpan.FromMinutes(9) });
                    service.IsRunning = false;
                    break;
                case "echec":
                    run!.Complete(new ExecutionResult { Error = "Étape 4 « Copie des fichiers » : le disque 2 a été débranché ou remplacé.", ErrorCode = ExecutionErrorCodes.StepFailed });
                    service.IsRunning = false;
                    break;
            }

            // Le contrôle attend la fin de la frappe.
            WpfHost.Pump(TimeSpan.FromMilliseconds(500));
            inspect?.Invoke(dialog, host);
            if (Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } folder && inspect is null)
            {
                Capture(dialog, Path.Combine(folder, $"UsbKey-{state}-{size.Width:0}x{size.Height:0}.png"));
            }

            return [.. listener.TakeErrors(), .. LayoutAudit.Inspect((FrameworkElement)dialog.Content).Select(p => $"{state} {size.Width:0}x{size.Height:0} : {p}")];
        }
        finally
        {
            dialog.Close();
        }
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

    private sealed class Reader(string state) : IUsbDiskReader
    {
        public Task<IReadOnlyList<UsbDisk>> ReadAsync(CancellationToken cancellationToken = default) => state switch
        {
            "aucune" => Task.FromResult<IReadOnlyList<UsbDisk>>([]),
            "lecture-refusee" => throw new UsbDiskException("Les disques n'ont pas pu être lus : accès refusé."),
            _ => Task.FromResult(UsbScenarios.Disks),
        };
    }
}
