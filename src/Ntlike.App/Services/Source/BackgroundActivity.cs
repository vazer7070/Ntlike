using System.ComponentModel;

namespace Ntlike.App.Services.Source;

/// <summary>
/// Activité longue qui continue quand on change de page (un téléchargement, par exemple), montrée dans la barre d'état de la
/// fenêtre principale tant qu'elle est active. Chaque implémentation enregistrée dans le conteneur y a sa place.
/// </summary>
/// <remarks>Les changements sont annoncés par <see cref="INotifyPropertyChanged"/>, depuis n'importe quel fil.</remarks>
public interface IBackgroundActivity : INotifyPropertyChanged
{
    bool IsActive { get; }

    /// <summary>Ce qui avance, en quelques mots (ex. « Windows 11 24H2 »).</summary>
    string? Text { get; }

    /// <summary>Avancement de 0 à 100, ou null s'il est inconnu.</summary>
    double? Percent { get; }

    /// <summary>Nom court du type de la page qui montre l'activité (ex. <c>DownloadViewModel</c>), ouverte d'un clic.</summary>
    string PageTypeName { get; }

    /// <summary>Retrouve ce qu'une session précédente a laissé inachevé ; appelée à l'ouverture de la fenêtre principale.</summary>
    Task RestoreAsync() => Task.CompletedTask;
}
