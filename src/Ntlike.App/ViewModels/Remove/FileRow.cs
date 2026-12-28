using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Remove;
using Ntlike.Core.Inventory;
using Ntlike.Core.Components;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Page qui applique les choix faits sur les fichiers.</summary>
internal interface IFileOwner
{
    void Toggle(FileRow row);

    void OnExpandedChanged(FileRow row);
}

/// <summary>Fichier ou dossier de l'image montée, ou élément que le preset y ajoute.</summary>
public sealed partial class FileRow : ObservableObject
{
    private readonly IFileOwner _owner;
    private RemovalVerdict _verdict;

    internal FileRow(IFileOwner owner, string path, int level)
    {
        _owner = owner;
        Path = path;
        Level = level;
    }

    /// <summary>Chemin relatif à la racine de l'image.</summary>
    public string Path { get; }

    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];

    public int Level { get; }

    /// <summary>Élément de l'image ; null s'il n'existe que dans le preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder))]
    [NotifyPropertyChangedFor(nameof(CanExpand))]
    [NotifyPropertyChangedFor(nameof(IsLink))]
    [NotifyPropertyChangedFor(nameof(IsHidden))]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    [NotifyPropertyChangedFor(nameof(Icon))]
    [NotifyPropertyChangedFor(nameof(ModifiedAt))]
    [NotifyPropertyChangedFor(nameof(Choice))]
    [NotifyPropertyChangedFor(nameof(IsAdded))]
    private ImageFileInfo? _info;

    /// <summary>Dossier créé par une copie, dont le contenu ajouté est connu.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder))]
    [NotifyPropertyChangedFor(nameof(CanExpand))]
    [NotifyPropertyChangedFor(nameof(Icon))]
    private bool _isNewFolder;

    /// <summary>Copie du preset qui crée ou remplace cet élément.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice))]
    [NotifyPropertyChangedFor(nameof(IsAdded))]
    [NotifyPropertyChangedFor(nameof(ToolTip))]
    private FileCopyRow? _copy;

    /// <summary>La copie remplace un fichier déjà présent (<see cref="Copy"/>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice))]
    private bool _isReplaced;

    public bool IsFolder => Info?.IsDirectory ?? IsNewFolder;

    /// <summary>Jonction ou lien symbolique : son contenu n'est pas dans l'image.</summary>
    public bool IsLink => Info?.IsLink == true;

    public bool CanExpand => IsFolder && !IsLink;

    /// <summary>Glyphe : dossier, lien ou fichier.</summary>
    public string Icon => IsLink ? "\uE71B" : IsFolder ? "\uE8B7" : "\uE8A5";

    [ObservableProperty]
    private long? _size;

    public DateTimeOffset? ModifiedAt => Info?.ModifiedAt?.ToLocalTime();

    [ObservableProperty]
    private bool _isExpanded;

    public bool IsAdded => Info is null || Copy is not null;

    /// <summary>Attribut « caché » ou « système ».</summary>
    public bool IsHidden => Attributes.Length > 0;

    /// <summary>Source de la copie, sinon chemin et attributs.</summary>
    public string ToolTip => Copy is not null ? Copy.Source : IsHidden ? $"{Path}\n{Attributes}" : Path;

    private string Attributes => Info switch
    {
        { IsHidden: true, IsSystem: true } => "Caché, système",
        { IsHidden: true } => "Caché",
        { IsSystem: true } => "Système",
        _ => string.Empty,
    };

    public RemovalState State => _verdict.State;

    public bool IsKept => State == RemovalState.Kept;

    internal bool IsAsked => _verdict.IsAsked;

    /// <summary>Case « Retirer » ; une écriture inverse le choix.</summary>
    public bool? IsRemoved
    {
        get => State switch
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

    /// <summary>« Ajouté », « Remplacé », « Complété », « Conservé », ou l'ensemble ou le motif qui retire l'élément.</summary>
    public string? Choice => Info is null ? "Ajouté" : IsReplaced ? "Remplacé" : Copy is not null ? IsFolder ? "Complété" : "Conservé"
        : _verdict switch
        {
            { Reason: { } reason } => reason,
            { State: RemovalState.Kept } => "Conservé",
            { State: RemovalState.None or RemovalState.Partial } => null,
            { Bundle: { } bundle } => bundle,
            { Pattern: { } pattern } when !string.Equals(pattern.Trim('\\'), Path, StringComparison.OrdinalIgnoreCase) => pattern,
            _ => null,
        };

    /// <summary>Danger du retrait demandé, ou null ; il n'est jamais empêché.</summary>
    public string? Warning => State != RemovalState.Removed ? null : ImagePathGuard.Check(Path) switch
    {
        { Verdict: ImagePathVerdict.Critical } => "Indispensable au système",
        { Verdict: ImagePathVerdict.Invalid } check => check.Problem,
        _ => null,
    };

    internal void SetVerdict(RemovalVerdict verdict)
    {
        if (verdict != _verdict)
        {
            _verdict = verdict;
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsRemoved));
            OnPropertyChanged(nameof(IsKept));
            OnPropertyChanged(nameof(Choice));
            OnPropertyChanged(nameof(Warning));
        }
    }

    partial void OnInfoChanged(ImageFileInfo? value) => Size = value?.SizeBytes;

    partial void OnIsExpandedChanged(bool value) => _owner.OnExpandedChanged(this);
}
