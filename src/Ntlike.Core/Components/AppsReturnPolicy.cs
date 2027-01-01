using Ntlike.Core.Imaging;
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

    private const string MicrosoftPublisher = "8wekyb3d8bbwe";

    /// <summary>Éditions qui appliquent la stratégie.</summary>
    private static readonly string[] Editions = [WindowsEditions.Enterprise, WindowsEditions.Education];

    private static readonly string[] MicrosoftApps =
    [
        "Microsoft.BingNews",
        "Microsoft.BingWeather",
        "Microsoft.Copilot",
        "Microsoft.GamingApp",
        "Microsoft.MicrosoftOfficeHub",
        "Microsoft.MicrosoftSolitaireCollection",
        "Microsoft.MicrosoftStickyNotes",
        "Microsoft.OutlookForWindows",
        "Microsoft.Paint",
        "Microsoft.ScreenSketch",
        "Microsoft.Todos",
        "Microsoft.Windows.Photos",
        "Microsoft.WindowsCalculator",
        "Microsoft.WindowsCamera",
        "Microsoft.WindowsFeedbackHub",
        "Microsoft.WindowsNotepad",
        "Microsoft.WindowsSoundRecorder",
        "Microsoft.WindowsTerminal",
        "Microsoft.Xbox.TCUI",
        "Microsoft.XboxGamingOverlay",
        "Microsoft.XboxIdentityProvider",
        "Microsoft.XboxSpeechToTextOverlay",
        "Microsoft.ZuneMusic",
        "MicrosoftCorporationII.QuickAssist",
        "MSTeams",
    ];

    /// <summary>Applications de la stratégie : nom et nom de famille de paquet.</summary>
    internal static IReadOnlyList<(string Name, string Family)> Apps { get; } =
        [("Clipchamp.Clipchamp", "Clipchamp.Clipchamp_yxz26nhyzhsrt"), .. MicrosoftApps.Select(n => (n, $"{n}_{MicrosoftPublisher}"))];

    /// <summary>
    /// Noms de famille des applications que le preset retire et que la stratégie connaît, sauf celles qu'il ajoute lui-même.
    /// </summary>
    /// <param name="effective">Preset dont les retraits sont déjà les retraits réels (<see cref="Protections.EffectiveRemovals"/>).</param>
    public static IReadOnlyList<string> Families(Preset effective)
    {
        ArgumentNullException.ThrowIfNull(effective);
        var removed = RemovalPatterns.Parse(effective.Components?.RemoveAppx);
        var added = (effective.Features?.AddAppx ?? []).Where(a => a is { Enabled: true }).Select(a => WinPath.GetFileName(a.PackagePath ?? string.Empty)).ToList();
        return Apps
            .Where(a => removed.Match(a.Name, PackageName(a.Name, a.Family)) is not null)
            .Where(a => !added.Any(f => f.StartsWith(a.Name, StringComparison.OrdinalIgnoreCase) && f[a.Name.Length..] is ['_' or '.', ..]))
            .Select(a => a.Family)
            .ToList();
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

    // Nom complet d'une application provisionnée, auquel un motif comme « Microsoft.BingNews_* » peut être comparé.
    private static string PackageName(string name, string family) => $"{name}_0.0.0.0_neutral_~_{family[(family.LastIndexOf('_') + 1)..]}";

    private static RegistryOperation Value(string key, string name) => new() { Key = key, Name = name, Type = RegistryValueType.DWord, Data = "1" };
}
