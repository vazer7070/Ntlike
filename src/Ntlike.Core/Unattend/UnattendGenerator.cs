using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Unattend;

/// <summary>Scénario de génération du fichier de réponses.</summary>
public enum UnattendScenario
{
    /// <summary><c>autounattend.xml</c> à la racine d'un ISO/clé USB : toutes les passes, y compris windowsPE (disque, édition, clé).</summary>
    MediaInstall,

    /// <summary>Fichier copié dans l'image (<c>Windows\Panther\unattend.xml</c>) : specialize et oobeSystem.</summary>
    ImageEmbedded,

    /// <summary>Fichier passé à <c>sysprep /generalize /oobe /unattend:</c> (référence capturée par FOG) : generalize, specialize, oobeSystem.</summary>
    Sysprep,

    /// <summary>Fichier de réponses du client WDS (passe windowsPE uniquement : identifiants WDS, sélection d'image, disque).</summary>
    WdsClient,
}

/// <summary>Paramètres de connexion WDS pour le scénario <see cref="UnattendScenario.WdsClient"/>.</summary>
public sealed class WdsClientSettings
{
    public string? Domain { get; init; }

    public string? Username { get; init; }

    public string? Password { get; init; }

    public string ImageGroup { get; init; } = "NTLike";

    public string? ImageName { get; init; }

    public string? FileName { get; init; }
}

/// <summary>Demande de génération.</summary>
public sealed class UnattendRequest
{
    public required UnattendScenario Scenario { get; init; }

    public required UnattendOptions Options { get; init; }

    public DomainJoinOptions Domain { get; init; } = new();

    /// <summary>Architecture effective (si <c>Options.Architecture</c> est null).</summary>
    public ImageArchitecture Architecture { get; init; } = ImageArchitecture.Amd64;

    /// <summary>Build de l'image cible (adaptations selon la version), si connue.</summary>
    public int? Build { get; init; }

    /// <summary>Résolution des mots de passe (comptes, autologon, jonction).</summary>
    public ISecretResolver Secrets { get; init; } = SecretResolver.Basic;

    /// <summary>Contenu du blob djoin (base64) pour <c>Provisioning/AccountData</c>, déjà lu.</summary>
    public string? OfflineDomainBlob { get; init; }

    public WdsClientSettings? Wds { get; init; }

    public IReadOnlyList<UnattendCommand> ExtraWinPECommands { get; init; } = [];

    public IReadOnlyList<UnattendCommand> ExtraSpecializeCommands { get; init; } = [];

    public IReadOnlyList<UnattendCommand> ExtraFirstLogonCommands { get; init; } = [];
}

/// <summary>
/// Génère un fichier de réponses (XML UTF-8) pour un scénario donné.
/// MODULE : Unattend. Stub du squelette : à implémenter.
/// </summary>
public sealed class UnattendGenerator
{
    public string Generate(UnattendRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<unattend xmlns=\"urn:schemas-microsoft-com:unattend\" />\r\n";
    }
}
