using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Preset ou image ouverts récemment.</summary>
public sealed record RecentFile(string Path)
{
    /// <summary>Nom du fichier (sans l'extension d'un preset) ou du dossier.</summary>
    public string Name { get; } = NameOf(Path);

    /// <summary>Dossier qui le contient.</summary>
    public string? Folder { get; } = WinPath.GetDirectoryName(Path);

    private static string NameOf(string path)
    {
        const string presetExtension = ".ntlike.json";
        var name = WinPath.GetFileName(path);
        return name.Length == 0
            ? path
            : name.Length > presetExtension.Length && name.EndsWith(presetExtension, StringComparison.OrdinalIgnoreCase) ? name[..^presetExtension.Length] : name;
    }
}

/// <summary>Accueil : ouvrir ou télécharger une image, créer ou ouvrir un preset, reprendre un travail récent.</summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly PresetDocumentService _presets;
    private readonly IDialogService _dialogs;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IMessenger _messenger;
    private readonly ActivityLog _log;

    public HomeViewModel(
        ProjectSession session,
        PresetDocumentService presets,
        IDialogService dialogs,
        IAppSettingsStore settingsStore,
        IMessenger messenger,
        ActivityLog log)
        : base(session)
    {
        _presets = presets;
        _dialogs = dialogs;
        _settingsStore = settingsStore;
        _messenger = messenger;
        _log = log;
        Reload();

        // Levé après chaque ouverture et chaque enregistrement, une fois les presets récents à jour.
        presets.HealthChanged += (_, _) => Reload();
    }

    public override string Title => "Accueil";

    public override string Glyph => "\uE80F";

    public override NavGroup Group => NavGroup.Source;

    public override PageSystems Systems => PageSystems.All;

    public override int Order => 0;

    public ObservableCollection<RecentFile> RecentSources { get; } = new();

    public ObservableCollection<RecentFile> RecentPresets { get; } = new();

    public override Task OnActivatedAsync()
    {
        Reload();
        return Task.CompletedTask;
    }

    /// <summary>Fichiers ou dossiers déposés sur la page : un preset ou une image.</summary>
    public void Drop(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (SourceClassifier.PickDropped(paths) is { } path)
        {
            Open(path);
        }
    }

    // ----- Images -----

    [RelayCommand]
    private void OpenSourceFile() =>
        Open(_dialogs.OpenFile("Ouvrir une image", SourceClassifier.FileFilter, SourceClassifier.LastDirectory(Session.Settings)));

    [RelayCommand]
    private void OpenSourceFolder() =>
        Open(_dialogs.OpenFolder("Ouvrir un dossier", SourceClassifier.LastDirectory(Session.Settings)));

    [RelayCommand]
    private void Download() => _messenger.Send(new NavigateToPageNamedRequest("DownloadViewModel"));

    // ----- Presets -----

    [RelayCommand]
    private void NewPreset() => _presets.CreateEmpty();

    [RelayCommand]
    private void NewPresetFromTemplate() => _presets.CreateFromTemplate();

    [RelayCommand]
    private void OpenPreset() => _presets.Open();

    // ----- Récents -----

    [RelayCommand]
    private void OpenRecent(RecentFile? file) => Open(file?.Path);

    /// <summary>Retire un élément de sa liste ; le fichier n'est pas touché.</summary>
    [RelayCommand]
    private void RemoveRecent(RecentFile? file)
    {
        if (file is null)
        {
            return;
        }

        var settings = Session.Settings;
        settings.RecentPresets.RemoveAll(p => p == file.Path);
        settings.RecentSources.RemoveAll(p => p == file.Path);
        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
        }

        Reload();
    }

    private void Open(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        if (SourceClassifier.IsImport(path))
        {
            _messenger.Send(new ImportFileRequest(path));
        }
        else if (SourceClassifier.IsPreset(path))
        {
            _messenger.Send(new OpenPresetRequest(path));
        }
        else
        {
            _messenger.Send(new OpenSourceRequest(path));
        }
    }

    private void Reload()
    {
        Fill(RecentSources, Session.Settings.RecentSources);
        Fill(RecentPresets, Session.Settings.RecentPresets);

        static void Fill(ObservableCollection<RecentFile> list, List<string> paths)
        {
            if (list.Select(f => f.Path).SequenceEqual(paths))
            {
                return;
            }

            list.Clear();
            foreach (var path in paths)
            {
                list.Add(new RecentFile(path));
            }
        }
    }
}
