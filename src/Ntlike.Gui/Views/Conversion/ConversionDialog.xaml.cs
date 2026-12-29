using System.Windows;
using Ntlike.App.ViewModels.Conversion;

namespace Ntlike.Gui.Views.Conversion;

/// <summary>Conversion d'images ; la fermer ne l'interrompt pas.</summary>
public partial class ConversionDialog : Window
{
    private readonly ConversionViewModel _viewModel;

    public ConversionDialog(ConversionViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        Closed += (_, _) => viewModel.Close();
    }

    /// <summary>Prêt à taper le nouveau nom de l'édition choisie.</summary>
    public void EditName()
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = _viewModel.CanEdit ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            e.Handled = true;
            await _viewModel.AddCommand.ExecuteAsync(paths);
        }
    }
}
