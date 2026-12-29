namespace Ntlike.Core.Presets;

/// <summary>
/// Certificats Secure Boot des ordinateurs installés : trois étapes séparées de Microsoft (KB5025885), faites au premier démarrage et proposées
/// en snapins FOG. Les deux dernières ne se défont pas : aucune n'est demandée par défaut.
/// </summary>
public sealed class SecureBootOptions
{
    /// <summary>Ajoute les certificats de 2023 au micrologiciel et installe le gestionnaire de démarrage qu'ils signent.</summary>
    public bool Deploy2023 { get; set; }

    /// <summary>Révoque « Windows Production PCA 2011 ». Irréversible tant que Secure Boot reste actif.</summary>
    public bool Revoke2011 { get; set; }

    /// <summary>Applique le numéro de version minimal (SVN) du gestionnaire de démarrage. Irréversible tant que Secure Boot reste actif.</summary>
    public bool ApplySvn { get; set; }
}
