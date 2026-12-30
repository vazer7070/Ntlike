namespace Ntlike.Core.Conversion;

/// <summary>Codes des conversions d'images : <c>NTL-IMG-0xx</c> pour les erreurs, <c>1xx</c> pour les avertissements et informations.</summary>
public static class ConversionIssues
{
    /// <summary>Erreur : aucune source, ou aucune édition choisie.</summary>
    public const string NothingToDo = "NTL-IMG-001";

    /// <summary>Erreur : édition absente de la source.</summary>
    public const string MissingEdition = "NTL-IMG-002";

    /// <summary>Erreur : chemin du résultat inutilisable.</summary>
    public const string InvalidDestination = "NTL-IMG-003";

    /// <summary>Erreur : le résultat, ou une partie de même nom d'une autre image, existe déjà et son remplacement n'est pas demandé.</summary>
    public const string DestinationExists = "NTL-IMG-004";

    /// <summary>Erreur : le résultat effacerait une source, ou un dossier qui n'est pas un support de Windows.</summary>
    public const string DestinationConflict = "NTL-IMG-005";

    /// <summary>Erreur : un dossier ou un ISO demande un support complet.</summary>
    public const string MediaRequired = "NTL-IMG-006";

    /// <summary>Erreur : les parties du jeu .swm n'ont pas le même nom.</summary>
    public const string PartNames = "NTL-IMG-007";

    /// <summary>Erreur : taille de partie ou de disque hors limites.</summary>
    public const string InvalidSize = "NTL-IMG-008";

    /// <summary>Erreur : caractère interdit dans un nom ou une description.</summary>
    public const string InvalidText = "NTL-IMG-009";

    /// <summary>Avertissement : édition d'une architecture que ce programme d'installation n'installe pas.</summary>
    public const string SetupArchitecture = "NTL-IMG-101";

    /// <summary>Avertissement : édition plus récente que le programme d'installation.</summary>
    public const string SetupOlder = "NTL-IMG-102";

    /// <summary>Avertissement : ei.cfg changé ou ajouté, ou PID.txt retiré, pour que toutes les éditions soient proposées.</summary>
    public const string EditionFiles = "NTL-IMG-103";

    /// <summary>Avertissement : le fichier de réponses du support choisit une édition.</summary>
    public const string AnswerFile = "NTL-IMG-104";

    /// <summary>Avertissement : plusieurs éditions portent le même nom.</summary>
    public const string SameName = "NTL-IMG-105";

    /// <summary>Avertissement : plusieurs versions de Windows dans un même support.</summary>
    public const string SeveralVersions = "NTL-IMG-106";

    /// <summary>Avertissement : fichier de plus de 4 Go, refusé par une clé FAT32.</summary>
    public const string Fat32 = "NTL-IMG-107";

    /// <summary>Information : compression la plus lente.</summary>
    public const string SlowCompression = "NTL-IMG-108";

    /// <summary>Avertissement : un fichier de réponses, une clé ou un nom d'édition ne correspond plus.</summary>
    public const string Unused = "NTL-IMG-109";

    /// <summary>Information : nom changé pour rester unique.</summary>
    public const string Renamed = "NTL-IMG-110";
}
