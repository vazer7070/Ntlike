using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Linux;

namespace Ntlike.App.Services.Linux;

/// <summary>Page qui édite chaque section de <c>linux</c> et corrige ses problèmes : la liste est complète dès le départ, une ligne par module.</summary>
internal static class LinuxPages
{
    private static readonly (string Section, string Domain, IssuePage Page)[] All =
    [
        ("packages", "LPKG", new IssuePage(nameof(LinuxPackagesViewModel), "Paquets")),
    ];

    /// <summary>Page d'une section (<c>packages</c>), ou null.</summary>
    public static IssuePage? Find(string section) => All.FirstOrDefault(p => p.Section == section).Page;

    /// <summary>Page qui édite une propriété (<c>linux.packages.remove[0]</c>), ou null.</summary>
    public static IssuePage? FromPath(string path) => All.FirstOrDefault(p => IssuePages.IsUnder(path, "linux." + p.Section)).Page;

    /// <summary>Page d'un domaine de codes (<c>LPKG</c>), ou null.</summary>
    public static IssuePage? FromDomain(string domain) => All.FirstOrDefault(p => string.Equals(p.Domain, domain, StringComparison.OrdinalIgnoreCase)).Page;
}
