using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>Pack demandé par le preset (<c>drivers.packs</c>) ; chaque champ écrit dans le preset.</summary>
public sealed class DriverPackItem : ObservableObject
{
    private readonly Action _changed;

    internal DriverPackItem(DriverPackReference model, Action changed)
    {
        Model = model;
        _changed = changed;
        Targets = new ImageTargetsViewModel(() => model.Targets, value => model.Targets = value, Changed);
    }

    internal DriverPackReference Model { get; }

    public ImageTargetsViewModel Targets { get; }

    /// <summary>Remarques sur l'élément.</summary>
    public IssueListViewModel Issues { get; } = new();

    /// <summary>« Dell Latitude 5450 ».</summary>
    public string Name => DriverPackResolver.FromAddress(Model)?.Name
        ?? (DriverPack.NameOf(Manufacturer, ModelName.Length > 0 ? ModelName : Identifiers) is { Length: > 0 } name ? name : "(sans modèle)");

    /// <summary>Système du pack.</summary>
    public string SystemText => string.IsNullOrWhiteSpace(Model.OsVersion) ? "Celui de l'image" : DriverPackOs.Parse(Model.OsVersion)?.Text ?? Model.OsVersion;

    public bool Enabled
    {
        get => Model.Enabled;
        set => Write(Model.Enabled, value, v => Model.Enabled = v, nameof(Enabled));
    }

    public string Manufacturer
    {
        get => Model.Manufacturer ?? string.Empty;
        set => Write(Model.Manufacturer, Optional(value), v => Model.Manufacturer = v, nameof(Manufacturer));
    }

    public string ModelName
    {
        get => Model.Model;
        set => Write(Model.Model, value ?? string.Empty, v => Model.Model = v, nameof(ModelName));
    }

    /// <summary>Identifiants séparés par des virgules.</summary>
    public string Identifiers
    {
        get => string.Join(", ", Model.Identifiers);
        set
        {
            var identifiers = (value ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (!identifiers.SequenceEqual(Model.Identifiers))
            {
                Model.Identifiers = identifiers;
                Changed();
            }
        }
    }

    /// <summary>Vide : celui de l'image.</summary>
    public string OsVersion
    {
        get => Model.OsVersion ?? string.Empty;
        set => Write(Model.OsVersion, Optional(value), v => Model.OsVersion = v, nameof(OsVersion));
    }

    public string Address
    {
        get => Model.Address ?? string.Empty;
        set => Write(Model.Address, Optional(value), v => Model.Address = v, nameof(Address));
    }

    public string Sha256
    {
        get => Model.Sha256 ?? string.Empty;
        set => Write(Model.Sha256, Optional(value), v => Model.Sha256 = v, nameof(Sha256));
    }

    /// <summary>Cherche un pack plus récent à chaque construction.</summary>
    public bool Latest
    {
        get => Model.Latest;
        set => Write(Model.Latest, value, v => Model.Latest = v, nameof(Latest));
    }

    /// <summary>Seuls les pilotes utiles au matériel importé sont ajoutés.</summary>
    public bool OnlyForHardware
    {
        get => Model.OnlyForHardware;
        set => Write(Model.OnlyForHardware, value, v => Model.OnlyForHardware = v, nameof(OnlyForHardware));
    }

    public bool NeedsAttention => AttentionSeverity >= IssueSeverity.Warning;

    public IssueSeverity? AttentionSeverity => Issues.Highest;

    public string? AttentionGlyph => AttentionSeverity is { } severity ? IssueLine.GlyphFor(severity) : null;

    public string? AttentionText => Issues.Text;

    internal void SetIssues(IEnumerable<IssueLine> issues)
    {
        Issues.Set(issues);
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(AttentionSeverity));
        OnPropertyChanged(nameof(AttentionGlyph));
        OnPropertyChanged(nameof(AttentionText));
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private void Write<T>(T current, T value, Action<T> write, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnPropertyChanged(property);
            Changed();
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(SystemText));
        _changed();
    }
}
