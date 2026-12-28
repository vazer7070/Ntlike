using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Downloads;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Case d'un composant de <c>updates.components</c>.</summary>
public sealed class ComponentOption(ComponentInfo info, Func<List<WindowsComponent>> read, Action changed) : ObservableObject
{
    public string Label => info.Name;

    /// <summary>Où il s'installe.</summary>
    public string Place => info.IsInImage ? "dans l'image" : "au premier démarrage";

    public bool IsChecked
    {
        get => read().Contains(info.Component);
        set
        {
            if (IsChecked == value)
            {
                return;
            }

            var chosen = read();
            chosen.RemoveAll(c => c == info.Component);
            if (value)
            {
                chosen.Add(info.Component);
                chosen.Sort();
            }

            changed();
            OnPropertyChanged();
        }
    }

    internal void Reload() => OnPropertyChanged(nameof(IsChecked));
}

/// <summary>Ce que Windows Update ne met pas dans une image : antivirus, composants publiés à part ; et les fichiers gardés entre deux constructions.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Integrate.UpdateComponentsView</c>.</remarks>
public sealed partial class UpdateComponentsViewModel : ObservableObject
{
    private readonly ProjectSession _session;
    private readonly IDialogService _dialogs;
    private readonly UpdateStorage _storage;
    private readonly ActivityLog _log;
    private readonly LatestTask _reading = new();

    /// <summary>« 6,2 Go : téléchargements 4,1 Go, paquets extraits 2,1 Go », ou null si rien n'est gardé.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearCommand))]
    private string? _storageText;

    internal UpdateComponentsViewModel(ProjectSession session, IDialogService dialogs, UpdateStorage storage, ActivityLog log)
    {
        _session = session;
        _dialogs = dialogs;
        _storage = storage;
        _log = log;
        Components = [.. ComponentUpdates.All.Select(c => new ComponentOption(c, () => Options.Components ??= [], session.MarkDirty))];
        Kit = Field(() => Defender.Kit, value => Defender.Kit = value, "Kit de Microsoft Defender", "Kit de Microsoft Defender (*.zip;*.cab)|*.zip;*.cab");
        Installer = Field(() => Defender.Installer, value => Defender.Installer = value, "Définitions de Microsoft Defender", "Programmes (*.exe)|*.exe");
    }

    private UpdateOptions Options => _session.Preset.Updates;

    private DefenderUpdateOptions Defender => Options.Defender ??= new DefenderUpdateOptions();

    /// <summary>Composants publiés à part par Microsoft.</summary>
    public IReadOnlyList<ComponentOption> Components { get; }

    /// <summary>Kit fourni par l'utilisateur, au lieu de celui de Microsoft.</summary>
    public PathFieldViewModel Kit { get; }

    /// <summary>Programme fourni par l'utilisateur, au lieu de celui de Microsoft.</summary>
    public PathFieldViewModel Installer { get; }

    /// <summary>Met à jour l'antivirus dans l'image.</summary>
    public bool DefenderInImage
    {
        get => Defender.InImage;
        set => Set(Defender.InImage, value, v => Defender.InImage = v, nameof(DefenderInImage));
    }

    /// <summary>Installe les dernières définitions au premier démarrage.</summary>
    public bool DefenderAtFirstStart
    {
        get => Defender.AtFirstStart;
        set => Set(Defender.AtFirstStart, value, v => Defender.AtFirstStart = v, nameof(DefenderAtFirstStart));
    }

    /// <summary>Garde chaque édition une fois mise à jour.</summary>
    public bool KeepServicedImage
    {
        get => Options.KeepServicedImage;
        set => Set(Options.KeepServicedImage, value, v => Options.KeepServicedImage = v, nameof(KeepServicedImage));
    }

    /// <summary>Fin de la lecture des tailles.</summary>
    internal Task Reading => _reading.Completion;

    /// <summary>Relit le preset et la place occupée.</summary>
    internal void Reload()
    {
        foreach (var component in Components)
        {
            component.Reload();
        }

        Kit.Reload();
        Installer.Reload();
        OnPropertyChanged(nameof(DefenderInImage));
        OnPropertyChanged(nameof(DefenderAtFirstStart));
        OnPropertyChanged(nameof(KeepServicedImage));
    }

    internal Task ReadStorage() => _reading.Start(async token =>
    {
        var root = IntegrationPaths.FromSession(_session).WorkspaceRoot;
        var size = await Task.Run(() => _storage.Read(root), token);
        token.ThrowIfCancellationRequested();
        StorageText = Text(size);
    });

    private bool CanClear => StorageText is not null;

    /// <summary>Supprime les fichiers gardés.</summary>
    [RelayCommand(CanExecute = nameof(CanClear))]
    private async Task ClearAsync()
    {
        if (!_dialogs.Confirm("Vider", $"{StorageText}. Tout supprimer ?", isDanger: true))
        {
            return;
        }

        var root = IntegrationPaths.FromSession(_session).WorkspaceRoot;
        try
        {
            var freed = await Task.Run(() => _storage.Clear(root));
            _log.Success($"Mises à jour gardées supprimées : {DownloadText.Size(freed.Total)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Vider", ex.Message);
        }

        await ReadStorage();
    }

    private static string? Text(UpdateStorageSize size)
    {
        var parts = new[] { ("téléchargements", size.Downloads), ("paquets extraits", size.Extracted), ("éditions gardées", size.Images) }
            .Where(p => p.Item2 > 0)
            .Select(p => $"{p.Item1} {DownloadText.Size(p.Item2)}")
            .ToList();
        return parts.Count == 0 ? null : IntegrationText.Capitalize(string.Join(", ", parts));
    }

    private void Set(bool current, bool value, Action<bool> write, string property)
    {
        if (current == value)
        {
            return;
        }

        write(value);
        _session.MarkDirty();
        OnPropertyChanged(property);
    }

    private PathFieldViewModel Field(Func<string?> get, Action<string?> set, string label, string filter) =>
        new(get, set, _session.MarkDirty, _dialogs, () => IntegrationPaths.FromSession(_session))
        {
            Label = label,
            Placeholder = "Téléchargé chez Microsoft",
            FileFilter = filter,
        };
}
