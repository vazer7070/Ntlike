using Ntlike.Core.Imaging;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Components;

/// <summary>
/// Stratégie « Remove Default Microsoft Store packages from the system » : Windows retire les applications choisies à la fin de sa
/// première configuration et après une mise à niveau, et refuse leur installation tant qu'elle est en place.
/// </summary>
/// <remarks>
/// <c>AppxPackageManager.admx</c> : valeur <c>Enabled</c> de la clé, puis une sous-clé par nom de famille de paquet, valeur
/// <c>RemovePackage</c>. Seules les applications de la liste de Microsoft sont écrites ; sa liste libre a un format qui n'est pas publié.
/// </remarks>
public static class AppsReturnPolicy
{
    public const string Key = @"HKLM\SOFTWARE\Policies\Microsoft\Windows\Appx\RemoveDefaultMicrosoftStorePackages";

    /// <summary>Première build qui lit la stratégie : Windows 11 24H2.</summary>
    public const int FirstBuild = 26100;

    /// <summary>Révision de Windows 11 24H2 qui lit la stratégie (KB5083631, avril 2026) ; 25H2 la lit depuis sa sortie.</summary>
    public const int FirstRevision = 8328;

    /// <summary>Éditions qui appliquent la stratégie.</summary>
    private static readonly string[] Editions = [WindowsEditions.Enterprise, WindowsEditions.Education];

    /// <summary>Application de la stratégie, et les autres noms sous lesquels un preset peut l'installer.</summary>
    /// <param name="Name">Nom du paquet.</param>
    /// <param name="StoreId">Identifiant du Microsoft Store, que winget accepte aussi ; null s'il n'est pas connu.</param>
    /// <param name="Aliases">Identifiants winget et Chocolatey, et débuts de noms de fichiers.</param>
    internal sealed record App(string Name, string? StoreId = null, params string[] Aliases)
    {
        public string Publisher { get; init; } = "8wekyb3d8bbwe";

        public string Family => $"{Name}_{Publisher}";

        /// <summary>Nom complet d'une application provisionnée, auquel un motif comme « Microsoft.BingNews_* » peut être comparé.</summary>
        public string PackageName => $"{Name}_0.0.0.0_neutral_~_{Publisher}";

        /// <summary>Un de ces identifiants ou de ces fichiers l'installe.</summary>
        public bool IsInstalledBy(IReadOnlySet<string> identifiers, IReadOnlyList<string> files) =>
            Aliases.Append(StoreId).Append(Name).OfType<string>().Any(n => identifiers.Contains(n) || files.Any(f => IsFileOf(f, n)));

        // « MSTeams-x64.msix », « Microsoft.Paint_11.2508.0.0_x64.msixbundle », mais pas « Microsoft.PaintStudio.msix ».
        private static bool IsFileOf(string file, string name) =>
            file.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (file.Length == name.Length || !char.IsLetterOrDigit(file[name.Length]));
    }

    /// <summary>Applications de la stratégie.</summary>
    internal static IReadOnlyList<App> Apps { get; } =
    [
        new("Clipchamp.Clipchamp", "9P1J8S7CCWWT") { Publisher = "yxz26nhyzhsrt" },
        new("Microsoft.BingNews", "9WZDNCRFHVFW"),
        new("Microsoft.BingWeather", "9WZDNCRFJ3Q2"),
        new("Microsoft.Copilot", "9NHT9RB2F4HD"),
        new("Microsoft.GamingApp", "9MV0B5HZVK9Z"),
        new("Microsoft.MicrosoftOfficeHub", "9WZDNCRD29V9"),
        new("Microsoft.MicrosoftSolitaireCollection"),
        new("Microsoft.MicrosoftStickyNotes", "9NBLGGH4QGHW"),
        new("Microsoft.OutlookForWindows", "9NRX63209R7B"),
        new("Microsoft.Paint", "9PCFS5B6T72H"),
        new("Microsoft.ScreenSketch", "9MZ95KL8MR0L"),
        new("Microsoft.Todos", "9NBLGGH5R558"),
        new("Microsoft.Windows.Photos", "9WZDNCRFJBH4"),
        new("Microsoft.WindowsCalculator", "9WZDNCRFHVN5"),
        new("Microsoft.WindowsCamera", "9WZDNCRFJBBG"),
        new("Microsoft.WindowsFeedbackHub", "9NBLGGH4R32N"),
        new("Microsoft.WindowsNotepad", "9MSMLRH6LZF3"),
        new("Microsoft.WindowsSoundRecorder", "9WZDNCRFHWKN"),
        new("Microsoft.WindowsTerminal", null, "microsoft-windows-terminal"),
        new("Microsoft.Xbox.TCUI"),
        new("Microsoft.XboxGamingOverlay", "9NZKPSTSNW4P"),
        new("Microsoft.XboxIdentityProvider", "9WZDNCRD1HKW"),
        new("Microsoft.XboxSpeechToTextOverlay"),
        new("Microsoft.ZuneMusic", "9WZDNCRFJ3PT"),
        new("MicrosoftCorporationII.QuickAssist", "9P7BP5VNWKX5"),
        new("MSTeams", "XP8BT8DW290MPQ", "Microsoft.Teams", "teamsbootstrapper", "microsoft-teams-new-bootstrapper"),
    ];

    /// <summary>
    /// Noms de famille des applications que le preset retire et que la stratégie connaît, sauf celles qu'il installe lui-même : la stratégie
    /// refuserait leur installation.
    /// </summary>
    /// <param name="effective">Preset dont les retraits sont déjà les retraits réels (<see cref="Protections.EffectiveRemovals"/>).</param>
    /// <param name="installed">Noms lus dans les paquets que le preset installe, dont le fichier peut porter un autre nom.</param>
    public static IReadOnlyList<string> Families(Preset effective, IEnumerable<string>? installed = null)
    {
        ArgumentNullException.ThrowIfNull(effective);
        var removed = RemovalPatterns.Parse(effective.Components?.RemoveAppx);
        var software = (effective.PostSetup?.Software ?? []).Where(s => s is { Enabled: true }).ToList();
        var identifiers = software
            .SelectMany(s => SoftwareCatalog.Find(s.CatalogId) is { } entry ? [s.PackageId, entry.WingetId, entry.ChocolateyId] : new[] { s.PackageId })
            .Concat(installed ?? [])
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = (effective.Features?.AddAppx ?? []).Where(a => a is { Enabled: true }).Select(a => a.PackagePath)
            .Concat(software.Select(s => s.Source))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => WinPath.GetFileName(p!.Trim()))
            .ToList();
        return [.. Apps.Where(a => removed.Match(a.Name, a.PackageName) is not null && !a.IsInstalledBy(identifiers, files)).Select(a => a.Family)];
    }

    /// <summary>Valeurs qui activent la stratégie pour ces applications.</summary>
    public static IEnumerable<RegistryOperation> Operations(IEnumerable<string> families)
    {
        ArgumentNullException.ThrowIfNull(families);
        return families.Select(f => Value($@"{Key}\{f}", "RemovePackage")).Prepend(Value(Key, "Enabled"));
    }

    /// <summary>Faux si cette version ou cette édition de Windows ignore la stratégie ; vrai dans le doute.</summary>
    internal static bool AppliesTo(int? build, WimImageInfo? info) =>
        build is not < FirstBuild && WindowsEditions.MatchesAny(Editions, info) != false;

    /// <summary>Vrai si l'image est une 24H2 connue pour être antérieure à <see cref="FirstRevision"/>, sans mise à jour à intégrer.</summary>
    internal static bool NeedsUpdate(Preset preset, int? build, WimImageInfo? info) =>
        (info?.InstalledBuild ?? build) == FirstBuild && info?.ServicePackBuild is < FirstRevision
            && preset.Updates is not ({ Online.Enabled: true } or { Packages.Count: > 0 });

    private static RegistryOperation Value(string key, string name) => new() { Key = key, Name = name, Type = RegistryValueType.DWord, Data = "1" };
}
