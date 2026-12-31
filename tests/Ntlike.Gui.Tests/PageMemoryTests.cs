using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Ntlike.App.ViewModels;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Une page quittée ne reste pas en mémoire : la fenêtre peut rester ouverte toute la journée.</summary>
public sealed class PageMemoryTests
{
    [Fact]
    public void PagesThatWereLeft_AreFreed()
    {
        var kept = WpfHost.Run(() =>
        {
            using var session = new GuiSession(GuiScenario.All.Single(s => s.Name == GuiScenario.Image), new Size(1320, 900));
            var pages = session.Host.Main.VisiblePages.ToList();
            var views = pages.Select(p => (Name: GuiSession.ShortName(p), View: Leave(session, p))).ToList();
            session.Host.Main.SelectedPage = pages[0];
            WpfHost.PumpWhile(() => Collected() && views.Any(v => v.View.IsAlive), TimeSpan.FromSeconds(20));
            return views.Where(v => v.View.IsAlive).Select(v => v.Name).ToList();
        });

        Assert.Empty(kept);
    }

    /// <summary>Affiche la page, puis n'en garde qu'une référence faible.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Leave(GuiSession session, PageViewModel page)
    {
        foreach (var _ in session.Show(page, audit: false))
        {
        }

        return new WeakReference(session.FindView(page) ?? throw new InvalidOperationException($"{page.GetType().Name} sans vue."));
    }

    private static bool Collected()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
        return true;
    }
}
