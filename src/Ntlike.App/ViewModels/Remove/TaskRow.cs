using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Remove;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Inventory;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Page qui applique les choix faits sur les tâches.</summary>
internal interface ITaskOwner
{
    void ToggleRemoved(TaskRow row);

    void ToggleDisabled(TaskRow row);

    void OnExpandedChanged();
}

/// <summary>Tâche planifiée de l'image, ou dossier de tâches.</summary>
public sealed partial class TaskRow : ObservableObject
{
    private readonly ITaskOwner _owner;
    private readonly string _searchKey;
    private RemovalVerdict _removal;
    private RemovalVerdict _disabling;
    private RemovalVerdict _enabling;

    /// <param name="path">Chemin complet (<c>\Dossier\Tâche</c>), sans <c>\</c> final pour un dossier.</param>
    internal TaskRow(ITaskOwner owner, string path, string name, int level, ImageTaskInfo? task, IReadOnlyList<TaskRow> children)
    {
        _owner = owner;
        Path = path;
        Name = name;
        Level = level;
        Task = task;
        Children = children;
        Target = task is not null
            ? new RemovalTarget([path], [RemovalListEditor.Unit(path)])
            : new RemovalTarget([path + @"\*"], children.SelectMany(c => c.Target.Units).ToList());
        _searchKey = ChecklistViewModel.Fold(string.Join(' ', path, task?.Description, task?.Action, task?.Author));
    }

    public string Path { get; }

    public string Name { get; }

    /// <summary>Profondeur dans l'arborescence, à partir de 0.</summary>
    public int Level { get; }

    public bool IsFolder => Task is null;

    /// <summary>Vide pour un dossier, qui n'a pas d'étoile.</summary>
    public string? FavoriteId => IsFolder ? null : Path;

    public string? Action => Task?.Action;

    public string? Author => Task?.Author;

    public string? Description => Task?.Description;

    /// <summary>« Active » ou « Désactivée » ; null pour un dossier ou sans image.</summary>
    public string? Status { get; init; }

    public string ToolTip => Description is { Length: > 0 } text ? text : Path;

    internal ImageTaskInfo? Task { get; }

    internal IReadOnlyList<TaskRow> Children { get; }

    internal TaskRow? Parent { get; set; }

    internal RemovalTarget Target { get; }

    [ObservableProperty]
    private bool _isExpanded;

    public RemovalState Removal => _removal.State;

    /// <summary>Sort d'après <c>disableTasks</c> ; une tâche aussi activée le reste.</summary>
    public RemovalState Disabling => IsEnabling ? RemovalState.None : _disabling.State;

    /// <summary>Le preset active la tâche.</summary>
    public bool IsEnabling => _enabling.State == RemovalState.Removed && _removal.State != RemovalState.Removed;

    internal bool IsRemovalAsked => _removal.IsAsked;

    internal bool IsDisablingAsked => !IsEnabling && _disabling.IsAsked;

    /// <summary>Case « Retirer » ; une écriture inverse le choix.</summary>
    public bool? IsRemoved
    {
        get => ToCheck(_removal.State);
        set
        {
            _owner.ToggleRemoved(this);
            OnPropertyChanged();
        }
    }

    /// <summary>Case « Désactiver » ; une écriture inverse le choix.</summary>
    public bool? IsDisabled
    {
        get => ToCheck(Disabling);
        set
        {
            _owner.ToggleDisabled(this);
            OnPropertyChanged();
        }
    }

    public bool IsKept => !IsEnabling && (_removal.State == RemovalState.Kept || (_removal.State == RemovalState.None && _disabling.State == RemovalState.Kept));

    /// <summary>« Activée », « Conservée », ou l'ensemble ou le motif qui décide du sort de la tâche.</summary>
    public string? Choice => IsEnabling ? "Activée" : (_removal.Reason ?? _disabling.Reason) is { } reason ? reason.Replace("Conservé ", "Conservée ", StringComparison.Ordinal)
        : IsKept ? "Conservée"
        : _removal.State != RemovalState.None ? ComponentRow.ChoiceText(_removal, Target) : ComponentRow.ChoiceText(_disabling, Target);

    internal bool MatchesSearch(IEnumerable<string> terms) => terms.All(t => _searchKey.Contains(t, StringComparison.Ordinal));

    internal void SetVerdicts(RemovalVerdict removal, RemovalVerdict disabling, RemovalVerdict enabling)
    {
        if (removal != _removal || disabling != _disabling || enabling != _enabling)
        {
            _removal = removal;
            _disabling = disabling;
            _enabling = enabling;
            OnPropertyChanged(string.Empty);
        }
    }

    partial void OnIsExpandedChanged(bool value) => _owner.OnExpandedChanged();

    private static bool? ToCheck(RemovalState state) => state switch
    {
        RemovalState.Removed => true,
        RemovalState.Partial => null,
        _ => false,
    };
}

/// <summary>Arborescence des tâches, à partir de leurs chemins.</summary>
internal static class TaskTree
{
    /// <summary>Lignes de premier niveau ; les dossiers qui n'en contiennent qu'un autre sont réunis (<c>Microsoft\Windows</c>).</summary>
    /// <param name="hasStates">Faux si l'état des tâches est inconnu (aucune image).</param>
    public static IReadOnlyList<TaskRow> Build(ITaskOwner owner, IEnumerable<ImageTaskInfo> tasks, bool hasStates)
    {
        var root = new Folder();
        foreach (var task in tasks)
        {
            var parts = task.Path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var folder = root;
            foreach (var part in parts[..^1])
            {
                if (!folder.Folders.TryGetValue(part, out var child))
                {
                    folder.Folders.Add(part, child = new Folder());
                }

                folder = child;
            }

            folder.Tasks.TryAdd(parts[^1], task with { Path = '\\' + string.Join('\\', parts) });
        }

        return Rows(root, string.Empty, 0);

        List<TaskRow> Rows(Folder folder, string path, int level)
        {
            var rows = new List<TaskRow>();
            foreach (var (key, value) in folder.Folders)
            {
                var name = key;
                var child = value;
                while (child is { Tasks.Count: 0, Folders.Count: 1 })
                {
                    var only = child.Folders.First();
                    name += '\\' + only.Key;
                    child = only.Value;
                }

                var childPath = path + '\\' + name;
                var children = Rows(child, childPath, level + 1);
                var row = new TaskRow(owner, childPath, name, level, null, children);
                foreach (var item in children)
                {
                    item.Parent = row;
                }

                rows.Add(row);
            }

            rows.AddRange(folder.Tasks.Select(t => new TaskRow(owner, t.Value.Path, t.Key, level, t.Value, [])
            {
                Status = !hasStates ? null : t.Value.Enabled ? "Active" : "Désactivée",
            }));
            return rows;
        }
    }

    private sealed class Folder
    {
        public SortedDictionary<string, Folder> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

        public SortedDictionary<string, ImageTaskInfo> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
