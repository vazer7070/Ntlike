using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Étape du démarrage rapide (lien vers une page).</summary>
/// <param name="PageTypeName">Nom court du type de page cible (ex. <c>SourceViewModel</c>).</param>
public sealed record QuickStep(int Number, string Title, string Description, string Glyph, string PageTypeName)
{
    public Type? PageType => typeof(QuickStep).Assembly.GetType(typeof(QuickStep).Namespace + "." + PageTypeName, throwOnError: false);

    public bool IsAvailable => PageType is not null;
}

/// <summary>Accueil : présentation, presets récents et démarrage rapide.</summary>
public sealed partial class HomeViewModel : PageViewModel
{
    private readonly IAppSettingsStore _settingsStore;
    private readonly IMessenger _messenger;

    public HomeViewModel(ProjectSession session, IAppSettingsStore settingsStore, IMessenger messenger)
        : base(session)
    {
        _settingsStore = settingsStore;
        _messenger = messenger;
        RecentPresets = new ObservableCollection<string>(session.Settings.RecentPresets);
    }

    public override string Title => "Accueil";

    public override string? Subtitle => "Personnalisez une image Windows : alléger, intégrer, configurer, déployer.";

    public override string Glyph => "\uE80F";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 0;

    public ObservableCollection<string> RecentPresets { get; }

    /// <summary>Parcours conseillé ; les pages absentes sont affichées désactivées.</summary>
    public IReadOnlyList<QuickStep> QuickSteps { get; } =
    [
        new(1, "Choisir la source", "ISO, dossier d'installation ou fichier WIM/ESD ; choix des éditions.", "\uE958", "SourceViewModel"),
        new(2, "Alléger", "Retirer applications, capacités, fonctionnalités et paquets.", "\uE74D", "AppsViewModel"),
        new(3, "Intégrer", "Mises à jour, pilotes, fonctionnalités et logiciels.", "\uE710", "UpdatesViewModel"),
        new(4, "Configurer", "Registre, services, réglages, fichier de réponses, domaine.", "\uE713", "UnattendViewModel"),
        new(5, "Déployer", "FOG, WDS ou kit de déploiement réseau.", "\uE968", "FogViewModel"),
        new(6, "Appliquer", "Vérifier le plan, appliquer, créer l'ISO ou exporter un script.", "\uE768", "ApplyViewModel"),
    ];

    public string PresetName => Session.Preset.Name;

    public override Task OnActivatedAsync()
    {
        RecentPresets.Clear();
        foreach (var path in Session.Settings.RecentPresets)
        {
            RecentPresets.Add(path);
        }

        OnPropertyChanged(nameof(PresetName));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (!string.IsNullOrEmpty(path))
        {
            _messenger.Send(new OpenPresetRequest(path));
        }
    }

    [RelayCommand]
    private void ClearRecent()
    {
        Session.Settings.RecentPresets.Clear();
        RecentPresets.Clear();
        _settingsStore.Save(Session.Settings);
    }

    [RelayCommand]
    private void GoToStep(QuickStep? step)
    {
        if (step?.PageType is { } pageType)
        {
            _messenger.Send(new NavigateToPageRequest(pageType));
        }
    }
}
