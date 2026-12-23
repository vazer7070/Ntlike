using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Linux;

/// <summary>Paquets de l'image et ce que le preset en retire : lu et calculé hors du fil de l'interface, commun aux onglets de « Paquets ».</summary>
public sealed partial class LinuxPackageChoices : ObservableObject
{
    private readonly LinuxContents _contents;
    private readonly ActivityLog _log;
    private readonly LatestTask _loading = new();
    private readonly LatestTask _effect = new();
    private bool _isStale = true;

    public LinuxPackageChoices(ProjectSession session, LinuxContents contents, ActivityLog log)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _contents = contents ?? throw new ArgumentNullException(nameof(contents));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        contents.Invalidated += (_, _) => Invalidate();
        contents.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LinuxContents.Target))
            {
                Invalidate();
            }
        };
        session.PresetReplaced += (_, _) => Refresh();
    }

    public ProjectSession Session { get; }

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Contenu du système, ou null s'il n'est pas lu.</summary>
    public LinuxPackageInventory? Inventory { get; private set; }

    /// <summary>Image et dépendances ; null si les paquets ne sont pas lus.</summary>
    public LinuxPackageTarget? Target { get; private set; }

    /// <summary>Demande du preset, ou null si les paquets ne sont pas lus.</summary>
    public LinuxRemovalRequest? Request { get; private set; }

    /// <summary>Ce qui part de l'image.</summary>
    public LinuxRemovalEffect Effect { get; private set; } = new();

    /// <summary>Texte d'une liste vide.</summary>
    public string EmptyText => Session.LinuxImage is null ? "Aucune image" : IsBusy ? string.Empty : Inventory is null || (!Inventory.IsRead && Inventory.Packages.Count == 0) ? "Paquets non lus" : "Aucun paquet";

    /// <summary>Un autre système a été lu.</summary>
    public event EventHandler? Loaded;

    /// <summary>L'effet des retraits a été recalculé.</summary>
    public event EventHandler? EffectChanged;

    /// <summary>Un autre preset, ou une modification faite par un autre onglet.</summary>
    public event EventHandler? OptionsChanged;

    /// <summary>Fin des lectures et des calculs en cours.</summary>
    internal Task Completion => Task.WhenAll(_loading.Completion, _effect.Completion);

    private bool IsActive { get; set; }

    public async Task ActivateAsync()
    {
        IsActive = true;
        if (_isStale)
        {
            await _loading.Start(LoadAsync);
        }
        else
        {
            await UpdateAsync();
        }
    }

    public void Deactivate() => IsActive = false;

    /// <summary>Lit une fois une partie du système.</summary>
    public async Task<T?> ReadAsync<T>(string key, Func<ILinuxRoot, CancellationToken, T> read, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await _contents.ReadAsync(key, read, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _log.Warning($"Image non lue : {ex.Message}");
            return null;
        }
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    public void Changed()
    {
        Session.MarkDirty();
        Refresh();
    }

    /// <summary>Premier message d'erreur du moteur pour une valeur seule, ou null.</summary>
    /// <param name="write">Écrit la valeur dans un preset vide.</param>
    public string? Problem(Action<Preset> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var preset = new Preset { System = PresetSystem.Linux };
        write(preset);
        return PresetValidator.Validate(preset, new PresetValidationContext { LinuxImage = Session.LinuxImage })
            .FirstOrDefault(i => i.Severity == IssueSeverity.Error && i.Path?.StartsWith("linux.", StringComparison.Ordinal) == true) is null ? null : "valeur impossible.";
    }

    internal Task UpdateAsync() => _effect.Start(async token =>
    {
        if (Target is { } target)
        {
            var request = target.Request(Session.Preset.Linux);
            var effect = await Task.Run(() => request.Effect(target.Graph), token);
            token.ThrowIfCancellationRequested();
            (Request, Effect) = (request, effect);
        }

        EffectChanged?.Invoke(this, EventArgs.Empty);
    });

    private void Refresh()
    {
        OptionsChanged?.Invoke(this, EventArgs.Empty);
        if (IsActive)
        {
            _ = UpdateAsync();
        }
    }

    private void Invalidate()
    {
        _isStale = true;
        if (IsActive)
        {
            _ = _loading.Start(LoadAsync);
        }
    }

    private async Task LoadAsync(CancellationToken token)
    {
        IsBusy = true;
        OnPropertyChanged(nameof(EmptyText));
        try
        {
            var inventory = await ReadAsync("packages", (root, t) => LinuxPackageInventory.Read(root, "fr", t), token);
            var graph = inventory is { IsRead: true } ? await Task.Run(() => inventory.Graph, token) : null;
            token.ThrowIfCancellationRequested();
            Inventory = inventory;
            Target = graph is null || inventory is null ? null : new LinuxPackageTarget(graph, inventory.Family, Session.LinuxImage?.Distribution, Session.LinuxImage?.Architecture);
            (Request, Effect) = (null, new LinuxRemovalEffect());
            _isStale = false;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsBusy = false;
            }

            OnPropertyChanged(nameof(EmptyText));
        }

        Loaded?.Invoke(this, EventArgs.Empty);
        await UpdateAsync();
    }
}
