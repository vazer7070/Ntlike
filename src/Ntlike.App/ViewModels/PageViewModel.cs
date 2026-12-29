using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.Core.Presets;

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

/// <summary>Systèmes dont les images montrent une page.</summary>
[Flags]
public enum PageSystems
{
    Windows = 1,

    Linux = 2,

    All = Windows | Linux,
}

/// <summary>
/// Base des pages. Chaque page concrète est découverte automatiquement (réflexion) ; sa vue WPF est trouvée par convention :
/// <c>Ntlike.App.ViewModels.Pages.XxxViewModel</c> → <c>Ntlike.Gui.Views.XxxView</c>.
/// </summary>
public abstract partial class PageViewModel : ObservableObject
{
    private readonly List<Action> _reloads = [];
    private bool _isShown;

    protected PageViewModel(ProjectSession session)
    {
        Session = session;
    }

    public ProjectSession Session { get; }

    /// <summary>Titre (barre latérale et en-tête).</summary>
    public abstract string Title { get; }

    /// <summary>Glyphe Segoe Fluent Icons / MDL2 Assets (ex. <c>"\uE7F8"</c>).</summary>
    public abstract string Glyph { get; }

    public abstract NavGroup Group { get; }

    /// <summary>Ordre dans le groupe.</summary>
    public virtual int Order => 100;

    /// <summary>Images pour lesquelles la page est montrée.</summary>
    public virtual PageSystems Systems => PageSystems.Windows;

    /// <summary>Vrai si la page sert aux images de ce système.</summary>
    public bool IsFor(PresetSystem system) => Systems.HasFlag(system == PresetSystem.Linux ? PageSystems.Linux : PageSystems.Windows);

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private string? _statusMessage;

    /// <summary>Vrai tant que la fenêtre montre la page ; elle relit d'abord un preset remplacé pendant qu'elle était cachée.</summary>
    internal bool IsShown
    {
        get => _isShown;
        set
        {
            _isShown = value;
            if (value)
            {
                ReloadNow();
            }
        }
    }

    /// <summary>
    /// Relit la page quand le preset est remplacé. Pour une annulation, une page cachée attend que la fenêtre n'ait rien d'autre à
    /// faire, ou qu'on la montre : les relire toutes d'un coup la figerait.
    /// </summary>
    protected void ReloadWithPreset(Action reload)
    {
        ArgumentNullException.ThrowIfNull(reload);
        Session.PresetReplaced += (_, e) =>
        {
            if (e.Later is not { } later || IsShown)
            {
                _reloads.Remove(reload);
                reload();
            }
            else if (!_reloads.Contains(reload))
            {
                _reloads.Add(reload);
                later(ReloadNow);
            }
        };
    }

    private void ReloadNow()
    {
        if (_reloads.Count > 0)
        {
            List<Action> reloads = [.. _reloads];
            _reloads.Clear();
            Session.Reload(() => reloads.ForEach(r => r()));
        }
    }

    /// <summary>Appelé quand la page devient visible.</summary>
    public virtual Task OnActivatedAsync() => Task.CompletedTask;

    /// <summary>Montre un élément d'une liste de la page : onglet, filtres retirés, recherche.</summary>
    /// <param name="path">Liste du preset où l'élément s'écrit : <c>components.removeAppx</c>.</param>
    /// <param name="text">Nom de l'élément.</param>
    /// <returns>Faux si la page n'a pas de liste pour lui.</returns>
    public virtual bool ShowItem(string path, string text) => false;

    /// <summary>Appelé quand la page est quittée.</summary>
    public virtual void OnDeactivated()
    {
    }
}
