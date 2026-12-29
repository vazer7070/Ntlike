namespace Ntlike.Core.Inventory;

/// <summary>Ce qu'une image dit elle-même des besoins de ses éléments (<see cref="IImageInventory.ReadDependenciesAsync"/>).</summary>
public sealed record ImageDependencyFacts
{
    /// <summary>Services et pilotes de service, avec ceux dont ils dépendent.</summary>
    public IReadOnlyList<ImageServiceInfo> Services { get; init; } = [];

    public IReadOnlyList<ImageTaskProgram> Tasks { get; init; } = [];

    /// <summary>Applications installées dans l'image, bibliothèques et applications système comprises.</summary>
    public IReadOnlyList<ImageAppManifest> Apps { get; init; } = [];

    /// <summary>Manifestes de <c>Windows\servicing\Packages</c>.</summary>
    public IReadOnlyList<ImagePackageManifest> Packages { get; init; } = [];

    /// <summary>Manifestes de paquets présents mais illisibles (compressés ou endommagés).</summary>
    public int UnreadPackages { get; init; }

    /// <summary>Manifestes d'applications présents mais illisibles (droits insuffisants ou endommagés).</summary>
    public int UnreadApps { get; init; }
}

/// <summary>Ce qu'une tâche planifiée lance.</summary>
/// <param name="Path">Chemin de la tâche.</param>
/// <param name="Files">Programmes et bibliothèques, relatifs à la racine de l'image.</param>
/// <param name="Services">Services qui hébergent sa classe COM.</param>
public sealed record ImageTaskProgram(string Path, IReadOnlyList<string> Files, IReadOnlyList<string> Services);

/// <summary>Manifeste d'une application (<c>AppxManifest.xml</c>).</summary>
/// <param name="Name">Identité (<c>Microsoft.WindowsStore</c>).</param>
/// <param name="RelativePath">Dossier, relatif à la racine de l'image.</param>
public sealed record ImageAppManifest(string Name, string RelativePath)
{
    /// <summary>Nom du dossier : nom complet du paquet, ou nom de famille d'une application système.</summary>
    public string FolderName => RelativePath[(RelativePath.LastIndexOf('\\') + 1)..];

    public Version? Version { get; init; }

    /// <summary>Architecture (<c>x64</c>, <c>x86</c>, <c>neutral</c>…).</summary>
    public string? Architecture { get; init; }

    /// <summary>Bibliothèque partagée par d'autres applications.</summary>
    public bool IsFramework { get; init; }

    /// <summary>Paquet d'une langue ou d'une taille d'écran, sans programme.</summary>
    public bool IsResource { get; init; }

    /// <summary>Application de <c>Windows\SystemApps</c>, et non de <c>Program Files\WindowsApps</c>.</summary>
    public bool IsSystem { get; init; }

    /// <summary>Paquets requis (<c>PackageDependency</c>), avec leur version minimale.</summary>
    public IReadOnlyList<(string Name, Version? MinVersion)> Dependencies { get; init; } = [];
}

/// <summary>Manifeste d'un paquet du magasin de composants (<c>.mum</c>).</summary>
/// <param name="Identity">Identité complète, comme <c>dism /Get-Packages</c>.</param>
public sealed record ImagePackageManifest(string Identity)
{
    /// <summary>Paquets dont l'un au moins doit être installé (<c>&lt;parent&gt;</c>).</summary>
    public IReadOnlyList<string> Parents { get; init; } = [];

    /// <summary>Paquets installés avec lui.</summary>
    public IReadOnlyList<string> Children { get; init; } = [];

    /// <summary>Capacités qu'il fournit (<c>Nom~~~langue~version</c>).</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>Capacités dont celles-ci ont besoin.</summary>
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];

    /// <summary>Fonctionnalités facultatives qu'il fournit, avec celles qui doivent être actives.</summary>
    public IReadOnlyList<(string Name, IReadOnlyList<string> Parents)> Features { get; init; } = [];

    /// <summary>Taille annoncée (<c>packageSize</c>).</summary>
    public long? SizeBytes { get; init; }
}
