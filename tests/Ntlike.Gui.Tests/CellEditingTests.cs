using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Ntlike.App.ViewModels.Linux;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests;

/// <summary>Case d'un tableau en cours de saisie : les raccourcis de la liste ne la ferment pas, et la quitter l'écrit.</summary>
public class CellEditingTests
{
    /// <summary>Alt+Bas déplaçait la ligne : la case se fermait sans rien écrire, et la grille refusait ensuite tout tri.</summary>
    [Fact]
    public void MovingTheRow_KeepsTheOpenCell_ThenLeavingItWritesIt()
    {
        var (before, during, isOpen, after) = WpfHost.Run(() =>
        {
            using var doubles = new GestureDoubles();
            using var session = new GuiSession(doubles.Protect(GuiScenario.Get("linux-fichiers")), new Size(1320, 1400));
            var page = session.Host.Main.VisiblePages.OfType<LinuxFilesViewModel>().Single();
            var grid = session.Show(page, audit: false)
                .Select(_ => LayoutAudit.VisibleElements(session.Window).OfType<DataGrid>().FirstOrDefault(g => g.Name == "Lines")).First(g => g is not null)!;
            var lines = session.Host.Session.Preset.Linux.Files.Remove;
            var initial = lines.ToList();
            grid.SelectedIndex = 1;
            var cell = (DataGridCell)grid.Columns[0].GetCellContent(grid.Items[1]).Parent;
            cell.Focus();
            KeyAudit.Play(cell, Key.F2, ModifierKeys.None);
            var box = (TextBox)grid.Columns[0].GetCellContent(grid.Items[1]);
            WindowWalk.Type(box, "/opt/essai");

            KeyAudit.Play(box, Key.Down, ModifierKeys.Alt);
            KeyAudit.Play(box, Key.Up, ModifierKeys.Alt);
            WpfHost.Pump(TimeSpan.FromMilliseconds(20));
            var (typing, isVisible) = (lines.ToList(), box.IsVisible);

            WindowWalk.FieldsOf(session.Window).First(b => b.Name == "SearchBox").Focus();
            WpfHost.Pump(TimeSpan.FromMilliseconds(20));
            return (initial, typing, isVisible, lines.ToList());
        });

        Assert.Equal(before, during);
        Assert.True(isOpen, "La case s'est fermée.");
        before[1] = "/opt/essai";
        Assert.Equal(before, after);
    }
}
