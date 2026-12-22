using System.Collections.Specialized;
using System.Windows;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui;

public partial class MainWindow : Window
{
    private readonly AppLifetime? _lifetime;
    private bool _shutdownStarted;
    private bool _shutdownCompleted;

    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(AppLifetime? lifetime)
    {
        _lifetime = lifetime;
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closing += OnClosing;
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (ElevatedFileDrop.IsNeeded())
        {
            ElevatedFileDrop.Attach(this);
        }
    }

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

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null || _shutdownCompleted)
        {
            return;
        }

        if (_shutdownStarted)
        {
            // Nouvelle demande pendant le nettoyage (barre des tâches, Alt+F4) : la fermeture est déjà en route.
            e.Cancel = true;
            return;
        }

        if (vm.Busy.IsBusy &&
            MessageBox.Show(this, "Une opération est en cours. Quitter maintenant peut laisser une image montée.\n\nQuitter quand même ?",
                "NTLike", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        if (!vm.ConfirmDiscard() || (_lifetime is not null && !_lifetime.CanClose()))
        {
            e.Cancel = true;
            return;
        }

        if (_lifetime is null)
        {
            return;
        }

        // Nettoyage (démontage des ISO et de l'image en consultation...) avant la fermeture effective.
        e.Cancel = true;
        _shutdownStarted = true;
        IsEnabled = false;

        // WPF interdit d'appeler Close() pendant l'événement Closing : on laisse celui-ci se terminer d'abord.
        await System.Windows.Threading.Dispatcher.Yield();
        using (vm.Busy.Begin("Fermeture : nettoyage en cours…"))
        {
            await _lifetime.ShutdownAsync(TimeSpan.FromMinutes(2));
        }

        _shutdownCompleted = true;
        Close();
    }
}
