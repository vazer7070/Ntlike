using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;

namespace Ntlike.App.ViewModels;

/// <summary>Groupes de navigation (barre latérale), dans l'ordre d'affichage.</summary>
public enum NavGroup
{
    /// <summary>Source : support, éditions, montage.</summary>
    Source,

    /// <summary>Alléger : applications, capacités, fonctionnalités, paquets.</summary>
    Remove,

    /// <summary>Intégrer : mises à jour, pilotes, fonctionnalités, logiciels.</summary>
    Integrate,

    /// <summary>Configurer : réglages, services, unattend, domaine.</summary>
    Configure,

    /// <summary>Déployer : FOG, WDS, kit réseau.</summary>
    Deploy,

    /// <summary>Finaliser : application, ISO, export.</summary>
    Finish,
}

/// <summary>
/// Base des pages. Chaque page concrète est découverte automatiquement (réflexion) ; sa vue WPF est trouvée par convention :
/// <c>Ntlike.App.ViewModels.Pages.XxxViewModel</c> → <c>Ntlike.Gui.Views.XxxView</c>.
/// </summary>
public abstract partial class PageViewModel : ObservableObject
{
    protected PageViewModel(ProjectSession session)
    {
        Session = session;
    }

    public ProjectSession Session { get; }

    /// <summary>Titre (barre latérale et en-tête).</summary>
    public abstract string Title { get; }

    /// <summary>Sous-titre explicatif affiché sous le titre.</summary>
    public virtual string? Subtitle => null;

    /// <summary>Glyphe Segoe Fluent Icons / MDL2 Assets (ex. <c>"\uE7F8"</c>).</summary>
    public abstract string Glyph { get; }

    public abstract NavGroup Group { get; }

    /// <summary>Ordre dans le groupe.</summary>
    public virtual int Order => 100;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>Appelé quand la page devient visible.</summary>
    public virtual Task OnActivatedAsync() => Task.CompletedTask;

    /// <summary>Appelé quand la page est quittée.</summary>
    public virtual void OnDeactivated()
    {
    }
}
