using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels;

/// <summary>Groupe de pages affiché dans la barre latérale.</summary>
public sealed class NavGroupViewModel
{
    public NavGroupViewModel(NavGroup group, IEnumerable<PageViewModel> pages)
    {
        Group = group;
        Pages = new ObservableCollection<PageViewModel>(pages);
    }

    public NavGroup Group { get; }

    public string Title => TitleOf(Group);

    /// <summary>Titre français d'un groupe de navigation.</summary>
    public static string TitleOf(NavGroup group) => group switch
    {
        NavGroup.Source => "Source",
        NavGroup.Remove => "Alléger",
        NavGroup.Integrate => "Intégrer",
        NavGroup.Configure => "Configurer",
        NavGroup.Deploy => "Déployer",
        NavGroup.Finish => "Finaliser",
        _ => group.ToString(),
    };

    public ObservableCollection<PageViewModel> Pages { get; }
}

/// <summary>Fenêtre principale : navigation, gestion du preset, barre d'état et journal.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    public const string PresetFilter = "Presets NTLike (*.ntlike.json;*.json)|*.ntlike.json;*.json|Tous les fichiers (*.*)|*.*";

    private readonly IDialogService _dialogs;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IClipboardService _clipboard;

    public MainViewModel(
        IEnumerable<PageViewModel> pages,
        ProjectSession session,
        ActivityLog log,
        BusyService busy,
        IDialogService dialogs,
        IAppSettingsStore settingsStore,
        IClipboardService clipboard,
        IMessenger messenger)
    {
        Session = session;
        Log = log;
        Busy = busy;
        _dialogs = dialogs;
        _settingsStore = settingsStore;
        _clipboard = clipboard;

        var ordered = pages.OrderBy(p => p.Group).ThenBy(p => p.Order).ThenBy(p => p.Title, StringComparer.CurrentCulture).ToList();
        Pages = new ObservableCollection<PageViewModel>(ordered);
        Groups = new ObservableCollection<NavGroupViewModel>(
            ordered.GroupBy(p => p.Group).OrderBy(g => g.Key).Select(g => new NavGroupViewModel(g.Key, g)));
        _selectedPage = ordered.FirstOrDefault();

        Session.PropertyChanged += OnSessionPropertyChanged;

        messenger.Register<MainViewModel, OpenPresetRequest>(this, static (r, m) =>
        {
            if (r.ConfirmDiscard())
            {
                r.OpenPresetFile(m.Path);
            }
        });
        messenger.Register<MainViewModel, NavigateToPageRequest>(this, static (r, m) =>
        {
            var page = r.Pages.FirstOrDefault(p => p.GetType() == m.PageType);
            if (page is not null)
            {
                r.SelectedPage = page;
            }
        });
        messenger.Register<MainViewModel, NavigateToPageNamedRequest>(this, static (r, m) =>
        {
            var page = r.Pages.FirstOrDefault(p => string.Equals(p.GetType().Name, m.PageTypeName, StringComparison.Ordinal));
            if (page is not null)
            {
                r.SelectedPage = page;
            }
        });
    }

    public ProjectSession Session { get; }

    public ActivityLog Log { get; }

    public BusyService Busy { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    public ObservableCollection<NavGroupViewModel> Groups { get; }

    [ObservableProperty]
    private PageViewModel? _selectedPage;

    [ObservableProperty]
    private bool _isLogVisible;

    public string WindowTitle =>
        $"NTLike — {Session.Preset.Name}{(Session.IsDirty ? " *" : string.Empty)}" +
        (Session.PresetPath is null ? string.Empty : $" ({Path.GetFileName(Session.PresetPath)})");

    public async Task InitializeAsync()
    {
        if (SelectedPage is not null)
        {
            await SelectedPage.OnActivatedAsync().ConfigureAwait(true);
        }
    }

    async partial void OnSelectedPageChanged(PageViewModel? oldValue, PageViewModel? newValue)
    {
        oldValue?.OnDeactivated();
        if (newValue is not null)
        {
            try
            {
                await newValue.OnActivatedAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Log.Error($"{newValue.Title} : {ex.Message}");
            }
        }
    }

    [RelayCommand]
    private void NewPreset()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        Session.LoadPreset(new Preset { CreatedAt = DateTimeOffset.Now }, null);
        Log.Info("Nouveau preset.");
    }

    [RelayCommand]
    private void OpenPreset()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        var settings = Session.Settings;
        var path = _dialogs.OpenFile("Ouvrir un preset", PresetFilter, settings.LastPresetDirectory);
        if (path is null)
        {
            return;
        }

        OpenPresetFile(path);
    }

    /// <summary>Ouvre un preset (utilisé aussi pour la liste des presets récents).</summary>
    public void OpenPresetFile(string path)
    {
        try
        {
            var preset = JsonSerializer.Deserialize<Preset>(File.ReadAllText(path), NtlikeJson.Options)
                ?? throw new InvalidDataException("Fichier vide.");
            Session.LoadPreset(preset, path);
            RememberPreset(path);
            Log.Success($"Preset ouvert : {path}");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Ouvrir un preset", $"Impossible de lire le preset :\n{ex.Message}");
        }
    }

    [RelayCommand]
    private void SavePreset()
    {
        if (Session.PresetPath is null)
        {
            SavePresetAs();
            return;
        }

        WritePreset(Session.PresetPath);
    }

    [RelayCommand]
    private void SavePresetAs()
    {
        var fileName = MakeFileName(Session.Preset.Name) + ".ntlike.json";
        var path = _dialogs.SaveFile("Enregistrer le preset", PresetFilter, fileName, Session.Settings.LastPresetDirectory);
        if (path is null)
        {
            return;
        }

        WritePreset(path);
    }

    [RelayCommand]
    private void ToggleLog() => IsLogVisible = !IsLogVisible;

    [RelayCommand]
    private void ClearLog() => Log.Clear();

    [RelayCommand]
    private void CopyLog() => _clipboard.SetText(Log.ToText());

    /// <summary>Retourne faux si l'utilisateur refuse d'abandonner des modifications non enregistrées.</summary>
    public bool ConfirmDiscard() =>
        !Session.IsDirty || _dialogs.Confirm("Modifications non enregistrées", "Le preset actuel a été modifié. Abandonner les modifications ?");

    private void WritePreset(string path)
    {
        try
        {
            Session.Preset.ModifiedAt = DateTimeOffset.Now;
            Session.Preset.CreatedAt ??= Session.Preset.ModifiedAt;
            File.WriteAllText(path, JsonSerializer.Serialize(Session.Preset, NtlikeJson.Options));
            Session.PresetPath = path;
            Session.IsDirty = false;
            RememberPreset(path);
            Log.Success($"Preset enregistré : {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError("Enregistrer le preset", $"Impossible d'écrire le fichier :\n{ex.Message}");
        }
    }

    private void RememberPreset(string path)
    {
        var settings = Session.Settings;
        settings.AddRecentPreset(path);
        settings.LastPresetDirectory = Path.GetDirectoryName(path);
        _settingsStore.Save(settings);
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.IsDirty) or nameof(ProjectSession.PresetPath) or nameof(ProjectSession.Preset))
        {
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    private static string MakeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['\\', '/', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "preset" : cleaned;
    }
}
