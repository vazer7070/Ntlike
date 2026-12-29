using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ntlike.App.ViewModels.Conversion;
using Ntlike.Core.Conversion;

namespace Ntlike.App.Services.Conversion;

/// <summary>Lecture d'une image Windows, remplaçable dans les tests : <see cref="ConversionSourceReader.Read"/>.</summary>
public delegate ConversionSource ConversionSourceRead(string path);

/// <summary>Changement déjà fait à l'ouverture de la fenêtre.</summary>
public enum EditionChange
{
    None,

    /// <summary>L'édition est choisie, prête à être renommée.</summary>
    Rename,

    /// <summary>L'édition a une copie.</summary>
    Duplicate,

    /// <summary>L'édition est décochée.</summary>
    Delete,
}

/// <summary>Ce que montre la fenêtre à son ouverture.</summary>
/// <param name="Sources">Images à lire ; aucune = à choisir.</param>
public sealed record ConversionStart(params IReadOnlyList<string> Sources)
{
    /// <summary>Édition concernée ; seule cochée si <see cref="Change"/> est <see cref="EditionChange.None"/>.</summary>
    public int? Edition { get; init; }

    /// <summary>Change l'image elle-même au lieu d'en faire une autre, si elle peut être écrite.</summary>
    public EditionChange Change { get; init; }
}

/// <summary>Une conversion a remplacé une image.</summary>
/// <param name="Path">Fichier ou dossier remplacé.</param>
/// <param name="Numbers">Nouveau numéro de chaque ancienne édition ; une édition absente a été supprimée.</param>
public sealed record ImageReplacedMessage(string Path, IReadOnlyDictionary<int, int> Numbers);

/// <summary>Fenêtre « Convertir », ouverte par la page « Source ».</summary>
public interface IConversionDialog
{
    /// <summary>Affiche la fenêtre et attend sa fermeture ; une conversion en cours continue après elle.</summary>
    void Show(ConversionStart start);
}

/// <summary>Aucune fenêtre (hôte sans interface).</summary>
public sealed class NoConversionDialog : IConversionDialog
{
    public void Show(ConversionStart start)
    {
    }
}

/// <summary>Services des conversions et de la liste des constructions ; l'interface WPF fournit <see cref="IConversionDialog"/>.</summary>
[AppServiceModule]
public static class ConversionServices
{
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IConversionDialog, NoConversionDialog>();
        services.TryAddTransient<ConversionViewModel>();
        services.TryAddSingleton(_ => new BuildQueue());
        services.TryAddSingleton<BuildQueueService>();
        services.TryAddSingleton<BuildQueueViewModel>();
    }
}
