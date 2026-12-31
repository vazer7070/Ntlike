using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Sort d'un paquet de l'image.</summary>
public enum LinuxPackageFate
{
    Stays,

    /// <summary>Demandé par son nom, un motif ou un groupe.</summary>
    Removed,

    /// <summary>Retiré sans ce qui dépend de lui.</summary>
    Alone,

    /// <summary>Part parce qu'une dépendance part.</summary>
    Dependent,

    /// <summary>Devenu inutile.</summary>
    Unused,

    /// <summary>Gardé par le preset.</summary>
    Kept,

    /// <summary>Gardé à sa version.</summary>
    Held,
}

/// <summary>Paquet de l'image.</summary>
public sealed class LinuxPackageRow : ObservableObject
{
    private readonly Action<LinuxPackageRow, bool> _choose;
    private readonly string _search;

    internal LinuxPackageRow(LinuxPackage package, string? applications, IReadOnlyList<LinuxPackageWarning> dangers, Action<LinuxPackageRow, bool> choose)
    {
        Package = package;
        Applications = applications;
        Kinds = LinuxPackageKinds.Of(package, applications is not null);
        Danger = dangers.Count == 0 ? null : dangers.MaxBy(d => d.Risk);
        _choose = choose;
        _search = ChecklistViewModel.Fold($"{package.Name} {applications} {package.Summary} {package.Section}");
    }

    public LinuxPackage Package { get; }

    public string Name => Package.Name;

    /// <summary>Applications du menu fournies par le paquet, ou null.</summary>
    public string? Applications { get; }

    /// <summary>« Fichiers, Corbeille », sinon le résumé de la distribution.</summary>
    public string Description => Applications ?? Package.Summary;

    public string Section => Package.Section[(Package.Section.LastIndexOf('/') + 1)..];

    public string Version => Package.Version;

    /// <summary>Ordre de la colonne : les nombres comme des nombres.</summary>
    public NaturalText? VersionOrder => NaturalText.Of(Version);

    public long Size => Package.Size;

    public string ToolTip => string.Join(Environment.NewLine, new[] { $"{Name} {Version}", Package.Summary, Danger?.Notes }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>Conséquence grave de son retrait, ou null.</summary>
    public LinuxPackageWarning? Danger { get; }

    public LinuxPackageKind Kinds { get; }

    public LinuxPackageFate Fate { get; private set; }

    /// <summary>Colonne « Choix ».</summary>
    public string Choice { get; private set; } = string.Empty;

    public bool IsKept => Fate is LinuxPackageFate.Kept or LinuxPackageFate.Held;

    /// <summary>Part de l'image, demandé ou non.</summary>
    public bool IsRemoved
    {
        get => Fate is not (LinuxPackageFate.Stays or LinuxPackageFate.Kept or LinuxPackageFate.Held);
        set
        {
            if (value != IsRemoved)
            {
                _choose(this, value);
            }
        }
    }

    internal bool Matches(string foldedSearch) => _search.Contains(foldedSearch, StringComparison.Ordinal);

    internal void Show(LinuxPackageFate fate, string choice)
    {
        if (fate != Fate || choice != Choice)
        {
            (Fate, Choice) = (fate, choice);
            OnPropertyChanged(nameof(Fate));
            OnPropertyChanged(nameof(Choice));
            OnPropertyChanged(nameof(IsKept));
        }

        // Toujours : la case cliquée attend la réponse du calcul.
        OnPropertyChanged(nameof(IsRemoved));
    }
}

/// <summary>Sortes de paquets montrées par les filtres.</summary>
[Flags]
public enum LinuxPackageKind
{
    None = 0,
    Application = 1,
    Kernel = 2,
    Language = 4,
    Library = 8,
}

internal static class LinuxPackageKinds
{
    private static readonly string[] KernelNames =
        ["linux", "linux-lts", "linux-zen", "linux-hardened", "linux-headers", "linux-firmware*", "linux-image*", "linux-modules*", "linux-headers-*", "linux-generic*", "linux-main-modules*", "kernel", "kernel-*", "firmware-*", "*-firmware", "intel-microcode", "amd64-microcode", "microcode_ctl"];

    private static readonly string[] LanguageNames =
        ["language-pack-*", "language-selector-*", "langpacks-*", "glibc-langpack-*", "glibc-locale*", "hunspell-*", "hyphen-*", "mythes-*", "aspell-*", "wbritish", "wamerican", "wfrench", "*-l10n-*", "*-locale-*", "*-langpack-*", "*-lang", "*-i18n-*", "ibus-*", "locales*"];

    private static readonly List<LinuxPackagePattern> Kernels = KernelNames.Select(n => new LinuxPackagePattern(n)).ToList();
    private static readonly List<LinuxPackagePattern> Languages = LanguageNames.Select(n => new LinuxPackagePattern(n)).ToList();

    public static LinuxPackageKind Of(LinuxPackage package, bool isApplication)
    {
        var section = package.Section[(package.Section.LastIndexOf('/') + 1)..];
        var kind = isApplication ? LinuxPackageKind.Application : LinuxPackageKind.None;
        if (section == "kernel" || Kernels.Any(k => k.Matches(package.Name)))
        {
            kind |= LinuxPackageKind.Kernel;
        }

        if (section is "localization" or "translations" || Languages.Any(l => l.Matches(package.Name)))
        {
            kind |= LinuxPackageKind.Language;
        }

        if (section is "libs" or "oldlibs" or "libdevel" or "introspection" || package.Name.StartsWith("lib", StringComparison.Ordinal) && !package.Name.StartsWith("libreoffice", StringComparison.Ordinal) || package.Name.EndsWith("-libs", StringComparison.Ordinal))
        {
            kind |= LinuxPackageKind.Library;
        }

        return kind;
    }
}
