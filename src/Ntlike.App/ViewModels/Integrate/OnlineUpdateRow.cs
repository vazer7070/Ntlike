using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Source;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Updates;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Mise à jour proposée pour la source, ou résultat d'une recherche.</summary>
public sealed partial class OnlineUpdateRow : ObservableObject
{
    private DownloadItem? _download;

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>La mise à jour, ou le dossier du pilote, est dans le preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isInPreset;

    internal OnlineUpdateRow(UpdateAdvice advice)
        : this(advice.Kind, advice.Update, advice.Title)
    {
        Advice = advice;
    }

    internal OnlineUpdateRow(CatalogUpdate update)
        : this(UpdateTitle.Parse(update.Title, update.Products).Kind ?? UpdateKind.Other, update, UpdateTitle.Parse(update.Title, update.Products))
    {
    }

    private OnlineUpdateRow(UpdateKind kind, CatalogUpdate? update, UpdateTitle? title)
    {
        Kind = kind;
        Update = update;
        Title = title;
        Name = update is { IsDriver: true } ? update.Title : title?.Short ?? IntegrationText.Capitalize(UpdateClassifier.KindLabel(kind));
    }

    /// <summary>Conseil d'origine ; null pour un résultat de recherche.</summary>
    internal UpdateAdvice? Advice { get; }

    internal CatalogUpdate? Update { get; }

    internal UpdateTitle? Title { get; }

    public UpdateKind Kind { get; }

    /// <summary>Titre court.</summary>
    public string Name { get; }

    /// <summary>Titre d'origine, puis classification (infobulle).</summary>
    public string? FullTitle => Update is null ? null
        : Update.Title + (Update.Classification.Length > 0 ? "\n" + Update.Classification : string.Empty);

    public string? KbText => Title?.Kb is { } kb ? $"KB{kb}" : Update is { IsDriver: true } ? Update.Version : null;

    public string? ArchitectureText => Title is null or { Architecture: ImageArchitecture.Unknown } ? null : SourceDiagnostics.ArchitectureText(Title.Architecture);

    public string? DateText => Update?.Date?.ToString("d", CultureInfo.GetCultureInfo("fr-FR"));

    public string? SizeText => Update?.Size is { } size ? DownloadText.Size(size) : null;

    /// <summary>Il y a quelque chose à télécharger.</summary>
    public bool CanCheck => Update is not null;

    public string StateText =>
        _download is { State: not DownloadItemState.Done } download ? download is { State: DownloadItemState.Downloading, Percent: not null } ? download.PercentText : download.StateText
        : IsInPreset ? "Dans le preset"
        : Advice?.State switch
        {
            UpdateAdviceState.Missing when Advice?.NeedsVerification == true => "Présence à vérifier",
            UpdateAdviceState.Missing => "À ajouter",
            UpdateAdviceState.Included => "Déjà dans l'image",
            UpdateAdviceState.NotFound => "Aucune",
            UpdateAdviceState.Failed => "Échec",
            _ => string.Empty,
        };

    /// <summary>Raison d'une recherche impossible.</summary>
    public string? StateDetails => Advice?.Error?.Message;

    /// <summary>Suit un téléchargement de la file ; null quand il en est sorti.</summary>
    internal void Follow(DownloadItem? download)
    {
        if (_download == download)
        {
            return;
        }

        if (_download is not null)
        {
            _download.PropertyChanged -= OnDownloadChanged;
        }

        _download = download;
        if (download is not null)
        {
            download.PropertyChanged += OnDownloadChanged;
        }

        OnPropertyChanged(nameof(StateText));
    }

    private void OnDownloadChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(nameof(StateText));
}

/// <summary>Case d'un type de mise à jour de <c>updates.online.kinds</c>.</summary>
public sealed class OnlineKindOption(UpdateKind kind, string label, Func<OnlineUpdateOptions> read, Action<Action<OnlineUpdateOptions>> edit) : ObservableObject
{
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => read().Kinds.Contains(kind);
        set
        {
            if (IsChecked == value)
            {
                return;
            }

            edit(options =>
            {
                if (value)
                {
                    // Dans l'ordre habituel ; un type écrit à la main reste à sa place.
                    var index = options.Kinds.FindIndex(k => Rank(k) > Rank(kind));
                    options.Kinds.Insert(index < 0 ? options.Kinds.Count : index, kind);
                }
                else
                {
                    options.Kinds.RemoveAll(k => k == kind);
                }
            });
            OnPropertyChanged();
        }
    }

    private static int Rank(UpdateKind kind) => UpdateAdvisor.SearchableKinds.TakeWhile(k => k != kind).Count();

    internal void Reload() => OnPropertyChanged(nameof(IsChecked));
}
