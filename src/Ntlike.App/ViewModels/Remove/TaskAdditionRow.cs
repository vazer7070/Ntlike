using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Remove;

/// <summary>Tâche planifiée à créer (<c>additions.tasks</c>) ; chaque modification est écrite aussitôt dans le preset.</summary>
public sealed partial class TaskAdditionRow : ObservableObject
{
    internal const string XmlFilter = "Tâche exportée (*.xml)|*.xml|Tous les fichiers (*.*)|*.*";

    private readonly IDialogService _dialogs;
    private readonly PresetPathResolver _paths;
    private readonly Action _changed;
    private bool _usesXml;
    private string? _lastXmlFile;

    internal TaskAdditionRow(ScheduledTaskAddition task, IDialogService dialogs, PresetPathResolver paths, Action changed)
    {
        Task = task;
        _dialogs = dialogs;
        _paths = paths;
        _changed = changed;
        _usesXml = task.XmlFile is not null;
    }

    internal ScheduledTaskAddition Task { get; }

    public static IReadOnlyList<Choice<TaskTriggerKind>> TriggerChoices { get; } = Choices.ForEnum<TaskTriggerKind>(k => k switch
    {
        TaskTriggerKind.Startup => "Au démarrage",
        TaskTriggerKind.Logon => "À l'ouverture de session",
        TaskTriggerKind.Daily => "Tous les jours",
        TaskTriggerKind.Weekly => "Tous les lundis",
        _ => null,
    });

    public static IReadOnlyList<Choice<TaskPrincipalKind>> PrincipalChoices { get; } = Choices.ForEnum<TaskPrincipalKind>(k => k switch
    {
        TaskPrincipalKind.System => "SYSTEM",
        TaskPrincipalKind.InteractiveUser => "Utilisateur connecté",
        _ => null,
    });

    public IReadOnlyList<Choice<TaskTriggerKind>> Triggers => TriggerChoices;

    public IReadOnlyList<Choice<TaskPrincipalKind>> Principals => PrincipalChoices;

    public bool IsEnabled
    {
        get => Task.Enabled;
        set => Set(Task.Enabled, value, v => Task.Enabled = v, nameof(IsEnabled));
    }

    /// <summary>Chemin et nom (<c>\Contoso\Inventaire</c>).</summary>
    public string Name
    {
        get => Task.Name;
        set => Set(Task.Name, value ?? string.Empty, v => Task.Name = v.Trim(), nameof(Name));
    }

    /// <summary>La tâche vient d'un fichier XML ; sinon elle est décrite ici.</summary>
    public bool UsesXml
    {
        get => _usesXml;
        set
        {
            if (_usesXml == value)
            {
                return;
            }

            _usesXml = value;
            _lastXmlFile = value ? _lastXmlFile : Task.XmlFile;
            Task.XmlFile = value ? _lastXmlFile ?? string.Empty : null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(XmlFile));
            Changed();
        }
    }

    public string? XmlFile
    {
        get => Task.XmlFile;
        set => Set(Task.XmlFile, value, v => Task.XmlFile = PresetPathResolver.Clean(v) ?? string.Empty, nameof(XmlFile));
    }

    public string? Program
    {
        get => Task.Program;
        set => Set(Task.Program, value, v => Task.Program = PresetPathResolver.Clean(v), nameof(Program));
    }

    public string? Arguments
    {
        get => Task.Arguments;
        set => Set(Task.Arguments, value, v => Task.Arguments = string.IsNullOrWhiteSpace(v) ? null : v, nameof(Arguments));
    }

    public TaskTriggerKind Trigger
    {
        get => Task.Trigger;
        set => Set(Task.Trigger, value, v => Task.Trigger = v, nameof(Trigger));
    }

    public bool HasTime => Trigger is TaskTriggerKind.Daily or TaskTriggerKind.Weekly;

    public string Time
    {
        get => Task.Time;
        set => Set(Task.Time, value ?? string.Empty, v => Task.Time = v.Trim(), nameof(Time));
    }

    public TaskPrincipalKind RunAs
    {
        get => Task.RunAs;
        set => Set(Task.RunAs, value, v => Task.RunAs = v, nameof(RunAs));
    }

    public bool HighestPrivileges
    {
        get => Task.HighestPrivileges;
        set => Set(Task.HighestPrivileges, value, v => Task.HighestPrivileges = v, nameof(HighestPrivileges));
    }

    /// <summary>« Tous les jours à 12:00 », ou « Fichier XML ».</summary>
    public string When => UsesXml ? "Fichier XML"
        : TriggerChoices.First(c => c.Value == Trigger).Label + (HasTime ? " à " + Time : string.Empty);

    public string? Command => UsesXml ? XmlFile : string.Join(' ', new[] { Program, Arguments }.Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>Problème affiché sur la ligne et sous la fiche.</summary>
    [ObservableProperty]
    private string? _problem;

    [RelayCommand]
    private void BrowseXml()
    {
        var current = _paths.TryResolve(XmlFile) is { } path ? WinPath.GetDirectoryName(path) : _paths.PresetDirectory;
        if (_dialogs.OpenFile("Tâche exportée", XmlFilter, current) is { } file)
        {
            XmlFile = _paths.ToPortablePath(file);
        }
    }

    /// <summary>Valeurs qui empêcheraient la création, ou null.</summary>
    internal string? FindProblem()
    {
        if (UsesXml)
        {
            return string.IsNullOrWhiteSpace(XmlFile) ? "Fichier XML manquant" : null;
        }

        return string.IsNullOrWhiteSpace(Name.Trim('\\')) ? "Nom manquant"
            : string.IsNullOrWhiteSpace(Program) ? "Programme manquant"
            : HasTime && !TimeOnly.TryParseExact(Time, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)
                ? "Heure attendue : HH:mm"
                : null;
    }

    private void Set<T>(T current, T value, Action<T> set, string property)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        set(value);
        OnPropertyChanged(property);
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasTime));
        OnPropertyChanged(nameof(When));
        OnPropertyChanged(nameof(Command));
        _changed();
    }
}
