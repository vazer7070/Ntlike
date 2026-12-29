using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Views;

public partial class SecureBootView : UserControl
{
    /// <summary>Barre de défilement et bordures.</summary>
    private const double Reserved = 14;

    public SecureBootView() => InitializeComponent();

    /// <summary>
    /// Les trois premières colonnes se partagent la place qui reste. Des largeurs « * » ne le font pas : dans une grille groupée remplie avant d'être
    /// affichée, WPF les calcule sans place et réduit toutes les colonnes à leur minimum.
    /// </summary>
    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not DataGrid grid || !e.WidthChanged)
        {
            return;
        }

        DataGridColumn[] shared = [PlaceColumn, FilesColumn, SignedByColumn];
        var part = (e.NewSize.Width - Reserved - grid.Columns.Except(shared).Sum(c => c.Width.Value)) / 13;
        PlaceColumn.Width = Math.Max(PlaceColumn.MinWidth, part * 5);
        FilesColumn.Width = Math.Max(FilesColumn.MinWidth, part * 4);
        SignedByColumn.Width = Math.Max(SignedByColumn.MinWidth, part * 4);
    }
}
