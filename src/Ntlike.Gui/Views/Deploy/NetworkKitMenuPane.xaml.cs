using System.Windows.Controls;

namespace Ntlike.Gui.Views.Deploy;

/// <summary>Images ajoutées au menu du kit.</summary>
public partial class NetworkKitMenuPane : UserControl
{
    /// <summary>Texte de la case avant sa modification.</summary>
    private string _before = string.Empty;

    public NetworkKitMenuPane()
    {
        InitializeComponent();
    }

    private void OnBeginningEdit(object sender, DataGridBeginningEditEventArgs e) =>
        _before = (e.Column.GetCellContent(e.Row) as TextBlock)?.Text ?? string.Empty;

    /// <summary>Chaque frappe est déjà écrite : Échap remet le texte d'avant.</summary>
    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e is { EditAction: DataGridEditAction.Cancel, EditingElement: TextBox box })
        {
            box.Text = _before;
        }
    }
}
