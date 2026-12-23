using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.Core.Linux.Files;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux.Files;

/// <summary>Élément de l'image, ou élément que le preset y ajoute.</summary>
public sealed partial class LinuxFileRow : ObservableObject
{
    private readonly LinuxExplorerViewModel _owner;
    private LinuxPathVerdict _verdict = new(LinuxPathState.Unchanged);
    private string? _pattern;

    internal LinuxFileRow(LinuxExplorerViewModel owner, string path, int level, bool showsPath)
    {
        _owner = owner;
        Path = path;
        Level = level;
        Name = LinuxFileText.Name(path);
        Folder = showsPath ? LinuxFileText.Parent(path) : null;
    }

    /// <summary>Chemin absolu dans l'image.</summary>
    public string Path { get; }

    public string Name { get; }

    /// <summary>Dossier d'un résultat de recherche ; null dans l'arborescence.</summary>
    public string? Folder { get; }

    public int Level { get; }

    /// <summary>Élément de l'image ; null s'il n'existe que dans le preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpand), nameof(Icon), nameof(Size), nameof(Mode), nameof(Owner), nameof(ModifiedAt), nameof(Choice), nameof(IsInImage))]
    private LinuxEntry? _entry;

    /// <summary>Ce que le preset fait de l'élément : « Ajouté », « Remplacé », « Modifié », « Lien », « Droits ».</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Choice), nameof(IsAdded))]
    private string? _change;

    /// <summary>Dossier créé par un ajout du preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpand), nameof(Icon))]
    private bool _isNewFolder;

    [ObservableProperty]
    private bool _isExpanded;

    public bool IsInImage => Entry is not null;

    public bool CanExpand => !_owner.IsSearching && (Entry?.Type == LinuxEntryType.Directory || IsNewFolder);

    /// <summary>Glyphe : dossier, lien, périphérique ou fichier.</summary>
    public string Icon => Entry?.Type switch
    {
        LinuxEntryType.Directory => "\uE8B7",
        LinuxEntryType.Link => "\uE71B",
        LinuxEntryType.Other => "\uE950",
        LinuxEntryType.File => "\uE8A5",
        _ => IsNewFolder ? "\uE8B7" : "\uE8A5",
    };

    public long? Size => Entry is { Type: LinuxEntryType.File } file ? file.Size : null;

    /// <summary>Droits, comme « ls -l ».</summary>
    public string Mode => Entry is null ? string.Empty : LinuxFileText.Mode(Entry);

    public string Owner => Entry is null ? string.Empty : _owner.OwnerOf(Entry);

    public DateTimeOffset? ModifiedAt => Entry is { Modified.Ticks: > 0 } entry && entry.Modified > DateTimeOffset.UnixEpoch ? entry.Modified.ToLocalTime() : null;

    public string ToolTip => Entry?.LinkTarget is { } target ? $"{Path} → {target}" : Path;

    public LinuxPathState State => _verdict.State;

    public bool IsKept => State == LinuxPathState.Kept;

    public bool IsAdded => Change is not null;

    /// <summary>Case « Retirer » ; une écriture inverse le choix.</summary>
    public bool? IsRemoved
    {
        get => State switch
        {
            LinuxPathState.Removed => true,
            LinuxPathState.Partial => null,
            _ => false,
        };
        set
        {
            _owner.Toggle(this);
            OnPropertyChanged();
        }
    }

    /// <summary>Ce que le preset en fait, ou le motif qui le retire.</summary>
    public string? Choice => Change ?? (State == LinuxPathState.Kept ? "Conservé" : _pattern);

    /// <summary>Danger du retrait demandé, ou null ; il n'est jamais empêché.</summary>
    public string? Warning => State == LinuxPathState.Removed && LinuxEssentialPaths.Contains(Path) ? "Indispensable au système" : null;

    internal void SetVerdict(LinuxPathVerdict verdict, IReadOnlyList<string> lines)
    {
        var pattern = verdict.State == LinuxPathState.Removed && verdict.Line >= 0 && verdict.Line < lines.Count && LinuxPathRules.Bare(lines[verdict.Line]) != Path ? lines[verdict.Line] : null;
        if (verdict != _verdict || pattern != _pattern)
        {
            (_verdict, _pattern) = (verdict, pattern);
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsRemoved));
            OnPropertyChanged(nameof(IsKept));
            OnPropertyChanged(nameof(Choice));
            OnPropertyChanged(nameof(Warning));
        }
    }

    partial void OnIsExpandedChanged(bool value) => _owner.OnExpandedChanged(this);
}
