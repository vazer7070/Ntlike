using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Bandeau d'état de l'image montée pour les pages qui lisent le contenu de l'image (applications, capacités, pilotes...) :
/// édition montée, ou invitation à monter une édition sur la page « Source ».
/// </summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Shared.ImageStatusView</c>.</remarks>
public sealed partial class ImageStatusViewModel : ObservableObject
{
    /// <summary>Nom du type de la page de choix de la source (cible du bouton).</summary>
    public const string SourcePageTypeName = "SourceViewModel";

    private readonly IMessenger _messenger;

    public ImageStatusViewModel(ProjectSession session, IMessenger messenger)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _messenger = messenger ?? throw new ArgumentNullException(nameof(messenger));
        Session.PropertyChanged += OnSessionPropertyChanged;
    }

    public ProjectSession Session { get; }

    /// <summary>Texte affiché quand aucune édition n'est montée (propre à la page).</summary>
    public string NotMountedText { get; init; } =
        "Aucune édition montée : montez une édition sur la page « Source » pour lister le contenu réel de l'image. " +
        "Les sélections et motifs saisis ici sont enregistrés dans le preset et s'appliqueront quand même.";

    public bool IsMounted => Session.IsMounted;

    /// <summary>Description de l'édition montée, ou <see cref="NotMountedText"/>.</summary>
    public string Description
    {
        get
        {
            if (Session.Mounted is not { } mounted)
            {
                return NotMountedText;
            }

            var name = mounted.Info?.Name is { Length: > 0 } n ? n : $"index {mounted.Index}";
            var build = mounted.Info?.Build is { } b ? $", build {b}" : string.Empty;
            var mode = mounted.ReadOnly ? " — lecture seule" : string.Empty;
            return $"Édition montée : {name}{build} ({mounted.MountDirectory}){mode}";
        }
    }

    [RelayCommand]
    private void GoToSource() => _messenger.Send(new NavigateToPageNamedRequest(SourcePageTypeName));

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.Mounted) or nameof(ProjectSession.IsMounted))
        {
            OnPropertyChanged(nameof(IsMounted));
            OnPropertyChanged(nameof(Description));
        }
    }
}
