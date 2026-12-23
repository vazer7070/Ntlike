using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Linux.Packages;

public partial class CompactAdditionListView : UserControl
{
    public CompactAdditionListView()
    {
        InitializeComponent();
    }

    private AdditionListViewModel? List => DataContext as AdditionListViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List is { } list)
        {
            list.Selection = Items.SelectedItems.OfType<AdditionRowViewModel>().ToList();
        }
    }

    /// <summary>La liste des modèles sert de menu : elle revient à son titre après chaque choix.</summary>
    private void OnTemplateSelected(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (sender is ComboBox { SelectedItem: Choice<Func<object>> template } box)
        {
            box.SelectedIndex = -1;
            List?.AddTemplateCommand.Execute(template);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e) => FileDrop.Accept(e);

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (List?.AddPaths is { } add && FileDrop.Take(e) is { Count: > 0 } paths)
        {
            add(paths);
        }
    }
}
