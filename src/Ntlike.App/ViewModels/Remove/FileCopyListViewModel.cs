using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Fichiers et dossiers copiés dans l'image, dans l'ordre, et dossier <c>$OEM$</c>.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Remove.FileCopyListView</c>.</remarks>
public sealed partial class FileCopyListViewModel : ObservableObject
{
    private const string AllFiles = "Tous les fichiers (*.*)|*.*";

    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly PresetPathResolver _paths;
    private readonly FileCopyChecker _checker;
    private readonly Action _changed;
    private readonly LatestTask _checking = new();
    private readonly TypedTexts _typed = new();

    /// <param name="changed">Appelé après chaque modification.</param>
    public FileCopyListViewModel(ProjectSession session, IDialogService dialogs, PresetPathResolver paths, FileCopyChecker checker, Action changed)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
    }

    public ObservableCollection<FileCopyRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    private FileCopyRow? _selected;

    /// <summary>Dossier <c>$OEM$</c> fusionné dans l'image.</summary>
    public string? OemFolder
    {
        get => _typed.Show(_session.Preset.Settings.OemFolder);
        set
        {
            var folder = _typed.Keep(value, PresetPathResolver.Clean(value));
            if (folder != _session.Preset.Settings.OemFolder)
            {
                _session.Preset.Settings.OemFolder = folder;
                OnPropertyChanged();
                OnChanged();
            }
        }
    }

    [ObservableProperty]
    private ValidationIssue? _oemFolderIssue;

    /// <summary>Délai avant l'examen des sources pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan CheckDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin du contrôle en cours.</summary>
    internal Task Checking => _checking.Completion;

    private List<FileCopy> Files => _session.Preset.Settings.Files;

    /// <summary>Relit le preset.</summary>
    public void Reload()
    {
        if (!Files.SequenceEqual(Rows.Select(r => r.Copy)))
        {
            Rows.Clear();
            foreach (var copy in Files)
            {
                Rows.Add(CreateRow(copy));
            }

            Selected = Rows.FirstOrDefault();
        }

        OnPropertyChanged(nameof(OemFolder));
        _ = _checking.Start(token => CheckAsync(TimeSpan.Zero, token));
    }

    internal void Cancel() => _checking.Cancel();

    internal void OnImageChanged()
    {
        foreach (var row in Rows)
        {
            row.OnImageChanged();
        }
    }

    /// <summary>Ajoute des copies à la fin de la liste.</summary>
    internal void Add(IReadOnlyList<FileCopy> copies)
    {
        if (copies.Count == 0)
        {
            return;
        }

        foreach (var copy in copies)
        {
            Files.Add(copy);
            Rows.Add(CreateRow(copy));
        }

        Selected = Rows[^1];
        OnChanged();
    }

    internal void RemoveRows(IReadOnlyList<FileCopyRow> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            Files.Remove(row.Copy);
            Rows.Remove(row);
        }

        OnChanged();
    }

    /// <summary>Copies vers un dossier de l'image (racine si vide), sous le nom de chaque source.</summary>
    internal IReadOnlyList<FileCopy> CopiesTo(string folder, IEnumerable<string> sources) => sources.Select(s => new FileCopy
    {
        Source = _paths.ToPortablePath(s),

        // Une destination qui désigne la racine n'est pas un chemin : le nom du fichier y suffit.
        Destination = folder.Length == 0 ? Ntlike.Core.Utilities.WinPath.GetFileName(s) : folder + '\\',
    }).ToList();

    [RelayCommand]
    private void AddFiles() => Add(CopiesTo(string.Empty, _dialogs.OpenFiles("Fichiers à copier", AllFiles, _paths.PresetDirectory)));

    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Dossier à copier", _paths.PresetDirectory) is { } folder)
        {
            Add(CopiesTo(string.Empty, [folder]));
        }
    }

    /// <summary>Ajoute une ligne vide, pour un chemin saisi à la main.</summary>
    [RelayCommand]
    private void AddEmpty() => Add([new FileCopy()]);

    private bool HasSelection() => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Duplicate()
    {
        if (Selected?.Copy is { } copy)
        {
            Add([new FileCopy { Source = copy.Source, Destination = copy.Destination, Targets = copy.Targets, Overwrite = copy.Overwrite, Enabled = copy.Enabled }]);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (Selected is { } row)
        {
            var index = Rows.IndexOf(row);
            RemoveRows([row]);
            Selected = Rows.Count == 0 ? null : Rows[Math.Min(index, Rows.Count - 1)];
        }
    }

    private bool CanMoveUp() => Selected is not null && Rows.IndexOf(Selected) > 0;

    private bool CanMoveDown() => Selected is not null && Rows.IndexOf(Selected) < Rows.Count - 1;

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveUp() => Move(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveDown() => Move(1);

    [RelayCommand]
    private void BrowseOemFolder()
    {
        if (_dialogs.OpenFolder("Dossier $OEM$", _paths.TryResolve(_session.Preset.Settings.OemFolder) ?? _paths.PresetDirectory) is { } folder)
        {
            OemFolder = _paths.ToPortablePath(folder);
        }
    }

    private void Move(int offset)
    {
        var row = Selected!;
        var index = Rows.IndexOf(row);
        Files.RemoveAt(index);
        Files.Insert(index + offset, row.Copy);
        Rows.Move(index, index + offset);
        Selected = row;
        OnChanged();
    }

    private FileCopyRow CreateRow(FileCopy copy) => new(copy, _session, _dialogs, _paths, OnChanged);

    private void OnChanged()
    {
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        _changed();
        _ = _checking.Start(token => CheckAsync(CheckDelay, token));
    }

    private async Task CheckAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay > TimeSpan.Zero)
        {
            await Task.Delay(delay, cancellationToken);
        }

        var issues = await _checker.CheckAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        for (var i = 0; i < Rows.Count; i++)
        {
            Rows[i].Issue = issues.GetValueOrDefault($"{FileCopyChecker.FilesPath}[{i}]");
        }

        OemFolderIssue = issues.GetValueOrDefault(FileCopyChecker.OemFolderPath);
    }
}
