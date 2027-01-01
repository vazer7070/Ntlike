using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Gui.Infrastructure;
using Ntlike.Gui.Tests.Infrastructure;
using Ntlike.Gui.Views.Integrate;
using Microsoft.Extensions.DependencyInjection;

namespace Ntlike.Gui.Tests;

/// <summary>Boîte « Pack de pilotes » affichée pour de vrai ; mêmes captures que <see cref="PagesTests"/>.</summary>
public class DriverPackPickerDialogTests
{
    private static readonly Size Normal = new(940, 600);

    private static readonly Size Minimum = new(760, 480);

    [Theory]
    [InlineData("modele")]
    [InlineData("tous")]
    [InlineData("adresse")]
    [InlineData("panne")]
    public void EveryStateIsShownWithoutErrorNorCutText(string state)
    {
        var problems = WpfHost.Run(() => new[] { Normal, Minimum }.SelectMany(size => Show(state, size)).ToList());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void ChoosingClosesTheDialog()
    {
        var closed = WpfHost.Run(() =>
        {
            var isClosed = false;
            Show("modele", Normal, (dialog, viewModel) =>
            {
                dialog.Closed += (_, _) => isClosed = true;
                viewModel.ChooseCommand.Execute(null);
            });
            return isClosed;
        });

        Assert.True(closed);
    }

    internal static List<string> Show(string state, Size size, Action<Window, DriverPackPickerViewModel>? act = null, Action<Window, TestHost>? inspect = null)
    {
        using var listener = BindingErrorListener.Attach();
        using var host = new TestHost(services => services.AddSingleton<Ntlike.App.Services.IUiDispatcher, WpfDispatcher>());
        host.Session.Editions.Add(new WimImageInfo { Index = 6, Name = "Windows 11 Professionnel", Architecture = ImageArchitecture.Amd64, Build = 26100 });
        host.DriverPacks.Failure = state == "panne" ? "hpia.hpcloud.hp.com ne répond pas." : null;
        var viewModel = host.Get<DriverPackPickerViewModel>();
        var dialog = new DriverPackPickerDialog(viewModel)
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
            _ = viewModel.LoadAsync(
                state == "modele" ? new DriverPackQuery { Model = "Latitude 5450" } : null,
                state == "adresse" ? new DriverPackReference { Manufacturer = "Fujitsu", Model = "Lifebook U7413", Address = "https://pilotes.exemple.fr/lifebook-u7413-windows-11-24h2.zip" } : null);
            WpfHost.Pump(TimeSpan.FromMilliseconds(400));
            if (inspect is not null)
            {
                inspect(dialog, host);
                return [.. listener.TakeErrors()];
            }

            if (act is not null)
            {
                act(dialog, viewModel);
                return [];
            }

            if (Environment.GetEnvironmentVariable("NTLIKE_GUI_SNAPSHOTS") is { Length: > 0 } folder)
            {
                Capture(dialog, Path.Combine(folder, $"DriverPack-{state}-{size.Width:0}x{size.Height:0}.png"));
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
}
