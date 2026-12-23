namespace Ntlike.Core.Linux.Packages;

/// <summary>Contrôle des signatures d'un dépôt.</summary>
public enum LinuxSignature
{
    /// <summary>Exigée si le dépôt a une clé.</summary>
    Automatic,

    Required,

    /// <summary>Celle des paquets seulement ; pour apt, comme <see cref="Required"/>.</summary>
    Packages,

    /// <summary>Aucun contrôle.</summary>
    None,
}

/// <summary>Dépôts de paquets (<c>linux.repositories</c>).</summary>
public sealed class LinuxRepositoryOptions
{
    /// <summary>Dépôts ajoutés.</summary>
    public List<LinuxRepository> Add { get; set; } = new();

    /// <summary>Dépôts retirés : nom de leur fichier ou de leur section, ou partie de leur adresse (avec un point, <c>/</c> ou <c>*</c>).</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Dépôts gardés mais désactivés, désignés de la même façon.</summary>
    public List<string> Disable { get; set; } = new();

    /// <summary>Dépôts désactivés dans l'image et remis en marche, désignés de la même façon.</summary>
    public List<string> Enable { get; set; } = new();

    /// <summary>Adresse du miroir qui remplace celui de la distribution.</summary>
    public string? Mirror { get; set; }

    /// <summary>Miroir des correctifs de sécurité ; null = <see cref="Mirror"/> pour Ubuntu, inchangé pour Debian.</summary>
    public string? SecurityMirror { get; set; }

    /// <summary>Les miroirs ne servent qu'à la construction : le poste garde ceux de la distribution.</summary>
    public bool MirrorBuildOnly { get; set; }

    /// <summary>Suites ajoutées à celles de la distribution (<c>backports</c>, <c>proposed</c>) ; dépôts à activer pour rpm (<c>crb</c>).</summary>
    public List<string> Suites { get; set; } = new();

    /// <summary>Sections activées dans les dépôts de la distribution (<c>universe</c>, <c>multiverse</c>, <c>non-free</c>).</summary>
    public List<string> Components { get; set; } = new();
}

/// <summary>Dépôt ajouté.</summary>
public sealed class LinuxRepository
{
    /// <summary>Nom du fichier du dépôt, sans extension.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Adresse du dépôt, <c>ppa:equipe/nom</c>, fichier <c>.repo</c>, ou paquet <c>.deb</c> ou <c>.rpm</c> qui ajoute le dépôt. <c>{id}</c>,
    /// <c>{version}</c> et <c>{codename}</c> sont remplacés par ceux de l'image. Un dossier de l'ordinateur ne sert qu'à la construction.
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Suite d'un dépôt deb (<c>noble</c>, <c>stable</c>) ; null = nom de code de l'image. Sans effet pour rpm.</summary>
    public string? Suite { get; set; }

    /// <summary>Sections d'un dépôt deb (<c>main</c>).</summary>
    public List<string> Components { get; set; } = new();

    /// <summary>Architectures d'un dépôt deb (<c>amd64</c>) ; vide = celles de l'image.</summary>
    public List<string> Architectures { get; set; } = new();

    /// <summary>Clé publique : fichier de l'ordinateur ou adresse https ; null = dépôt non signé, ou clé d'un PPA demandée à Launchpad.</summary>
    public string? Key { get; set; }

    /// <summary>Empreinte attendue de la clé, ou plusieurs séparées par une virgule ; les autres clés du fichier sont écartées. Null = la clé reçue est acceptée telle quelle.</summary>
    public string? Fingerprint { get; set; }

    public LinuxSignature Signature { get; set; }

    /// <summary>
    /// Priorité ; null = celle de la distribution. Le plus grand nombre l'emporte pour apt (500 d'ordinaire), le plus petit pour dnf et zypper
    /// (99 d'ordinaire) ; pour pacman, tout nombre place le dépôt avant les autres.
    /// </summary>
    public int? Priority { get; set; }

    /// <summary>Le dépôt ne sert qu'à la construction et ne reste pas dans l'image.</summary>
    public bool BuildOnly { get; set; }

    /// <summary>Dépôt actif dans l'image.</summary>
    public bool Enabled { get; set; } = true;
}
