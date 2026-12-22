using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ntlike.App.ViewModels.Registry;

/// <summary>Clé de l'arbre du registre de l'image ; ses sous-clés sont lues quand elle est dépliée.</summary>
public sealed partial class RegistryTreeNode : ObservableObject
{
    private readonly Func<RegistryTreeNode, Task> _load;
    private Task? _loading;

    public RegistryTreeNode(string name, string path, Func<RegistryTreeNode, Task> load)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Path = path ?? throw new ArgumentNullException(nameof(path));
        _load = load ?? throw new ArgumentNullException(nameof(load));
        Children.Add(null);
    }

    public string Name { get; }

    /// <summary>Clé « en ligne ».</summary>
    public string Path { get; }

    /// <summary>Sous-clés ; un élément nul tient la place de celles qui n'ont pas encore été lues, pour montrer le chevron.</summary>
    public ObservableCollection<RegistryTreeNode?> Children { get; } = [];

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsExpandedChanged(bool value)
    {
        if (value)
        {
            _ = LoadAsync();
        }
    }

    /// <summary>Lit les sous-clés une seule fois ; une lecture qui a échoué ou qui a été annulée est refaite à la demande suivante.</summary>
    internal async Task LoadAsync()
    {
        var loading = _loading ??= _load(this);
        await loading.ConfigureAwait(true);
        if (Children is [null] && ReferenceEquals(_loading, loading))
        {
            _loading = null;
        }
    }

    internal void SetChildren(IEnumerable<RegistryTreeNode> children)
    {
        Children.Clear();
        foreach (var child in children)
        {
            Children.Add(child);
        }
    }
}
