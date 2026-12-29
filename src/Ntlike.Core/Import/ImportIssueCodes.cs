namespace Ntlike.Core.Import;

/// <summary>Codes des remarques d'un import, d'une fusion ou d'un export (<c>NTL-IMP-*</c>).</summary>
public static class ImportIssueCodes
{
    /// <summary>Le preset ne peut pas dire la même chose qu'un réglage du fichier importé.</summary>
    public const string NotEquivalent = "NTL-IMP-001";

    /// <summary>Réglages gardés en XML dans <c>unattend.fragments</c>.</summary>
    public const string KeptAsXml = "NTL-IMP-002";

    /// <summary>Partie du fichier que Windows ne lit pas : elle n'est pas reprise.</summary>
    public const string NotReadByWindows = "NTL-IMP-003";

    /// <summary>Les commentaires ne sont pas repris.</summary>
    public const string CommentsLost = "NTL-IMP-004";

    /// <summary>Un mot de passe reste en clair dans un réglage gardé en XML.</summary>
    public const string SecretKeptAsXml = "NTL-IMP-005";

    /// <summary>Windows a effacé les mots de passe du fichier.</summary>
    public const string PasswordErased = "NTL-IMP-006";

    /// <summary>Commande ajoutée par NTLike, qui la remettra : elle n'est pas reprise.</summary>
    public const string OwnCommand = "NTL-IMP-007";

    /// <summary>Les deux presets ne préparent pas le même système.</summary>
    public const string OtherSystem = "NTL-IMP-008";
}
