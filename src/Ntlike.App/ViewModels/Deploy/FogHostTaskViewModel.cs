using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Moment d'une tâche.</summary>
public enum FogTaskWhen
{
    Now,
    Once,

    /// <summary>Répétée, par une expression cron.</summary>
    Recurring,
}

/// <summary>Lancement d'une tâche sur les postes choisis ou sur un groupe.</summary>
public sealed partial class FogHostTaskViewModel : ObservableObject
{
    private static readonly int[] Common =
    [
        FogTaskTypes.Deploy, FogTaskTypes.Capture, FogTaskTypes.Multicast, FogTaskTypes.AllSnapins, FogTaskTypes.SingleSnapin, FogTaskTypes.WakeUp,
        FogTaskTypes.HardwareInventory, FogTaskTypes.Memtest, FogTaskTypes.DiskSurfaceTest, FogTaskTypes.DiskDiagnostics,
        FogTaskTypes.FastWipe, FogTaskTypes.NormalWipe, FogTaskTypes.FullWipe,
    ];

    private readonly FogContext _context;
    private readonly FogHostsViewModel _owner;
    private readonly IReadOnlyList<FogHostRow> _hosts;
    private string? _group;
    private int? _imageId;
    private int? _snapinId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSnapin), nameof(NeedsAccount), nameof(HasImage), nameof(IsErasing), nameof(RunsSnapins), nameof(GroupPlaceholder))]
    private int _taskType = FogTaskTypes.Deploy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOnce), nameof(IsRecurring))]
    private FogTaskWhen _when;

    [ObservableProperty]
    private DateTime _date = DateTime.Today.AddDays(1);

    [ObservableProperty]
    private string _time = "20:00";

    [ObservableProperty]
    private string _cron = "0 20 * * 1-5";

    [ObservableProperty]
    private bool _wake = true;

    [ObservableProperty]
    private bool _shutdown;

    [ObservableProperty]
    private bool _debug;

    [ObservableProperty]
    private bool _stopOnSnapinFailure;

    /// <summary>Remplace les tâches déjà en attente, au lieu de laisser ces postes.</summary>
    [ObservableProperty]
    private bool _replaceExisting;

    /// <summary>Compte Windows dont le mot de passe sera effacé.</summary>
    [ObservableProperty]
    private string _account = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    internal FogHostTaskViewModel(FogContext context, FogHostsViewModel owner, IReadOnlyList<FogHostRow> hosts)
    {
        _context = context;
        _owner = owner;
        _hosts = hosts;
        Operation = context.CreateOperation();
        Operation.RunningChanged += (_, _) => StartCommand.NotifyCanExecuteChanged();
        Image = new FogIdFieldViewModel("Image du poste", () => _imageId, v => _imageId = v, static () => { });
        Snapin = new FogIdFieldViewModel("Snapin", () => _snapinId, v => _snapinId = v, static () => { });
        Group = new FogTextFieldViewModel(string.Empty, () => _group, v => _group = v, () => OnPropertyChanged(nameof(TargetText)));
        RefreshLists();
    }

    public FogOperation Operation { get; }

    /// <summary>Tâches courantes, puis les autres types du serveur.</summary>
    public IReadOnlyList<Choice<int>> TaskTypes { get; private set; } = [];

    /// <summary>
    /// Groupe visé à la place des postes choisis. Un nom inconnu du serveur crée le groupe avec ces postes : un déploiement
    /// multicast ne vise qu'un groupe.
    /// </summary>
    public FogTextFieldViewModel Group { get; }

    public string GroupPlaceholder => TaskType == FogTaskTypes.Multicast ? "Nom du groupe" : "Aucun, postes choisis";

    public string TargetText => !string.IsNullOrWhiteSpace(_group) && Known(_group) is not null
        ? "Groupe " + _group.Trim()
        : _hosts is [var one] ? one.Name : FinishText.Count(_hosts.Count, "poste");

    /// <summary>Image de cette tâche. FOG n'en accepte une que pour un groupe : elle devient celle de chaque poste visé seul.</summary>
    public FogIdFieldViewModel Image { get; }

    public FogIdFieldViewModel Snapin { get; }

    public bool HasImage => TaskType is FogTaskTypes.Deploy or FogTaskTypes.Multicast or FogTaskTypes.DeployNoSnapins or FogTaskTypes.DeployDebug;

    public bool NeedsSnapin => TaskType == FogTaskTypes.SingleSnapin;

    public bool RunsSnapins => TaskType is FogTaskTypes.SingleSnapin or FogTaskTypes.AllSnapins or FogTaskTypes.Deploy or FogTaskTypes.Multicast;

    public bool NeedsAccount => TaskType == FogTaskTypes.PasswordReset;

    public bool IsErasing => FogTaskTypes.ErasesDisk(TaskType);

    public IReadOnlyList<Choice<FogTaskWhen>> Moments { get; } =
    [
        new(FogTaskWhen.Now, "Maintenant"),
        new(FogTaskWhen.Once, "À une date"),
        new(FogTaskWhen.Recurring, "Répétée"),
    ];

    public bool IsOnce => When == FogTaskWhen.Once;

    public bool IsRecurring => When == FogTaskWhen.Recurring;

    internal void RefreshLists()
    {
        var lists = _context.Connection.Lists;
        var others = lists.TaskTypes.Where(t => !Common.Contains(t.Id)).Select(t => new Choice<int>(t.Id, TypeLabel(t))).OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase);
        var wanted = Common.Select(t => new Choice<int>(t, FogTaskTypes.Describe(t))).Concat(others).ToList();
        if (!wanted.SequenceEqual(TaskTypes))
        {
            TaskTypes = wanted;
            OnPropertyChanged(nameof(TaskTypes));
        }

        Image.SetItems(lists.Images);
        Snapin.SetItems(lists.Snapins);
        Group.Suggest(lists.Groups.Select(g => g.Name));
    }

    private bool CanStart => Operation.IsIdle;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        FogTaskOptions options;
        FogTaskSchedule? schedule;
        try
        {
            if (((HasImage ? Image.Error : null) ?? (NeedsSnapin ? Snapin.Error : null)) is { } typo)
            {
                throw new ArgumentException(typo);
            }

            schedule = Schedule();
            options = Options();
            var group = !string.IsNullOrWhiteSpace(_group);
            if (options.Validate(group ? FogTaskTarget.Group(0) : FogTaskTarget.Host(0)) is [var problem, ..])
            {
                throw new ArgumentException(TaskType == FogTaskTypes.Multicast && !group ? "Un déploiement multicast vise un groupe : donnez son nom." : problem);
            }
        }
        catch (ArgumentException ex)
        {
            Operation.Clear();
            Operation.Fail("Tâche", FogErrors.Describe(ex));
            return;
        }

        var label = TaskTypes.FirstOrDefault(t => t.Value == TaskType)?.Label ?? FogTaskTypes.Describe(TaskType);
        string? image = null;
        if (HasImage && !string.IsNullOrWhiteSpace(_group))
        {
            var checkedImage = await Operation.RunAsync(label, async (_, token) => image = await GroupImageAsync(options, _group.Trim(), token));
            if (!checkedImage)
            {
                return;
            }
        }

        // La liste a pu être relue depuis l'ouverture du formulaire.
        var hosts = _owner.Find(_hosts.Select(h => h.Id).ToList()) is { } current && current.Count == _hosts.Count ? current : _hosts;
        var changes = options.ImageId is { } chosen && string.IsNullOrWhiteSpace(_group) ? ImageChanges(hosts, chosen) : [];
        var victims = Known(_group) is { } known ? "du groupe " + known.Name : "de " + TargetText;
        var question = IsErasing
            ? $"{label} : effacer le disque {victims}{(image is null ? string.Empty : $" et y mettre « {image} »")} ?"
            : TaskType is FogTaskTypes.Capture or FogTaskTypes.CaptureDebug ? CaptureQuestion(label, hosts) : null;
        if (question is not null && !_context.Dialogs.Confirm("Tâche", string.Join(Environment.NewLine, [question, .. changes]), isDanger: true))
        {
            return;
        }

        bool done;
        var newGroup = false;
        if (!string.IsNullOrWhiteSpace(_group))
        {
            var name = _group.Trim();
            done = await Operation.RunAsync(label, async (_, token) =>
            {
                var client = _context.Connection.Require();
                var group = await client.FindGroupByNameAsync(name, token);
                if (group is null)
                {
                    newGroup = true;
                    group = await client.CreateGroupAsync(new FogGroupDefinition { Name = name }, token);
                    await client.AddHostsToGroupAsync(group.Id!.Value, _hosts.Select(h => h.Id).ToList(), token);
                }

                await client.LaunchTaskAsync(FogTaskTarget.Group(group.Id!.Value), options, schedule, token);
            });
        }
        else
        {
            done = await _owner.ForEachAsync(label, hosts, (client, host, token) => client.LaunchTaskAsync(FogTaskTarget.Host(host.Id), options, schedule, token), Operation);
        }

        if (done)
        {
            _context.Log.Success($"FOG : {label}, {TargetText}{(schedule is null ? string.Empty : ", " + schedule)}.");
            _owner.ClosePanel();
            Launched?.Invoke(this, EventArgs.Empty);
        }

        if (changes.Count > 0)
        {
            await _owner.RefreshAsync();
        }

        if (newGroup)
        {
            await _context.Connection.ReloadListsAsync();
        }
    }

    /// <summary>La tâche est partie : la page montre les tâches.</summary>
    internal event EventHandler? Launched;

    private FogTaskOptions Options() => new()
    {
        TaskTypeId = TaskType,
        Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim(),
        ImageId = HasImage ? _imageId : null,
        SnapinId = NeedsSnapin ? _snapinId : null,
        AccountToReset = NeedsAccount ? Account.Trim() : null,
        StopOnSnapinFailure = RunsSnapins && StopOnSnapinFailure ? true : null,
        Shutdown = Shutdown,
        Wake = Wake,
        Debug = Debug ? true : null,
        Conflicts = ReplaceExisting ? FogGroupTaskConflicts.Replace : FogGroupTaskConflicts.Exclude,
    };

    /// <summary>Une ligne par image que les postes vont perdre.</summary>
    private List<string> ImageChanges(IReadOnlyList<FogHostRow> hosts, int chosen) => hosts
        .Where(h => h.Host.ImageId != chosen)
        .GroupBy(h => h.Host.ImageId is > 0 ? h.Host.ImageId : null)
        .Select(g => $"Image de {(g.Count() == 1 ? g.First().Name : FinishText.Count(g.Count(), "poste"))} : {ImageLabel(chosen, null)}"
            + (g.Key is { } old ? $" au lieu de {ImageLabel(old, g.First().Image)}." : ", jusqu'ici sans image."))
        .ToList();

    private string ImageLabel(int id, string? name) =>
        (string.IsNullOrEmpty(name) ? _context.Connection.Lists.Images.FirstOrDefault(i => i.Id == id)?.Name : name) is { } known ? $"« {known} »" : $"n° {id}";

    /// <summary>Null si aucun poste n'a d'image : il n'y a rien à remplacer.</summary>
    private string? CaptureQuestion(string label, IReadOnlyList<FogHostRow> hosts)
    {
        var images = hosts.Where(h => h.Host.ImageId is > 0).DistinctBy(h => h.Host.ImageId).Select(h => ImageLabel(h.Host.ImageId!.Value, h.Image)).ToList();
        return images.Count == 0 ? null : $"{label} : remplacer {(images.Count == 1 ? "l'image" : "les images")} {string.Join(", ", images)} du serveur ?";
    }

    private FogTaskSchedule? Schedule()
    {
        switch (When)
        {
            case FogTaskWhen.Once:
                if (!TimeOnly.TryParse(Time, FrenchFormat.Culture, out var time))
                {
                    throw new ArgumentException("Heure attendue, par exemple 20:00.");
                }

                var at = new DateTimeOffset(Date.Date + time.ToTimeSpan());
                return at <= DateTimeOffset.Now ? throw new ArgumentException("Cette date est passée.") : FogTaskSchedule.At(at);
            case FogTaskWhen.Recurring:
                return FogTaskSchedule.Cron(Cron);
            default:
                return null;
        }
    }

    /// <summary>
    /// Image que recevra tout le groupe ; null si chaque poste garde la sienne. FOG échoue sans explication quand un poste n'en a
    /// pas, et un multicast envoie à tous celle dont le numéro est le plus petit.
    /// </summary>
    private async Task<string?> GroupImageAsync(FogTaskOptions options, string name, CancellationToken token)
    {
        if (options.ImageId is { } chosen)
        {
            return _context.Connection.Lists.Images.FirstOrDefault(i => i.Id == chosen)?.Name ?? "n° " + chosen;
        }

        var hosts = _hosts;
        if (await _context.Connection.Require().FindGroupByNameAsync(name, token) is { Id: { } group })
        {
            var members = await _context.Connection.Require().ListGroupHostIdsAsync(group, token);
            hosts = _owner.Find(members);
        }

        var missing = hosts.Where(h => h.Host.ImageId is not > 0).Select(h => h.Name).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"{(missing is [var one] ? one : FinishText.Count(missing.Count, "poste"))} sans image : choisissez celle de la tâche.");
        }

        return TaskType == FogTaskTypes.Multicast ? hosts.MinBy(h => h.Host.ImageId)?.Image : null;
    }

    private FogNamed? Known(string? group) => _context.Connection.Lists.Groups.FirstOrDefault(g => string.Equals(g.Name, group?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Libellé français d'un type connu, sinon celui du serveur.</summary>
    internal static string TypeLabel(FogNamed type)
    {
        var text = FogTaskTypes.Describe(type.Id);
        return text.StartsWith("Tâche de type", StringComparison.Ordinal) ? type.Name : text;
    }
}
