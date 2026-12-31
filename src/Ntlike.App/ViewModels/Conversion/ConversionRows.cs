using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Source;
using Ntlike.Core.Conversion;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Conversion;

/// <summary>Image de la liste des sources.</summary>
public sealed class ConversionSourceRow
{
    public ConversionSourceRow(ConversionSource source)
    {
        Windows = source;
        Path = source.Path;
        Name = source.Name;
        Details = $"{KindOf(source)} — {SizeText.Format(source.ImageBytes)}";
    }

    public ConversionSourceRow(string path, LinuxImageInfo image)
    {
        Linux = image;
        Path = path;
        Name = WinPath.GetFileName(path) is { Length: > 0 } name ? name : path;
        Details = image.Name ?? image.Label ?? "Linux";
    }

    public ConversionSource? Windows { get; }

    public LinuxImageInfo? Linux { get; }

    public string Path { get; }

    public string Name { get; }

    /// <summary>« ISO — 5,2 Go », ou nom du système Linux.</summary>
    public string Details { get; }

    public override string ToString() => Name;

    private static string KindOf(ConversionSource source) => source.Kind switch
    {
        ConversionSourceKind.Iso => "ISO",
        ConversionSourceKind.MediaFolder => "Dossier",
        ConversionSourceKind.VirtualDisk => "Disque virtuel",
        _ => source.Format switch
        {
            Core.Dism.InstallImageFormat.Esd => "ESD",
            Core.Dism.InstallImageFormat.Swm => "SWM",
            _ => "WIM",
        },
    };
}

/// <summary>Édition du résultat : gardée ou non, avec les textes qu'elle aura.</summary>
public sealed partial class ConversionEditionRow : ObservableObject
{
    private readonly ConversionImage? _image;
    private readonly Texts _original;

    /// <param name="source">Image dont vient l'édition.</param>
    /// <param name="image">Édition lue.</param>
    public ConversionEditionRow(ConversionSourceRow source, ConversionImage image)
        : this(source, image.Info.Index, new Texts(
            image.Info.Name is { Length: > 0 } name ? name : WinPath.GetFileNameWithoutExtension(source.Path),
            image.Info.Description ?? string.Empty,
            image.DisplayName ?? string.Empty,
            image.DisplayDescription ?? string.Empty,
            image.Flags ?? string.Empty))
    {
        _image = image;
        Version = image.Info switch
        {
            { Build: { } build, ServicePackBuild: { } revision } => string.Create(CultureInfo.InvariantCulture, $"{build}.{revision}"),
            { Build: { } build } => build.ToString(CultureInfo.InvariantCulture),
            _ => image.Info.Version ?? Unknown,
        };
        Architecture = image.Info.Architecture == ImageArchitecture.Unknown ? Unknown : SourceDiagnostics.ArchitectureText(image.Info.Architecture);
        Languages = image.Info.Languages.Count > 0 ? string.Join(", ", image.Info.Languages) : image.Info.DefaultLanguage ?? Unknown;
        Size = image.Info.SizeBytes > 0 ? SizeText.Format(image.Info.SizeBytes) : Unknown;
    }

    /// <summary>Système d'une image Linux : seulement à garder ou non.</summary>
    public ConversionEditionRow(ConversionSourceRow source, LinuxVariant variant, int number)
        : this(source, number, new Texts(variant.Name ?? variant.Id, string.Empty, string.Empty, string.Empty, string.Empty)) => Variant = variant.Id;

    private ConversionEditionRow(ConversionSourceRow source, int index, Texts original)
    {
        Source = source;
        Index = index;
        _original = original;
        (_name, _description, _displayName, _displayDescription, _flags) = original;
        Version = Architecture = Languages = Size = Unknown;
    }

    private const string Unknown = "—";

    public ConversionSourceRow Source { get; }

    /// <summary>Numéro dans la source.</summary>
    public int Index { get; }

    /// <summary>Identifiant d'une variante Linux.</summary>
    public string? Variant { get; }

    public string Version { get; }

    public string Architecture { get; }

    public string Languages { get; }

    public string Size { get; }

    /// <summary>Numéro dans le résultat ; vide si elle n'est pas gardée.</summary>
    [ObservableProperty]
    private string _number = string.Empty;

    [ObservableProperty]
    private bool _isChecked = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownName))]
    private string _name;

    [ObservableProperty]
    private string _description;

    /// <summary>Nom montré par le programme d'installation ; il suit <see cref="Name"/> tant qu'il n'a pas été changé à part.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownName))]
    private string _displayName;

    /// <summary>Description montrée par le programme d'installation ; elle suit <see cref="Description"/> tant qu'elle lui est égale.</summary>
    [ObservableProperty]
    private string _displayDescription;

    /// <summary>Identifiant d'édition.</summary>
    [ObservableProperty]
    private string _flags;

    public bool CanDuplicate => _image is not null;

    /// <summary>Nom de l'édition dans la liste : celui que DISM montre.</summary>
    public string ShownName => string.IsNullOrWhiteSpace(DisplayName) ? Name : DisplayName;

    /// <summary>Copie de l'édition, ses deux noms suivis de <paramref name="suffix"/>.</summary>
    public ConversionEditionRow Duplicate(string suffix) => new(Source, _image ?? throw new InvalidOperationException("Une variante Linux ne se copie pas."))
    {
        Description = Description,
        DisplayDescription = DisplayDescription,
        Flags = Flags,
        Name = Name + suffix,
        DisplayName = ShownName + suffix,
    };

    /// <summary>Édition demandée ; seuls les textes changés sont écrits.</summary>
    /// <param name="source">Rang de la source.</param>
    public ConversionEdition ToEdition(int source)
    {
        var name = Name.Trim() is { Length: > 0 } text && text != _original.Name ? text : null;
        return new ConversionEdition(source, Index)
        {
            Name = name,
            Description = Changed(Description, _original.Description),
            DisplayName = name is null ? Changed(DisplayName, _original.DisplayName) : DisplayName.Trim(),
            DisplayDescription = Description.Trim() == _original.Description ? Changed(DisplayDescription, _original.DisplayDescription) : DisplayDescription.Trim(),
            Flags = Changed(Flags, _original.Flags),
        };

        static string? Changed(string value, string original) => value.Trim() == original ? null : value.Trim();
    }

    partial void OnNameChanged(string? oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(DisplayName) || DisplayName == oldValue || (oldValue == _original.Name && DisplayName == _original.DisplayName))
        {
            DisplayName = newValue == _original.Name && _original.DisplayName.Length > 0 ? _original.DisplayName : newValue;
        }
    }

    partial void OnDescriptionChanged(string? oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(DisplayDescription) || DisplayDescription == oldValue)
        {
            DisplayDescription = newValue;
        }
    }

    private sealed record Texts(string Name, string Description, string DisplayName, string DisplayDescription, string Flags);
}
