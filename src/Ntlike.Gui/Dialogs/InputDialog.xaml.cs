using System.Windows;

namespace Ntlike.Gui.Dialogs;

/// <summary>Saisie d'un texte ou d'un secret.</summary>
public partial class InputDialog : Window
{
    private readonly bool _isSecret;

    private InputDialog(string title, string label, string? defaultValue, bool isSecret)
    {
        InitializeComponent();
        _isSecret = isSecret;
        Title = title;
        LabelText.Text = label;
        if (isSecret)
        {
            TextField.Visibility = Visibility.Collapsed;
            SecretField.Visibility = Visibility.Visible;
            Loaded += (_, _) => SecretField.Focus();
        }
        else
        {
            TextField.Text = defaultValue ?? string.Empty;
            Loaded += (_, _) =>
            {
                TextField.Focus();
                TextField.SelectAll();
            };
        }
    }

    public string Value => _isSecret ? SecretField.Password : TextField.Text;

    public static string? Prompt(Window? owner, string title, string label, string? defaultValue, bool isSecret)
    {
        var dialog = new InputDialog(title, label, defaultValue, isSecret);
        if (owner is not null)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
