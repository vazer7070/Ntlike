using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Linux;

namespace Ntlike.App.Services.Linux;

/// <summary>Page qui édite chaque section de <c>linux</c> et corrige ses problèmes, avec le domaine de ses codes (<c>NTL-LPKG-…</c>).</summary>
public static class LinuxPages
{
    private static readonly IssuePage Packages = new(nameof(LinuxPackagesViewModel), "Paquets");
    private static readonly IssuePage Network = new(nameof(LinuxNetworkViewModel), "Réseau et sécurité");
    private static readonly IssuePage Desktop = new(nameof(LinuxDesktopViewModel), "Bureau");
    private static readonly IssuePage Software = new(nameof(LinuxSoftwareViewModel), "Logiciels");

    /// <summary>Une ligne par module, dans l'ordre de <see cref="Core.Linux.LinuxModules.All"/>.</summary>
    internal static readonly (string Section, string Domain, IssuePage Page)[] All =
    [
        ("image", "LIMG", IssuePages.Source),
        ("registration", "LSUB", new IssuePage(nameof(LinuxRepositoriesViewModel), "Dépôts")),
        ("repositories", "LREP", new IssuePage(nameof(LinuxRepositoriesViewModel), "Dépôts")),
        ("packages", "LPKG", Packages),
        ("snaps", "LSNP", Packages),
        ("flatpaks", "LFLT", Packages),
        ("kernel", "LKRN", new IssuePage(nameof(LinuxKernelViewModel), "Noyau et pilotes")),
        ("identity", "LSYS", new IssuePage(nameof(LinuxSystemViewModel), "Système")),
        ("settings", "LSET", new IssuePage(nameof(LinuxSettingsViewModel), "Réglages")),
        ("services", "LSVC", new IssuePage(nameof(LinuxServicesViewModel), "Services")),
        ("network", "LNET", Network),
        ("security", "LSEC", Network),
        ("boot", "LBOO", Desktop),
        ("desktop", "LDSK", Desktop),
        ("files", "LFIC", new IssuePage(nameof(LinuxFilesViewModel), "Fichiers")),
        ("domain", "LDOM", new IssuePage(nameof(LinuxDomainViewModel), "Domaine")),
        ("printers", "LDEV", Desktop),
        ("shares", "LDEV", Network),
        ("software", "LSOF", Software),
        ("scripts", "LSCR", new IssuePage(nameof(LinuxScriptsViewModel), "Scripts")),
        ("firstBoot", "LFBT", Software),
        ("install", "LINS", new IssuePage(nameof(LinuxInstallViewModel), "Installation")),
        ("media", "LMED", new IssuePage(nameof(LinuxMediaViewModel), "Support")),
        ("output", "LOUT", new IssuePage(nameof(LinuxOutputViewModel), "Sortie")),
    ];

    /// <summary>Page d'une section (<c>packages</c>), ou null.</summary>
    public static IssuePage? Find(string section) => All.FirstOrDefault(p => p.Section == section).Page;

    /// <summary>Page qui édite une propriété (<c>linux.packages.remove[0]</c>), ou null.</summary>
    public static IssuePage? FromPath(string path) => IssuePages.IsUnder(path, "linux.image.passphrase") ? Find("output")
        : IssuePages.IsUnder(path, "linux.boot.password") ? Network
        : All.FirstOrDefault(p => IssuePages.IsUnder(path, "linux." + p.Section)).Page;

    /// <summary>Page d'un domaine de codes (<c>LPKG</c>), ou null : la source pour l'image, l'espace de travail pour le système Linux.</summary>
    public static IssuePage? FromDomain(string domain) => domain.ToUpperInvariant() switch
    {
        "LIN" => IssuePages.Source,
        "LHST" => IssuePages.Workspace,
        var name => All.FirstOrDefault(p => p.Domain == name).Page,
    };
}
