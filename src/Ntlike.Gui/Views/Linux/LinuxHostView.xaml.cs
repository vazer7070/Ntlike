using System.Windows.Controls;
using System.Windows.Input;

namespace Ntlike.Gui.Views.Linux;

public partial class LinuxHostView : UserControl
{
    public LinuxHostView()
    {
        InitializeComponent();
    }

    /// <summary>Entrée valide le champ, comme la perte du focus.</summary>
    private void OnCommitKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is TextBox field)
        {
            e.Handled = true;
            field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }
}
