using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Ajouts à l'image : capacités (fonctionnalités à la demande) et applications Appx/MSIX provisionnées.</summary>
public sealed partial class AdditionsViewModel : PageViewModel
{
    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly ActivityLog _log;
    private readonly LanguageSourceMemory _memory;
    private readonly LatestTask _analysis = new();
    private bool _isActive;

    public AdditionsViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, IPlanInputs inputs, BusyService busy, ActivityLog log, LanguageFilesViewModel files, LanguageSourceMemory memory)
        : base(session)
    {
        _dialogs = dialogs;
        _inputs = inputs;
        _log = log;
        _memory = memory;
        NewApp = new PathEntryViewModel(AddPath) { Placeholder = @"{preset}\Applications\Contoso.App.msixbundle" };
        Capabilities = new CapabilityAdditionsViewModel(session, messenger, busy, log, files, Edited);
        Load();
        session.PresetReplaced += (_, _) =>
        {
            Load();
            AnalyzeIfActive();
        };
        session.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot):
                    ReloadPaths();
                    AnalyzeIfActive();
                    break;
                case nameof(ProjectSession.SelectedEdition):
                    Capabilities.Reload();
                    AnalyzeIfActive();
                    break;
                case nameof(ProjectSession.Mounted) when _isActive:
                    Capabilities.Image.LoadAsync();
                    break;
            }
        };
        messenger.Register<AdditionsViewModel, ImageContentsChanged>(this, static (page, _) =>
        {
            if (page._isActive)
            {
                page.Capabilities.Image.LoadAsync();
            }
        });
    }

    public override string Title => "Ajouts";

    public override string Glyph => "\uECC8";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 40;

    /// <summary>Délai avant l'analyse pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan AnalysisDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin de l'analyse en cours.</summary>
    internal Task Analysis => _analysis.Completion;

    public CapabilityAdditionsViewModel Capabilities { get; }

    /// <summary>Saisie libre d'un paquet d'application.</summary>
    public PathEntryViewModel NewApp { get; }

    /// <summary>Applications à provisionner, dans l'ordre d'intégration.</summary>
    public ObservableCollection<AppPackageItem> Apps { get; } = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    private AppPackageItem? _selectedApp;

    /// <summary>Fichiers rattachés automatiquement à une application lors du dernier ajout, ou null.</summary>
    [ObservableProperty]
    private string? _notice;

    public string Summary
    {
        get
        {
            var disabled = Apps.Count(a => !a.Enabled);
            return Apps.Count == 0 ? string.Empty
                : IntegrationText.Count(Apps.Count, "application") + (disabled > 0 ? $", {IntegrationText.Count(disabled, "désactivée")}" : string.Empty);
        }
    }

    private List<AppxProvisioning> Models => Session.Preset.Features.AddAppx;

    public override bool ShowItem(string path, string text) => path == "features.addCapabilities" && Capabilities.List.Show(text);

    public override async Task OnActivatedAsync()
    {
        _isActive = true;
        Load();
        await Task.WhenAll(Analyze(TimeSpan.Zero), Capabilities.Image.LoadAsync());
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        _analysis.Cancel();
        Capabilities.Image.Cancel();
        IsBusy = false;
    }

    /// <summary>
    /// Ajoute des applications (boîtes de dialogue, glisser-déposer). Les bibliothèques et la licence livrées avec une seule
    /// application lui sont rattachées ; un dossier est remplacé par les fichiers qu'il contient.
    /// </summary>
    /// <returns>Nombre d'applications ajoutées.</returns>
    public int AddPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var rejected = new List<string>();
        var files = paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0).SelectMany(p => Expand(p, rejected))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToLookup(AppPackageFiles.RoleOf);
        var packages = files[AppFileRole.Package].ToList();
        var frameworks = files[AppFileRole.Framework].ToList();
        var licenses = files[AppFileRole.License].ToList();

        // Des bibliothèques ajoutées seules sont provisionnées pour elles-mêmes.
        var (apps, dependencies) = packages.Count > 0 ? (packages, frameworks) : (frameworks, []);
        var added = apps.Count(Add);
        Notice = null;
        if ((apps.Count == 1 || (apps.Count == 0 && licenses.Count > 0)) && SelectedApp is { } target)
        {
            var license = licenses.Count == 1 ? licenses[0] : null;
            if (target.Attach(dependencies, license))
            {
                Notice = AttachedText(target, dependencies.Count, license is not null);
            }

            rejected.AddRange(license is null ? licenses : []);
        }
        else
        {
            rejected.AddRange(dependencies);
            rejected.AddRange(licenses);
        }

        if (added > 0)
        {
            Edited();
        }

        if (rejected.Count > 0)
        {
            _dialogs.ShowWarning(
                Title,
                $"Fichiers ignorés : {IntegrationText.Join(rejected.Select(WinPath.GetFileName).ToList())}.");
        }

        return added;
    }

    [RelayCommand]
    private void AddFiles() => AddPaths(_dialogs.OpenFiles("Ajouter des applications", AppPackageItem.FileFilter, InitialDirectory()));

    [RelayCommand]
    private void AddFolder()
    {
        if (_dialogs.OpenFolder("Ajouter les applications d'un dossier", InitialDirectory()) is { Length: > 0 } folder)
        {
            AddPaths([folder]);
        }
    }

    /// <summary>Saisie libre : le paquet est ajouté même s'il n'existe pas (encore) sur cet ordinateur.</summary>
    private void AddPath(string path)
    {
        if (Add(path))
        {
            Notice = null;
            Edited();
        }
    }

    private bool HasSelection => SelectedApp is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Remove()
    {
        if (SelectedApp is not { } item)
        {
            return;
        }

        var index = Apps.IndexOf(item);
        Models.Remove(item.Model);
        Apps.Remove(item);
        SelectedApp = Apps.Count == 0 ? null : Apps[Math.Min(index, Apps.Count - 1)];
        Notice = null;
        Edited();
    }

    /// <summary>Vérifie de nouveau les fichiers.</summary>
    [RelayCommand]
    private Task RefreshAsync() => Analyze(TimeSpan.Zero);

    /// <summary>Remplace un dossier par les fichiers utiles qu'il contient, avec ceux de son sous-dossier « Dependencies ».</summary>
    /// <param name="rejected">Reçoit les fichiers d'un autre type et les dossiers sans application.</param>
    private IReadOnlyList<string> Expand(string path, List<string> rejected)
    {
        if (AppPackageFiles.RoleOf(path) != AppFileRole.Other)
        {
            return [path];
        }

        try
        {
            var files = _inputs.EnumerateFiles(path, "*", recurse: false).Where(f => AppPackageFiles.RoleOf(f) != AppFileRole.Other).ToList();
            if (files.Where(AppPackageFiles.IsPackage).ToList() is { Count: > 0 } packages)
            {
                var dependencies = AppPackageFiles.DependencyFolders(path, DependencyArchitecture(packages))
                    .SelectMany(folder => _inputs.EnumerateFiles(folder, "*", recurse: false))
                    .Where(AppPackageFiles.IsPackage);
                return [.. files, .. dependencies];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Lecture du dossier {path} impossible : {ex.Message}");
        }

        rejected.Add(path);
        return [];
    }

    /// <summary>Architecture des bibliothèques à joindre : celle annoncée par le paquet, sinon celle de l'édition choisie, sinon x64.</summary>
    private ImageArchitecture DependencyArchitecture(IReadOnlyList<string> packages) =>
        packages.Select(AppPackageFiles.ArchitectureOf).Append(Session.SelectedEdition?.Architecture ?? ImageArchitecture.Unknown)
            .FirstOrDefault(a => a != ImageArchitecture.Unknown, ImageArchitecture.Amd64);

    /// <summary>Ajoute un paquet et le sélectionne ; un paquet déjà présent est seulement sélectionné.</summary>
    private bool Add(string path)
    {
        if (Apps.FirstOrDefault(a => WinPath.EqualsPath(a.Model.PackagePath, path)) is { } existing)
        {
            SelectedApp = existing;
            return false;
        }

        // Région explicite : sans elle, Windows peut limiter l'installation aux applications épinglées au menu Démarrer.
        var model = new AppxProvisioning { PackagePath = path, Regions = AppPackageItem.AllRegions };
        Models.Add(model);
        var item = CreateItem(model);
        Apps.Add(item);
        SelectedApp = item;
        return true;
    }

    private static string AttachedText(AppPackageItem target, int dependencies, bool hasLicense)
    {
        var parts = new List<string>();
        if (dependencies > 0)
        {
            parts.Add(IntegrationText.Count(dependencies, "dépendance"));
        }

        if (hasLicense)
        {
            parts.Add("licence");
        }

        return $"Rattaché à {target.Name} : {string.Join(" et ", parts)}.";
    }

    /// <summary>Recrée la liste depuis le preset, en conservant la sélection.</summary>
    private void Load()
    {
        var selected = SelectedApp?.Model;
        var index = SelectedApp is null ? 0 : Apps.IndexOf(SelectedApp);
        Apps.Clear();
        foreach (var model in Models.Where(m => m is not null))
        {
            Apps.Add(CreateItem(model));
        }

        SelectedApp = Apps.FirstOrDefault(a => ReferenceEquals(a.Model, selected))
            ?? (Apps.Count == 0 ? null : Apps[Math.Clamp(index, 0, Apps.Count - 1)]);
        Notice = null;
        Capabilities.Reload();
        OnPropertyChanged(nameof(Summary));
    }

    private AppPackageItem CreateItem(AppxProvisioning model) => new(model, _dialogs, () => IntegrationPaths.FromSession(Session), Edited);

    /// <summary>Le preset vient d'être modifié.</summary>
    private void Edited()
    {
        Session.MarkDirty();
        OnPropertyChanged(nameof(Summary));
        Analyze(AnalysisDelay);
    }

    /// <summary>Le dossier du preset ou le support a changé : les chemins affichés aussi.</summary>
    private void ReloadPaths()
    {
        foreach (var app in Apps)
        {
            app.Path.Reload();
            app.License.Reload();
        }
    }

    private string? InitialDirectory()
    {
        var paths = IntegrationPaths.FromSession(Session);
        return paths.Resolve(Apps.LastOrDefault()?.Model.PackagePath) is { } last ? WinPath.GetDirectoryName(last) : paths.PresetDirectory;
    }

    private void AnalyzeIfActive()
    {
        if (_isActive)
        {
            Analyze(TimeSpan.Zero);
        }
    }

    /// <summary>Vérifie en arrière-plan les fichiers, le dossier source et les règles du moteur.</summary>
    private Task Analyze(TimeSpan delay) => _analysis.Start(async cancellationToken =>
    {
        IsBusy = true;
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }

            var request = AdditionsAnalyzer.CreateRequest(Session);
            var analysis = await Task.Run(() => AdditionsAnalyzer.Analyze(request, _inputs, _memory, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            StatusMessage = null;
            Capabilities.ApplyAnalysis(analysis);
            var architecture = Session.SelectedEdition?.Architecture ?? ImageArchitecture.Unknown;
            foreach (var app in Apps)
            {
                app.ApplyAnalysis(Models.IndexOf(app.Model) is >= 0 and var index && index < analysis.Apps.Count ? analysis.Apps[index] : null, architecture);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            StatusMessage = $"Vérification impossible : {ex.Message}";
            _log.Warning(StatusMessage);
        }
        finally
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                IsBusy = false;
            }
        }
    });
}
