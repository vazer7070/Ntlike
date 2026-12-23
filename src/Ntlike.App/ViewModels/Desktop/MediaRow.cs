using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Remove;
using Ntlike.Core.Inventory;
using Ntlike.Core.Media;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Page qui applique les choix faits sur le support.</summary>
internal interface IMediaRowOwner
{
    void Toggle(MediaRow row);

    void OnExpandedChanged(MediaRow row);
}

/// <summary>Fichier ou dossier du support d'installation, ou élément que le preset y ajoute.</summary>
public sealed partial class MediaRow : ObservableObject
{
    private readonly IMediaRowOwner _owner;
    private RemovalState _state;

    internal MediaRow(IMediaRowOwner owner, string path, int level)
    {
        _owner = owner;
        Path = path;
        Level = level;
    }

    /// <summary>Chemin relatif à la racine du support.</summary>
    public string Path { get; }

    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];

    public int Level { get; }

    /// <summary>Élément du support ; null s'il n'existe que dans le preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpand), nameof(Icon), nameof(Size), nameof(Choice), nameof(IsAdded))]
    private ImageFileInfo? _info;

    /// <summary>Copie du preset qui crée ou remplace cet élément.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice), nameof(IsAdded), nameof(ToolTip))]
    private MediaFileViewModel? _copy;

    /// <summary>Dossier créé par une copie.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpand), nameof(Icon))]
    private bool _isNewFolder;

    [ObservableProperty]
    private bool _isExpanded;

    public bool CanExpand => Info?.IsDirectory == true || IsNewFolder;

    public string Icon => CanExpand ? "\uE8B7" : "\uE8A5";

    public long? Size => Info?.SizeBytes;

    public bool IsAdded => Info is null || Copy is not null;

    public string ToolTip => Copy is null ? Path : Copy.Source.Text;

    /// <summary>Case « Retirer » (null : une partie du contenu est retirée) ; une écriture inverse le choix.</summary>
    public bool? IsRemoved
    {
        get => _state switch
        {
            RemovalState.Removed => true,
            RemovalState.Partial => null,
            _ => false,
        };
        set
        {
            _owner.Toggle(this);
            OnPropertyChanged();
        }
    }

    /// <summary>« Ajouté », « Remplacé » ou « Conservé » (motif <c>!</c>).</summary>
    public string? Choice => Info is null ? "Ajouté" : Copy is not null ? "Remplacé" : _state == RemovalState.Kept ? "Conservé" : null;

    /// <summary>Danger du retrait demandé, ou null ; il n'est jamais empêché.</summary>
    public string? Warning => _state == RemovalState.Removed && Copy is null && MediaPaths.CriticalFile(Path) is { } critical ? $"Nécessaire au support : {critical}" : null;

    internal void SetState(RemovalState value)
    {
        if (_state != value)
        {
            _state = value;
            OnPropertyChanged(nameof(Choice));
            OnPropertyChanged(nameof(IsRemoved));
            OnPropertyChanged(nameof(Warning));
        }
    }

    partial void OnIsExpandedChanged(bool value) => _owner.OnExpandedChanged(this);
}
