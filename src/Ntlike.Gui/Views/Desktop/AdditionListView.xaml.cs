using System.Windows;
using System.Windows.Controls;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui.Views.Desktop;

public partial class AdditionListView : UserControl
{
    public AdditionListView()
    {
        InitializeComponent();
    }

    private AdditionListViewModel? List => DataContext as AdditionListViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Les listes déroulantes d'une ligne lèvent le même événement.
        if (ReferenceEquals(e.OriginalSource, Items) && List is { } list)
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
