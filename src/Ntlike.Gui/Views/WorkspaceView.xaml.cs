using System.Windows.Controls;
using System.Windows.Input;

namespace Ntlike.Gui.Views;

public partial class WorkspaceView : UserControl
{
    public WorkspaceView()
    {
        InitializeComponent();
    }

    /// <summary>Entrée valide la saisie sans quitter le champ.</summary>
    private void OnCommitKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox field)
        {
            e.Handled = true;
            field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }
}
