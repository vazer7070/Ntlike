using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
        viewModel.PropertyChanged += OnChanged;
        Closed += (_, _) =>
        {
            viewModel.PropertyChanged -= OnChanged;
            viewModel.Close();
        };
        ShowColumns();
    }

    /// <summary>Prêt à taper le nouveau nom de l'édition choisie.</summary>
    public void EditName()
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConversionViewModel.IsWindows))
        {
            ShowColumns();
        }
    }

    // Une colonne n'est pas dans l'arbre de la fenêtre : une liaison n'y trouverait pas la vue. Ces détails sont ceux des éditions de Windows.
    private void ShowColumns()
    {
        foreach (var column in new DataGridColumn[] { VersionColumn, ArchitectureColumn, LanguageColumn, SizeColumn })
        {
            column.Visibility = _viewModel.IsWindows ? Visibility.Visible : Visibility.Collapsed;
        }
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
