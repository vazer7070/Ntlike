using Ntlike.Core.Dism;
using Ntlike.Core.Updates;

namespace Ntlike.Core.Imaging;

/// <summary>Famille de Windows d'une version.</summary>
public enum WindowsFamily
{
    Windows10,
    Windows11,
    Server,
}

/// <summary>Version de Windows.</summary>
/// <param name="Family">Famille.</param>
/// <param name="Build">Numéro de build.</param>
/// <param name="Label">Nom de la version (ex. <c>24H2</c>, <c>2022</c>).</param>
public sealed record WindowsRelease(WindowsFamily Family, int Build, string Label)
{
    /// <summary>Nom complet (ex. <c>Windows 11 24H2</c>, <c>Windows Server 2022</c>).</summary>
    public string Name => FamilyName + " " + Label;

    /// <summary>Nom de la famille.</summary>
    public string FamilyName => WindowsReleases.NameOf(Family);

    /// <summary>
    /// Versions que le fichier d'une image ne distingue pas, la plus ancienne d'abord ; vide si celle-ci est certaine. Le build et le nom sont alors
    /// ceux de l'ensemble (<c>19041</c>, « 2004 à 22H2 »).
    /// </summary>
    public IReadOnlyList<WindowsRelease> Candidates { get; init; } = [];
}

/// <summary>Versions de Windows par numéro de build.</summary>
public static class WindowsReleases
{
    /// <summary>Toutes les versions, de la plus récente à la plus ancienne dans chaque famille.</summary>
    public static IReadOnlyList<WindowsRelease> All { get; } =
    [
        new(WindowsFamily.Windows11, 26300, "26H2"),
        new(WindowsFamily.Windows11, 28000, "26H1"),
        new(WindowsFamily.Windows11, 26200, "25H2"),
        new(WindowsFamily.Windows11, 26100, "24H2"),
        new(WindowsFamily.Windows11, 22631, "23H2"),
        new(WindowsFamily.Windows11, 22621, "22H2"),
        new(WindowsFamily.Windows11, 22000, "21H2"),
        new(WindowsFamily.Windows10, 19045, "22H2"),
        new(WindowsFamily.Windows10, 19044, "21H2"),
        new(WindowsFamily.Windows10, 19043, "21H1"),
        new(WindowsFamily.Windows10, 19042, "20H2"),
        new(WindowsFamily.Windows10, 19041, "2004"),
        new(WindowsFamily.Windows10, 18363, "1909"),
        new(WindowsFamily.Windows10, 18362, "1903"),
        new(WindowsFamily.Windows10, 17763, "1809"),
        new(WindowsFamily.Windows10, 17134, "1803"),
        new(WindowsFamily.Windows10, 16299, "1709"),
        new(WindowsFamily.Windows10, 15063, "1703"),
        new(WindowsFamily.Windows10, 14393, "1607"),
        new(WindowsFamily.Windows10, 10586, "1511"),
        new(WindowsFamily.Windows10, 10240, "1507"),
        new(WindowsFamily.Server, 26100, "2025"),
        new(WindowsFamily.Server, 25398, "23H2"),
        new(WindowsFamily.Server, 20348, "2022"),
        new(WindowsFamily.Server, 17763, "2019"),
        new(WindowsFamily.Server, 14393, "2016"),
        new(WindowsFamily.Server, 9600, "2012 R2"),
        new(WindowsFamily.Server, 9200, "2012"),
        new(WindowsFamily.Server, 7601, "2008 R2 SP1"),
    ];

    /// <summary>
    /// Versions activées par un petit paquet au-dessus d'une autre : le fichier de leur image donne souvent le build de cette autre. Un support 22H2 de
    /// Windows 10 y est écrit 19041, un support 25H2 de Windows 11 parfois 26100 ; seul le registre de l'image a toujours le vrai.
    /// </summary>
    private static readonly Dictionary<int, WindowsRelease> Shared = All
        .Where(r => r.Family != WindowsFamily.Server)
        .GroupBy(r => DismCompatibility.ServicingBaseBuild(r.Build))
        .Where(g => g.Count() > 1)
        .Select(g => g.OrderBy(r => r.Build).ToList())
        .ToDictionary(g => g[0].Build, g => g[0] with { Label = $"{g[0].Label} à {g[^1].Label}", Candidates = g });

    /// <summary>Ce build d'un Windows client est celui d'une base que d'autres versions partagent : à lui seul, il n'en dit aucune.</summary>
    internal static bool IsShared(int build) => Shared.ContainsKey(build);

    /// <summary>Ensemble des versions qui partagent la base de celle-ci ; null si elle est seule.</summary>
    internal static WindowsRelease? RangeOf(WindowsRelease release) =>
        release.Candidates.Count > 0 ? release : Shared.Values.FirstOrDefault(r => r.Candidates.Contains(release));

    /// <summary>Nom d'une famille (ex. <c>Windows Server</c>).</summary>
    public static string NameOf(WindowsFamily family) => family switch
    {
        WindowsFamily.Windows10 => "Windows 10",
        WindowsFamily.Windows11 => "Windows 11",
        _ => "Windows Server",
    };

    /// <summary>Version d'un build ; null s'il n'est pas répertorié.</summary>
    /// <param name="build">Numéro de build (ex. 26100).</param>
    /// <param name="isServer">Édition serveur : un même build existe en version cliente et en version serveur.</param>
    public static WindowsRelease? Find(int? build, bool isServer) =>
        All.FirstOrDefault(r => r.Build == build && (r.Family == WindowsFamily.Server) == isServer);

    /// <summary>
    /// Version d'une image, sans jamais en affirmer une que son fichier ne dit pas (<see cref="WindowsRelease.Candidates"/>) ; null si le build n'est pas
    /// répertorié.
    /// </summary>
    public static WindowsRelease? Of(WimImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var isServer = image.InstallationType is { Length: > 0 }
            ? image.IsServer
            : image.EditionId is { } id && id.StartsWith("Server", StringComparison.OrdinalIgnoreCase) && !id.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase);
        if (image.InstalledBuild is { } known)
        {
            return Find(known, isServer);
        }

        // Chaque version LTSC a ses propres fichiers : une seule par build de base.
        return Find(image.Build, isServer) is not { } release ? null
            : isServer || !Shared.TryGetValue(release.Build, out var range) ? release
            : !WindowsSupport.IsLongTerm(image.EditionId) ? range
            : Find(release.Build == 19041 ? 19044 : release.Build, isServer);
    }
}
