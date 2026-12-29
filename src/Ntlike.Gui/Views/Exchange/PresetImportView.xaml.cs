using System.Windows.Controls;
using System.Windows.Input;

namespace Ntlike.Gui.Views.Exchange;

/// <summary>Réglages importés, à cocher.</summary>
public partial class PresetImportView : UserControl
{
    public PresetImportView() => InitializeComponent();

    /// <summary>Entrée ne valide pas la fenêtre pendant une recherche.</summary>
    private void OnSearchKeyDown(object sender, KeyEventArgs e) => e.Handled = e.Key == Key.Enter;
}
