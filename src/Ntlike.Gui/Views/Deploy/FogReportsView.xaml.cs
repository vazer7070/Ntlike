using System.Windows;
using System.Windows.Controls;

namespace Ntlike.Gui.Views.Deploy;

public partial class FogReportsView : UserControl
{
    /// <summary>En dessous, le modèle, l'image et le domaine n'auraient plus que quelques lettres.</summary>
    private const double WidthForSecureBoot = 860;

    public FogReportsView() => InitializeComponent();

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        SecureBootColumn.Visibility = e.NewSize.Width >= WidthForSecureBoot ? Visibility.Visible : Visibility.Collapsed;
}
