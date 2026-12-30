using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Compose;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Downloads;

/// <summary>Service réel des compositions, sur une image de départ du disque : rien n'est téléchargé.</summary>
public sealed class CompositionsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-compo-").FullName;
    private readonly TestHost _host = new();

    public CompositionsTests() => _host.Get<AppSettings>().WorkspaceRoot = Path.Combine(_folder, "atelier");

    private ICompositions Real => _host.Services.GetServices<ICompositions>().OfType<Compositions>().Single();

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_folder);
    }

    [Fact]
    public void A_renamed_composition_keeps_its_image()
    {
        var store = new CompositionStore(_host.Get<BuildService>().Layout.Root);
        Real.Save(new Composition { Name = "Avant", Languages = ["fr-FR"] }, null);
        store.Save("Avant", new CompositionState { Version = "26300.1", Path = @"D:\a.iso" });

        Real.Save(new Composition { Name = "Après", Languages = ["fr-FR"] }, "Avant");

        var kept = Assert.Single(Real.List());
        Assert.Equal(("Après", "26300.1"), (kept.Composition.Name, kept.State.Version));
        Assert.Null(Real.ReportOf(kept));

        if (OperatingSystem.IsWindows())
        {
            // Une autre casse désigne les mêmes fichiers.
            Real.Save(kept.Composition with { Name = "APRÈS" }, "Après");
            Assert.Equal(("APRÈS", "26300.1"), (Assert.Single(Real.List()).Composition.Name, Real.List()[0].State.Version));
        }

        Real.Delete("Après");
        Assert.Empty(Real.List());
    }

    [Fact]
    public async Task What_a_build_asks_is_read_with_the_services_of_the_application()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "support", "sources"));
        new TestWim().Image("Core", "26200.8000").Image("Professional", "26200.8000").Save(Path.Combine(_folder, "support", "sources", "install.wim"));
        File.WriteAllText(Path.Combine(_folder, "support", "setup.exe"), "MZ");
        var composition = new Composition { Name = "Du disque", Source = Path.Combine(_folder, "support"), Languages = ["fr-FR"], Editions = ["Professional"], Updates = CompositionUpdates.AsPublished };

        var look = await Real.LookAsync(composition, CancellationToken.None);

        Assert.True(look.IsNeeded);
        Assert.Equal(0, look.DownloadBytes);
        Assert.True(look.DiskBytes > 0 && look.Duration > TimeSpan.Zero);
        Assert.EndsWith("Du disque.iso", look.Output, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            var outcome = await Real.BuildAsync(composition, new ComposeOptions(), CancellationToken.None);
            Assert.Equal((CompositionOutcomeState.Refused, "La construction d'une image demande Windows."), (outcome.State, outcome.Error));
        }
    }
}
