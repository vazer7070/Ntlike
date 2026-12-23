using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Images.Disks;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Linux.Source;

/// <summary>Renseignement sur l'image.</summary>
public sealed record LinuxImageFact(string Label, string Value);

/// <summary>Variante ou langue à cocher.</summary>
public sealed class LinuxChoiceRow(string id, string name, string? description, string size, bool isInImage, bool isChecked, Action<LinuxChoiceRow, bool> setChecked) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Id { get; } = id;

    public string Name { get; } = name;

    public string? Description { get; } = description;

    public string Size { get; } = size;

    /// <summary>Faux pour un choix du preset que cette image n'a pas.</summary>
    public bool IsInImage { get; } = isInImage;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (value != _isChecked)
            {
                setChecked(this, value);
            }
        }
    }

    /// <summary>Met la case à jour depuis le preset.</summary>
    internal void Sync(bool value)
    {
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }
}

/// <summary>Partie Linux de la page « Source » : ce qu'est l'image, et les systèmes à modifier et à garder (<c>linux.image</c>).</summary>
public sealed class LinuxImageChoicesViewModel : ObservableObject
{
    private const string OtherLanguages = "no-languages";

    private readonly ProjectSession _session;
    private readonly LinuxContents _contents;

    public LinuxImageChoicesViewModel(ProjectSession session, LinuxContents contents, LinuxTargetPickerViewModel targets)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _contents = contents;
        Targets = targets;
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionChanged;
        Reload();
    }

    /// <summary>Vrai avec le preset d'une image Linux.</summary>
    public bool IsLinux => _session.Preset.System == PresetSystem.Linux;

    /// <summary>Vrai s'il y a quelque chose à choisir : une image d'un seul système n'a rien à montrer.</summary>
    public bool HasChoices => IsLinux && (Image is not { } image || image.Variants.Count > 0 || LinuxTargets.HasLive(image) || Options.Variants.Count > 0 || Options.Languages.Count > 0 || Options.RemoveOthers || Options.ModifyLive);

    /// <summary>Vrai sans image : les variantes et les langues se saisissent.</summary>
    public bool IsFree => IsLinux && Image is null;

    /// <summary>Faux si tout ce que l'image contient est déjà modifié.</summary>
    public bool CanRemoveOthers => Options.RemoveOthers || Image is not { } image || image.Variants.Count > 1 || Languages.Count > 1;

    /// <summary>Faux si la session live est le système installé.</summary>
    public bool CanModifyLive => Options.ModifyLive || Image is not { } image || LinuxTargets.HasLive(image);

    public LinuxTargetPickerViewModel Targets { get; }

    public ObservableCollection<LinuxImageFact> Facts { get; } = [];

    public ObservableCollection<LinuxChoiceRow> Variants { get; } = [];

    public ObservableCollection<LinuxChoiceRow> Languages { get; } = [];

    /// <summary>« ISO — 2,7 Go ».</summary>
    public string KindText { get; private set; } = string.Empty;

    public string VariantsText
    {
        get => string.Join(", ", Options.Variants);
        set => Change(() => Fill(Options.Variants, value));
    }

    public string LanguagesText
    {
        get => string.Join(", ", Options.Languages);
        set => Change(() => Fill(Options.Languages, value));
    }

    public bool RemoveOthers
    {
        get => Options.RemoveOthers;
        set => Change(() => Options.RemoveOthers = value);
    }

    /// <summary>« Retirer les autres », avec la place gagnée dans l'image.</summary>
    public string RemoveOthersText
    {
        get
        {
            if (Image is not { } image)
            {
                return "Retirer les autres";
            }

            var options = new LinuxImageOptions { Variants = Options.Variants, Languages = Options.Languages, RemoveOthers = true };
            var bytes = LinuxTargets.Removed(image, options).Sum(l => l.Size);
            return bytes > 0 ? $"Retirer les autres ({SizeText.Format(bytes)})" : "Retirer les autres";
        }
    }

    public bool ModifyLive
    {
        get => Options.ModifyLive;
        set => Change(() => Options.ModifyLive = value);
    }

    private LinuxImageOptions Options => _session.Preset.Linux.Image;

    private LinuxImageInfo? Image => _session.LinuxImage;

    /// <summary>Remplit la page d'après le preset et l'image.</summary>
    public void Reload()
    {
        KindText = Image is null ? string.Empty : DescribeFile(Image, _session.SourcePath);
        Facts.Clear();
        Variants.Clear();
        Languages.Clear();
        if (Image is { } image)
        {
            foreach (var fact in Describe(image))
            {
                Facts.Add(fact);
            }

            foreach (var variant in image.Variants)
            {
                Variants.Add(new LinuxChoiceRow(variant.Id, variant.Name ?? variant.Id, variant.Description, variant.Size is { } size ? SizeText.Format(size) : "—", true, true, SetVariant));
            }

            foreach (var name in Options.Variants.Where(n => !IsNone(n) && !image.Variants.Any(v => LinuxTargets.IsNamed(v, n))))
            {
                Variants.Add(new LinuxChoiceRow(name, name, "Absente de l'image", "—", false, true, SetVariant));
            }

            foreach (var languages in image.Variants.SelectMany(v => v.Languages).GroupBy(l => l.Key, StringComparer.OrdinalIgnoreCase).OrderBy(l => Same(l.Key, OtherLanguages)).ThenBy(l => LanguageName(l.Key), StringComparer.Create(FrenchFormat.Culture, ignoreCase: true)))
            {
                var layers = languages.Select(l => l.Value).ToHashSet(StringComparer.Ordinal);
                Languages.Add(new LinuxChoiceRow(languages.Key, LanguageName(languages.Key), languages.Key, SizeText.Format(image.Layers.Where(l => layers.Contains(l.Name)).Sum(l => l.Size)), true, true, SetLanguage));
            }

            foreach (var name in Options.Languages.Where(n => !Languages.Any(l => Same(l.Id, n))).ToList())
            {
                Languages.Add(new LinuxChoiceRow(name, LanguageName(name), "Absente de l'image", "—", false, true, SetLanguage));
            }
        }

        Refresh();
    }

    /// <summary>Renseignements montrés sous le nom du fichier.</summary>
    internal static IEnumerable<LinuxImageFact> Describe(LinuxImageInfo image)
    {
        if (image.Name is { Length: > 0 } name)
        {
            yield return new LinuxImageFact("Système", image.Codename is { Length: > 0 } codename && !name.Contains(codename, StringComparison.OrdinalIgnoreCase) ? $"{name} ({codename})" : name);
        }

        if (image.Architecture is { Length: > 0 } architecture)
        {
            yield return new LinuxImageFact("Architecture", architecture);
        }

        if (InstallerText(image.Installer) is { } installer)
        {
            yield return new LinuxImageFact("Installeur", installer);
        }

        if (image.Date is { Length: 8 } date && DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            yield return new LinuxImageFact("Date", day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
        }

        if (image.Label is { Length: > 0 } label && label != image.Name)
        {
            yield return new LinuxImageFact("Volume", label);
        }

        if (image.Disk is { } disk)
        {
            yield return new LinuxImageFact("Disque", $"{SizeText.Format(disk.Size)}, {(disk.Partitions.Count switch { 0 => "sans partition", 1 => "1 partition", var n => $"{n} partitions" })}");
        }
    }

    internal static string? InstallerText(LinuxInstaller installer) => installer switch
    {
        LinuxInstaller.Subiquity => "Subiquity (autoinstall)",
        LinuxInstaller.DesktopProvision => "Ubuntu Desktop (autoinstall)",
        LinuxInstaller.Ubiquity => "Ubiquity (preseed)",
        LinuxInstaller.Calamares => "Calamares",
        LinuxInstaller.DebianInstaller => "Installeur Debian (preseed)",
        LinuxInstaller.Anaconda => "Anaconda (kickstart)",
        LinuxInstaller.Yast => "YaST (AutoYaST)",
        LinuxInstaller.Agama => "Agama",
        LinuxInstaller.Archinstall => "archinstall",
        _ => null,
    };

    private static string DescribeFile(LinuxImageInfo image, string? path)
    {
        var kind = image switch
        {
            { Disk: { } disk } => disk.Format switch { DiskFormat.Raw => "Disque", var format => $"Disque {format.ToString().ToUpperInvariant()}" },
            { Kind: LinuxImageKind.RootFileSystem, Edition: "wsl" } => "Distribution WSL",
            { Kind: LinuxImageKind.RootFileSystem, Layers: [{ Format: LinuxLayerFormat.Archive }] } => "Archive",
            { Kind: LinuxImageKind.RootFileSystem, Layers: [{ Format: LinuxLayerFormat.SquashFs }] } => "SquashFS",
            { Kind: LinuxImageKind.RootFileSystem, Layers: [{ Format: LinuxLayerFormat.Erofs }] } => "EROFS",
            { Kind: LinuxImageKind.RootFileSystem, Layers: [{ Format: LinuxLayerFormat.Directory }] } => "Dossier",
            _ => "ISO",
        };
        try
        {
            var file = path is { Length: > 0 } ? new FileInfo(path) : null;
            return file is { Exists: true } ? $"{kind} — {SizeText.Format(file.Length)}" : path is { Length: > 0 } && Directory.Exists(path) ? "Dossier" : kind;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return kind;
        }
    }

    private static string LanguageName(string code)
    {
        // Langues des images officielles : le nom donné par .NET suit la langue de Windows, pas celle de NTLike.
        var known = code.ToLowerInvariant() switch
        {
            OtherLanguages => "Autres langues",
            "de" => "Allemand",
            "en" => "Anglais",
            "es" => "Espagnol",
            "fr" => "Français",
            "it" => "Italien",
            "pt" => "Portugais",
            "ru" => "Russe",
            "zh" => "Chinois",
            _ => null,
        };
        if (known is not null)
        {
            return known;
        }

        try
        {
            var name = CultureInfo.GetCultureInfo(code.Replace('_', '-'), predefinedOnly: true).DisplayName;
            return name.Length > 0 ? char.ToUpper(name[0], FrenchFormat.Culture) + name[1..] : code;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsNone(string name) => Same(name, LinuxTargets.None);

    private static void Fill(List<string> list, string text)
    {
        list.Clear();
        list.AddRange(text.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Le preset garde une liste vide tant que toutes les variantes sont cochées, et <c>none</c> si aucune ne l'est.</summary>
    private void SetVariant(LinuxChoiceRow row, bool value) => Change(() =>
    {
        var chosen = Chosen(Variants, row, value);
        Set(Options.Variants, chosen.Count == 0 ? [LinuxTargets.None] : chosen.Count == Variants.Count(v => v.IsInImage) && chosen.TrueForAll(c => c.IsInImage) ? [] : chosen.Select(c => c.Id));
    }, row);

    /// <summary>Sans langue choisie, l'image les garde toutes : la dernière case ne se décoche pas.</summary>
    private void SetLanguage(LinuxChoiceRow row, bool value) => Change(() =>
    {
        var chosen = Chosen(Languages, row, value);
        if (chosen.Count > 0 || !row.IsInImage)
        {
            Set(Options.Languages, chosen.Count == Languages.Count(l => l.IsInImage) && chosen.TrueForAll(c => c.IsInImage) ? [] : chosen.Select(c => c.Id));
        }
    }, row);

    private static List<LinuxChoiceRow> Chosen(IEnumerable<LinuxChoiceRow> rows, LinuxChoiceRow row, bool value) => rows.Where(r => r == row ? value : r.IsChecked).ToList();

    private static void Set(List<string> list, IEnumerable<string> values)
    {
        var items = values.ToList();
        list.Clear();
        list.AddRange(items);
    }

    private void Change(Action change, LinuxChoiceRow? row = null)
    {
        change();
        _session.MarkDirty();
        if (row is { IsInImage: false })
        {
            // Un choix absent de l'image disparaît une fois décoché.
            Reload();
        }

        Refresh();
        _contents.Refresh();
    }

    /// <summary>Met les cases et les textes à jour d'après le preset, sans refaire les listes.</summary>
    private void Refresh()
    {
        foreach (var row in Variants.Where(r => r.IsInImage))
        {
            row.Sync(Options.Variants.Count == 0 || Options.Variants.Any(n => Same(n, row.Id) || Same(n, row.Name)));
        }

        foreach (var row in Languages.Where(r => r.IsInImage))
        {
            row.Sync(Options.Languages.Count == 0 || Options.Languages.Contains(row.Id, StringComparer.OrdinalIgnoreCase));
        }

        OnPropertyChanged(string.Empty);
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.LinuxImage) or nameof(ProjectSession.SourcePath))
        {
            Reload();
        }
    }
}
