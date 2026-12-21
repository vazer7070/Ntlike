using System.Collections.Specialized;
using System.Windows;
using Ntlike.App.ViewModels;

namespace Ntlike.Gui;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            ((INotifyCollectionChanged)oldVm.Log.Entries).CollectionChanged -= OnLogChanged;
        }

        if (e.NewValue is MainViewModel newVm)
        {
            ((INotifyCollectionChanged)newVm.Log.Entries).CollectionChanged += OnLogChanged;
        }
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && LogList.Items.Count > 0 && LogList.IsVisible)
        {
            LogList.ScrollIntoView(LogList.Items[^1]);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        if (vm.Busy.IsBusy &&
            MessageBox.Show(this, "Une opération est en cours. Quitter maintenant peut laisser une image montée.\n\nQuitter quand même ?",
                "NTLike", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        if (!vm.ConfirmDiscard())
        {
            e.Cancel = true;
        }
    }
}
