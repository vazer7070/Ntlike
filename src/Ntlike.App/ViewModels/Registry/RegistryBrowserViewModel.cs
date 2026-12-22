using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Valeur d'une clé de l'image.</summary>
public sealed partial class RegistryValueRow : ObservableObject
{
    public RegistryValueRow(OfflineRegistryValue value)
    {
        Value = value ?? throw new ArgumentNullException(nameof(value));
        IsSecret = RegistryComparison.IsSecret(value);
    }

    public OfflineRegistryValue Value { get; }

    public string Name => RegistryOperationPreview.DisplayName(Value.Name);

    public string TypeLabel => RegistryValueEncoder.TypeLabel(Value.Type);

    /// <summary>Le nom évoque un secret : la donnée n'est ni affichée ni recopiée.</summary>
    public bool IsSecret { get; }

    public string Data => IsSecret ? SecretMasker.Mask : RegistryOperationPreview.FormatData(Value.Type, Value.Data);

    /// <summary>Opération du preset qui porte sur cette valeur, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Change))]
    private RegistryOperation? _operation;

    public string Change => Operation?.Kind switch
    {
        RegistryOperationKind.SetValue => "Modifiée",
        RegistryOperationKind.DeleteValue => "Supprimée",
        _ => string.Empty,
    };
}

/// <summary>
/// Explorateur des ruches de l'image montée. Rien n'est modifié ici : chaque commande crée une opération du preset, que la page
/// « Registre » reçoit par <c>open</c>.
/// </summary>
public sealed partial class RegistryBrowserViewModel : ObservableObject
{
    private static readonly string[] Roots = ["HKLM", "HKCU", @"HKU\.DEFAULT", "HKCR"];

    private readonly ProjectSession _session;
    private readonly ImageRegistryReader _reader;
    private readonly Action<RegistryOperation, bool> _open;
    private readonly Action<IReadOnlyCollection<RegistryOperation>> _discard;
    private readonly LatestTask _reading = new();
    private CancellationTokenSource _tree = new();
    private bool _isActive;
    private bool _isStale = true;

    /// <param name="open">Inscrit une opération dans le preset ; vrai pour la montrer dans l'éditeur.</param>
    /// <param name="discard">Retire des opérations du preset.</param>
    public RegistryBrowserViewModel(
        ProjectSession session,
        IMessenger messenger,
        ImageRegistryReader reader,
        Action<RegistryOperation, bool> open,
        Action<IReadOnlyCollection<RegistryOperation>> discard)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _discard = discard ?? throw new ArgumentNullException(nameof(discard));
        ImageStatus = new ImageStatusViewModel(session, messenger);
        session.Contents.Invalidated += (_, _) =>
        {
            _isStale = true;
            _ = RefreshIfStaleAsync();
        };
    }

    public ImageStatusViewModel ImageStatus { get; }

    /// <summary>Racines de l'arbre.</summary>
    public RowList<RegistryTreeNode> Nodes { get; } = [];

    [ObservableProperty]
    private RegistryTreeNode? _selectedNode;

    /// <summary>Clé affichée, ou null.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NewValueCommand), nameof(NewKeyCommand), nameof(DeleteKeyCommand))]
    private string? _keyPath;

    /// <summary>Barre d'adresse.</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    public RowList<RegistryValueRow> Values { get; } = [];

    /// <summary>Valeurs sélectionnées, fournies par la vue.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditValueCommand), nameof(DeleteValuesCommand), nameof(DiscardCommand))]
    private IReadOnlyList<RegistryValueRow> _selection = [];

    /// <summary>La clé affichée est supprimée par une opération du preset.</summary>
    [ObservableProperty]
    private bool _isKeyDeleted;

    /// <summary>Clé absente ou ruche illisible, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Reading => _reading.Completion;

    /// <summary>L'onglet est affiché : l'arbre est lu s'il ne l'a pas été depuis le dernier changement d'image.</summary>
    public Task ActivateAsync()
    {
        _isActive = true;
        RefreshChanges();
        return RefreshIfStaleAsync();
    }

    public void Deactivate()
    {
        _isActive = false;
        _reading.Cancel();
        IsBusy = false;
    }

    /// <summary>Affiche une clé et la déplie dans l'arbre.</summary>
    public Task ShowAsync(string key) => _reading.Start(ct => ShowAsync(key, ct));

    [RelayCommand]
    private Task GoAsync()
    {
        if (string.IsNullOrWhiteSpace(Address))
        {
            return Task.CompletedTask;
        }

        if (OfflineRegistryTranslator.NormalizeKey(Address) is not { } key)
        {
            Error = "Clé invalide.";
            return Task.CompletedTask;
        }

        return ShowAsync(key);
    }

    /// <summary>Relit l'image.</summary>
    [RelayCommand]
    private Task RefreshAsync()
    {
        _reader.Clear();
        _isStale = true;
        return RefreshIfStaleAsync();
    }

    /// <summary>« Modifier dans l'image » : crée l'opération qui remplace la valeur, ou montre celle qui existe.</summary>
    [RelayCommand(CanExecute = nameof(HasOneValue))]
    private void EditValue()
    {
        if (KeyPath is { } key && Selection is [var row])
        {
            _open(row.Operation is { Kind: RegistryOperationKind.SetValue } existing ? existing : new RegistryOperation
            {
                Key = key,
                Name = row.Value.Name,
                Type = row.Value.Type,
                Data = row.IsSecret ? null : row.Value.Data,
                Sensitive = row.IsSecret,
            }, true);
        }
    }

    /// <summary>« Supprimer de l'image ».</summary>
    [RelayCommand(CanExecute = nameof(HasValues))]
    private void DeleteValues()
    {
        if (KeyPath is { } key)
        {
            foreach (var row in Selection.Where(r => r.Operation?.Kind != RegistryOperationKind.DeleteValue).ToList())
            {
                _open(new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = row.Value.Name }, false);
            }
        }
    }

    /// <summary>« Rétablir » : retire du preset les opérations sur les valeurs sélectionnées.</summary>
    [RelayCommand(CanExecute = nameof(HasChanges))]
    private void Discard() => _discard(Selection.Select(r => r.Operation).OfType<RegistryOperation>().ToList());

    [RelayCommand(CanExecute = nameof(HasKey))]
    private void NewValue() => _open(new RegistryOperation { Key = KeyPath! }, true);

    [RelayCommand(CanExecute = nameof(HasKey))]
    private void NewKey() => _open(new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = KeyPath! + "\\" }, true);

    [RelayCommand(CanExecute = nameof(HasKey))]
    private void DeleteKey() => _open(new RegistryOperation { Kind = RegistryOperationKind.DeleteKey, Key = KeyPath! }, false);

    private bool HasKey() => KeyPath is not null;

    private bool HasOneValue() => Selection.Count == 1;

    private bool HasValues() => Selection.Count > 0;

    private bool HasChanges() => Selection.Any(r => r.Operation is not null);

    /// <summary>Rapproche les valeurs affichées des opérations du preset.</summary>
    internal void RefreshChanges()
    {
        IsKeyDeleted = false;
        if (KeyPath is not { } key)
        {
            return;
        }

        var target = RegistryTarget.Of(key);
        var operations = _session.Preset.Registry.Operations.Where(o => o is not null).Select(o => (Operation: o, Target: RegistryTarget.Of(o.Key))).ToList();
        IsKeyDeleted = operations.Any(o => o.Operation.Kind == RegistryOperationKind.DeleteKey && RegistryTarget.IsSameOrChild(target, o.Target));
        foreach (var row in Values)
        {
            row.Operation = operations.LastOrDefault(o => RegistryTarget.IsValue(o.Operation) && o.Target.Equals(target, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.Operation.Name ?? string.Empty, row.Value.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase)).Operation;
        }

        DiscardCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedNodeChanged(RegistryTreeNode? oldValue, RegistryTreeNode? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null && !string.Equals(newValue.Path, KeyPath, StringComparison.OrdinalIgnoreCase))
        {
            _ = _reading.Start(ct => ReadKeyAsync(newValue.Path, ct));
        }
    }

    private async Task RefreshIfStaleAsync()
    {
        if (!_isActive || !_isStale)
        {
            return;
        }

        _isStale = false;
        // Une clé absente de l'image précédente est cherchée dans la nouvelle.
        var key = Error is null ? KeyPath : OfflineRegistryTranslator.NormalizeKey(Address) ?? KeyPath;
        _tree.Cancel();
        _tree = new CancellationTokenSource();
        SelectedNode = null;
        KeyPath = null;
        Error = null;
        Values.ReplaceAll([]);
        if (!_session.IsMounted)
        {
            _reading.Cancel();
            IsBusy = false;
            Nodes.ReplaceAll([]);
            return;
        }

        Nodes.ReplaceAll(Roots.Select(r => new RegistryTreeNode(r, r, LoadChildrenAsync)).ToList());
        Nodes[0].IsExpanded = true;
        await Nodes[0].LoadAsync();
        if (key is not null)
        {
            await ShowAsync(key);
        }
    }

    private async Task ShowAsync(string key, CancellationToken cancellationToken)
    {
        if (!await ReadKeyAsync(key, cancellationToken))
        {
            return;
        }

        var node = Nodes.FirstOrDefault(n => RegistryTarget.IsSameOrChild(key, n.Path));
        while (node is not null && !node.Path.Equals(key, StringComparison.OrdinalIgnoreCase))
        {
            await node.LoadAsync();
            cancellationToken.ThrowIfCancellationRequested();
            node.IsExpanded = true;
            node = node.Children.FirstOrDefault(c => c is not null && RegistryTarget.IsSameOrChild(key, c.Path));
        }

        if (node is not null)
        {
            node.IsSelected = true;
            SelectedNode = node;
        }
    }

    /// <summary>Lit et affiche les valeurs d'une clé ; faux si elle n'existe pas ou n'est pas lisible.</summary>
    private async Task<bool> ReadKeyAsync(string path, CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var key = await _reader.ReadAsync(path, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (key is null)
            {
                Error = "Clé absente de l'image.";
                return false;
            }

            Error = null;
            KeyPath = path;
            Address = path;
            Values.ReplaceAll(key.Values.OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase).Select(v => new RegistryValueRow(v)).ToList());
            RefreshChanges();
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = $"Registre de l'image illisible : {ex.Message}";
            return false;
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    }

    private async Task LoadChildrenAsync(RegistryTreeNode node)
    {
        var cancellationToken = _tree.Token;
        try
        {
            var key = await _reader.ReadAsync(node.Path, cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var names = key?.SubKeys ?? (node.Path == Roots[0] ? ["SOFTWARE", "SYSTEM"] : []);
            node.SetChildren(names.Order(StringComparer.CurrentCultureIgnoreCase).Select(n => new RegistryTreeNode(n, node.Path + "\\" + n, LoadChildrenAsync)));
        }
        catch (OperationCanceledException)
        {
            // Une autre image remplace cet arbre.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = $"Registre de l'image illisible : {ex.Message}";
            node.IsExpanded = false;
        }
    }
}
