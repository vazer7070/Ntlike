using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Views.Deploy;

/// <summary>FOG, importation de postes depuis un fichier CSV.</summary>
public partial class FogHostImportView : UserControl
{
    /// <summary>Hauteur gardée pour la liste des postes : titres et quelques lignes.</summary>
    private const double ListHeight = 150;

    public FogHostImportView()
    {
        InitializeComponent();
    }

    /// <summary>La liste occupe la place qui reste ; si les colonnes la prennent toute, la page défile.</summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        Body.Height = Math.Max(Scroll.ActualHeight, FileRow.ActualHeight + FileRow.Margin.Bottom + ColumnRows.ActualHeight + ListHeight);
}
