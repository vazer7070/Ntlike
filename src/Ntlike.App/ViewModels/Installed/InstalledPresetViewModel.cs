using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Installed;

/// <summary>Différences d'une section.</summary>
public sealed record DifferenceGroup(string Title, IReadOnlyList<InstalledDifference> Items);

/// <summary>Onglet « Preset » : comparer le Windows ouvert au preset, puis le corriger.</summary>
public sealed partial class InstalledPresetViewModel : ObservableObject
{
    private readonly InstalledContext _context;
    private InstalledComparison? _comparison;

    /// <summary>Comparer et écrire aussi les réglages personnels des comptes existants.</summary>
    [ObservableProperty]
    private bool _users;

    [ObservableProperty]
    private bool _restorePoint;

    public InstalledPresetViewModel(InstalledContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        context.Changed += (_, _) => Notify();
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                Comparison = null;
                Issues.Clear();
                OnPropertyChanged(nameof(CanUseUsers));
                OnPropertyChanged(nameof(CanUseRestorePoint));
            }
        };
        context.Session.PresetReplaced += (_, _) => Comparison = null;
    }

    public InstalledContext Context => _context;

    public bool CanUseUsers => _context.Windows is { Online: true };

    /// <summary>Windows Server n'a pas de restauration du système.</summary>
    public bool CanUseRestorePoint => _context.Windows is { Online: true } windows && !windows.InstallationType.StartsWith("Server", StringComparison.OrdinalIgnoreCase);

    /// <summary>Dernière comparaison, ou null.</summary>
    public InstalledComparison? Comparison
    {
        get => _comparison;
        private set
        {
            _comparison = value;
            Groups.Clear();
            foreach (var section in value?.Sections() ?? [])
            {
                Groups.Add(new DifferenceGroup(section.Key, [.. section]));
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(Verdict));
            OnPropertyChanged(nameof(IsCompliant));
            OnPropertyChanged(nameof(Notes));
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    public string? Verdict => Comparison is { } result ? $"{result.Computer.Name} : {result.Verdict}" : null;

    public bool IsCompliant => Comparison is { IsCompliant: true };

    public string? Notes => Comparison is { Notes.Count: > 0 } result ? string.Join('\n', result.Notes) : null;

    public ObservableCollection<DifferenceGroup> Groups { get; } = [];

    /// <summary>Avis du plan : parties sans effet, retraits définitifs.</summary>
    public ObservableCollection<ValidationIssue> Issues { get; } = [];

    private bool IsReady => _context.IsReady && _context.Session.Preset.System == PresetSystem.Windows;

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task CompareAsync() => _context.Operation.RunAsync("Comparaison…", "Comparer", async (_, token) =>
        Comparison = await _context.Host.CompareAsync(_context.Session.Preset, Request(), _context.Build.Layout, cancellationToken: token).ConfigureAwait(true));

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task SimulateAsync() => ApplyCoreAsync(whatIf: true);

    [RelayCommand(CanExecute = nameof(IsReady))]
    private Task ApplyAsync() => ApplyCoreAsync(whatIf: false);

    private bool CanSave => Comparison is not null;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private void Save()
    {
        if (Comparison is not { } result
            || _context.Dialogs.SaveFile("Enregistrer la comparaison", "Page (*.html)|*.html|JSON (*.json)|*.json", $"{result.Computer.Name}.html") is not { } path)
        {
            return;
        }

        Write("Enregistrer la comparaison", path, path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? result.ToJson() : result.ToHtml());
    }

    /// <summary>Script qui compare et corrige un poste sans NTLike.</summary>
    [RelayCommand]
    private void ExportScript()
    {
        if (_context.Dialogs.SaveFile("Exporter le script", "Script PowerShell (*.ps1)|*.ps1", "poste.ps1") is { } path)
        {
            Write("Exporter le script", path, InstalledScript.Generate(_context.Session.Preset));
        }
    }

    private void Write(string title, string path, string content)
    {
        try
        {
            File.WriteAllText(path, content, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
            _context.Log.Success($"{title} : {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context.Dialogs.ShowError(title, ex.Message);
        }
    }

    private InstalledRequest Request() => new()
    {
        Windows = _context.Windows!,
        Users = Users && CanUseUsers,
        RestorePoint = RestorePoint && CanUseRestorePoint,
    };

    private async Task ApplyCoreAsync(bool whatIf)
    {
        var request = CreateRequest();
        BuildPlan? plan = null;
        var title = whatIf ? "Simuler" : "Appliquer";
        if (!await _context.Operation.RunAsync("Préparation…", title, async (_, token) => plan = await _context.Build.CreatePlanAsync(request, preview: whatIf, token).ConfigureAwait(true)).ConfigureAwait(true)
            || plan is null)
        {
            return;
        }

        Issues.Clear();
        foreach (var issue in plan.Issues.OrderByDescending(i => i.Severity))
        {
            Issues.Add(issue);
        }

        if (await _context.RunAsync(title, plan, whatIf).ConfigureAwait(true) && !whatIf)
        {
            Comparison = null;
        }
    }

    private BuildRequest CreateRequest()
    {
        var windows = _context.Windows!;
        var path = _context.Session.PresetPath is { Length: > 0 } file ? file : null;
        return new BuildRequest
        {
            SourcePath = windows.Root,
            WorkspaceRoot = _context.Build.Layout.Root,
            Indexes = [1],
            KnownImages = [windows.ToImageInfo()],
            PresetDirectory = path is null ? null : WinPath.GetDirectoryName(path),
            PresetFile = path,
            Installed = Request(),
        };
    }

    private void Notify()
    {
        CompareCommand.NotifyCanExecuteChanged();
        SimulateCommand.NotifyCanExecuteChanged();
        ApplyCommand.NotifyCanExecuteChanged();
    }
}
