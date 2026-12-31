using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Ntlike.App.Services;
using Ntlike.App.ViewModels;
using Ntlike.Gui.Infrastructure;

namespace Ntlike.Gui;

public partial class MainWindow : Window
{
    private readonly AppLifetime? _lifetime;
    private bool _shutdownStarted;
    private bool _scrollsLog;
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

        // Le clic est annoncé avant l'exécution de la commande du bouton.
        AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => CommitFocusedField()), handledEventsToo: true);

        // La saisie d'un champ ne fait qu'une modification à annuler ; elle finit avec le focus.
        AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => SetTypingField(e.NewFocus)), handledEventsToo: true);
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    /// <summary>
    /// Écrit la saisie du champ actif, comme à sa sortie : un raccourci, un bouton qui ne prend pas le focus ou la fermeture de la
    /// fenêtre laissent le focus dans le champ.
    /// </summary>
    private void CommitFocusedField()
    {
        if (FocusManager.GetFocusedElement(this) is TextBox box)
        {
            BindingOperations.GetBindingExpression(box, TextBox.TextProperty)?.UpdateSource();
            if (box.TemplatedParent is ComboBox list)
            {
                BindingOperations.GetBindingExpression(list, ComboBox.TextProperty)?.UpdateSource();
            }
        }

        ViewModel?.Undo.Seal();
    }

    private void SetTypingField(IInputElement? focused)
    {
        if (ViewModel is { } vm)
        {
            vm.Undo.Field = focused is TextBoxBase or PasswordBox ? focused : null;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // « Entrée » valide : ce qui est tapé ensuite est une autre modification.
        if (e.Key == Key.Enter)
        {
            ViewModel?.Undo.Seal();
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && e.Key is (Key.Z or Key.Y))
        {
            e.Handled = UndoPreset(isRedo: e.Key == Key.Y || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            CommitFocusedField();
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (InputBindings.OfType<InputBinding>().Any(b => b.Gesture.Matches(this, e)))
        {
            CommitFocusedField();
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnSearchKey(object sender, KeyEventArgs e)
    {
        if (ViewModel?.Search is not { } search)
        {
            return;
        }

        var command = e.Key switch
        {
            Key.Down => search.NextCommand,
            Key.Up => search.PreviousCommand,
            Key.Enter => search.OpenCommand,
            Key.Escape => search.CloseCommand,
            _ => null,
        };
        if (command is not null)
        {
            e.Handled = true;
            if (command.CanExecute(null))
            {
                command.Execute(null);
            }
        }
    }

    private void OnSearchSelection(object sender, SelectionChangedEventArgs e)
    {
        if (SearchList.SelectedItem is { } selected)
        {
            SearchList.ScrollIntoView(selected);
        }
    }

    private void OnSearchClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(SearchList, (DependencyObject)e.OriginalSource) is ListBoxItem)
        {
            ViewModel?.Search.OpenCommand.Execute(null);
        }
    }

    /// <summary>Un clic ailleurs ferme les résultats.</summary>
    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (ViewModel is { Search.IsOpen: true } vm && !SearchBox.IsMouseOver && !SearchResults.IsMouseOver)
        {
            vm.Search.CloseCommand.Execute(null);
        }

        base.OnPreviewMouseDown(e);
    }

    /// <summary>Montre un champ de la page choisie, une fois celle-ci affichée ; rien ne bouge s'il n'y est pas.</summary>
    private void OnFieldRequested(object? sender, string label) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => FieldLocator.Show(PageContent, label));

    /// <summary>
    /// Annule ou rétablit une modification du preset, sauf si le champ actif a encore de quoi le faire dans son texte. Un champ
    /// garde la touche même quand il n'a plus rien à annuler : elle est donc prise avant lui.
    /// </summary>
    private bool UndoPreset(bool isRedo)
    {
        if (ViewModel is not { } vm || (Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } box && (isRedo ? box.CanRedo : box.CanUndo)))
        {
            return false;
        }

        CommitFocusedField();
        var command = isRedo ? vm.Undo.RedoCommand : vm.Undo.UndoCommand;
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        return true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (ElevatedFileDrop.IsNeeded())
        {
            ElevatedFileDrop.Attach(this);
        }
    }

    /// <summary>Le menu s'ouvre d'un clic gauche, sous son bouton.</summary>
    private void OnPresetMenu(object sender, RoutedEventArgs e)
    {
        var menu = PresetMenuButton.ContextMenu!;
        menu.DataContext = DataContext;
        menu.PlacementTarget = PresetMenuButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>Fichiers dont la page ouverte n'a pas voulu.</summary>
    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (ViewModel is { } vm && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            e.Handled = true;
            CommitFocusedField();
            await vm.DropAsync(files);
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            ((INotifyCollectionChanged)oldVm.Log.Entries).CollectionChanged -= OnLogChanged;
            oldVm.FieldRequested -= OnFieldRequested;
        }

        if (e.NewValue is MainViewModel newVm)
        {
            ((INotifyCollectionChanged)newVm.Log.Entries).CollectionChanged += OnLogChanged;
            newVm.FieldRequested += OnFieldRequested;
        }
    }

    /// <summary>
    /// Suit la dernière ligne du journal, une fois que la liste l'a reçue : la fenêtre est prévenue avant elle, et défiler tout de suite
    /// romprait la liste pour de bon.
    /// </summary>
    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || _scrollsLog || !LogList.IsVisible)
        {
            return;
        }

        _scrollsLog = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollsLog = false;
            if (LogList is { IsVisible: true, Items.Count: > 0 })
            {
                LogList.ScrollIntoView(LogList.Items[^1]);
            }
        });
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CommitFocusedField();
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
            MessageBox.Show(this, "Quitter pendant une opération ?\nUne image peut rester montée.",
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
        using (vm.Busy.Begin("Fermeture…"))
        {
            await _lifetime.ShutdownAsync(TimeSpan.FromMinutes(2));
        }

        _shutdownCompleted = true;
        Close();
    }
}
