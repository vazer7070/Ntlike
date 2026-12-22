namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôts de paquets (<c>linux.repositories</c>).</summary>
public sealed class LinuxRepositoryOptions
{
    /// <summary>Dépôts ajoutés.</summary>
    public List<LinuxRepository> Add { get; set; } = new();

    /// <summary>Dépôts retirés : nom de leur fichier ou partie de leur adresse, <c>*</c> accepté.</summary>
    public List<string> Remove { get; set; } = new();

    /// <summary>Dépôts gardés mais désactivés, désignés de la même façon.</summary>
    public List<string> Disable { get; set; } = new();

    /// <summary>Adresse du miroir qui remplace celui de la distribution.</summary>
    public string? Mirror { get; set; }

    /// <summary>Sections activées dans les dépôts de la distribution (<c>universe</c>, <c>multiverse</c>, <c>non-free</c>).</summary>
    public List<string> Components { get; set; } = new();
}

/// <summary>Dépôt ajouté.</summary>
public sealed class LinuxRepository
{
    /// <summary>Nom du fichier du dépôt, sans extension.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Adresse du dépôt, ou <c>ppa:equipe/nom</c>.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Suite d'un dépôt deb (<c>noble</c>, <c>stable</c>) ; null = nom de code de l'image. Sans effet pour rpm.</summary>
    public string? Suite { get; set; }

    /// <summary>Sections d'un dépôt deb (<c>main</c>).</summary>
    public List<string> Components { get; set; } = new();

    /// <summary>Clé publique : fichier de l'ordinateur ou adresse https ; null = dépôt non signé.</summary>
    public string? Key { get; set; }

    /// <summary>Priorité des paquets de ce dépôt ; null = celle de la distribution.</summary>
    public int? Priority { get; set; }

    /// <summary>Le dépôt ne sert qu'à la construction et ne reste pas dans l'image.</summary>
    public bool BuildOnly { get; set; }

    public bool Enabled { get; set; } = true;
}
