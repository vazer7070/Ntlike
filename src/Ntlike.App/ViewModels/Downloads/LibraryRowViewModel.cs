using System.Globalization;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads;

namespace Ntlike.App.ViewModels.Downloads;

/// <summary>Image présente dans le dossier, telle qu'affichée.</summary>
public sealed class LibraryRowViewModel
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public LibraryRowViewModel(LibraryItem item)
    {
        Item = item ?? throw new ArgumentNullException(nameof(item));
        var isMedia = item.State == LibraryState.Ready && Directory.Exists(item.Path);
        CanCreateIso = isMedia;
        Details = string.Join(" · ", new[]
        {
            DownloadLabels.Details(item.Entry) ?? (isMedia ? "Dossier de support" : null),
            DownloadText.Size(item.Size),
            item.Date.ToLocalTime().ToString("d", French),
        }.Where(t => t is not null));
    }

    public LibraryItem Item { get; }

    public string Title => Item.Title;

    /// <summary>Éditions, langue, architecture, build, taille et date.</summary>
    public string Details { get; }

    public string Path => Item.Path;

    public bool IsReady => Item.State == LibraryState.Ready;

    /// <summary>Fichier <c>.esd</c> reçu, support pas encore préparé.</summary>
    public bool NeedsPreparation => Item.State == LibraryState.ToPrepare;

    public string StateText => NeedsPreparation ? "À préparer" : "Prête";

    /// <summary>L'image est un dossier de support : elle peut devenir une ISO.</summary>
    public bool CanCreateIso { get; }

    /// <summary>Dossier de support ou ISO de Windows : l'image peut être mise sur une clé USB.</summary>
    public bool CanCreateUsbKey => IsReady && Item.Entry?.Linux is null && (CanCreateIso || Path.EndsWith(".iso", StringComparison.OrdinalIgnoreCase));
}
