using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Pack proposé dans la liste.</summary>
public sealed partial class DriverPackRow : ObservableObject
{
    private readonly DriverPackFit _fit;
    private DownloadItem? _download;

    [ObservableProperty]
    private bool _isChecked;

    /// <summary>Le pack est demandé par le preset.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isInPreset;

    /// <summary>Ses pilotes sont dans l'espace de travail.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private bool _isStored;

    internal DriverPackRow(DriverPack pack, DriverPackFit fit = DriverPackFit.Exact)
    {
        Pack = pack;
        _fit = fit;
    }

    public DriverPack Pack { get; }

    /// <summary>Le pack est fait pour le système voulu, et non pour une autre version.</summary>
    internal bool IsExact => _fit == DriverPackFit.Exact;

    public string Manufacturer => Pack.Manufacturer;

    public string Model => Pack.Model.Length == 0 ? "Tous les modèles" : Pack.Model;

    public string? SystemText => Pack.Os?.Text;

    public string? Version => Pack.Version;

    public string? DateText => Pack.Date?.ToString("dd/MM/yyyy", FrenchFormat.Culture);

    public string? SizeText => Pack.Size is { } size ? FrenchFormat.Size(size) : null;

    public string StateText =>
        _download is { State: not DownloadItemState.Done } download ? download is { State: DownloadItemState.Downloading, Percent: not null } ? download.PercentText : download.StateText
        : IsInPreset ? "Dans le preset"
        : IsStored ? "Téléchargé"
        : _fit == DriverPackFit.Closest ? "Version la plus proche"
        : string.Empty;

    /// <summary>Nom complet, identifiants et adresse (infobulle).</summary>
    public string Details => string.Join("\n", new[] { Pack.FullName, string.Join(", ", Pack.Identifiers), Pack.Address }.Where(t => t.Length > 0));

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

/// <summary>Système dont la liste montre les packs.</summary>
/// <param name="Label">Libellé.</param>
/// <param name="Os">Système voulu : un seul pack par modèle, le plus proche ; null = tous les packs.</param>
/// <param name="IsImage">Système de l'édition choisie : le preset n'a pas à le préciser.</param>
public sealed record DriverPackSystem(string Label, DriverPackOs? Os, bool IsImage = false)
{
    public override string ToString() => Label;
}
