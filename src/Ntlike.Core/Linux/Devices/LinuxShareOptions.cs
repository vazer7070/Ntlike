using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Partage réseau (<c>linux.shares</c>).</summary>
public sealed class LinuxShareOptions
{
    /// <summary>
    /// Partage : <c>//serveur/partage</c>, <c>\\serveur\partage</c> ou <c>smb://</c> (SMB), <c>serveur:/chemin</c> ou <c>nfs://</c> (NFS) ; toute
    /// adresse que le gestionnaire de fichiers sait ouvrir (<c>sftp://</c>, <c>davs://</c>) pour un signet. Un compte et un port peuvent y être écrits, jamais un mot de passe.
    /// </summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Façon de l'ouvrir.</summary>
    public LinuxShareOpening Opening { get; set; }

    /// <summary>Dossier de l'image où le partage apparaît ; null = <c>/mnt/</c> suivi du nom du partage.</summary>
    public string? Folder { get; set; }

    /// <summary>Nom dans le gestionnaire de fichiers ; null = celui du partage.</summary>
    public string? Name { get; set; }

    /// <summary>Identité présentée au serveur ; un signet emploie toujours celle de l'utilisateur.</summary>
    public LinuxShareSignIn SignIn { get; set; }

    /// <summary>Compte (<c>EXEMPLE\alice</c>), avec <see cref="LinuxShareSignIn.Account"/> ; null = celui de l'adresse.</summary>
    public string? Account { get; set; }

    /// <summary>Son mot de passe.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Version du protocole (<c>3.1.1</c>, <c>2.1</c>, <c>1.0</c> ; <c>4.2</c>, <c>3</c>) ; null = la plus récente que le serveur accepte.</summary>
    public string? Version { get; set; }

    /// <summary>Groupe du poste qui a accès au dossier d'un partage SMB ; null = tous les utilisateurs. Sans effet avec NFS ou Kerberos : le serveur décide.</summary>
    public string? Group { get; set; }

    public bool ReadOnly { get; set; }

    /// <summary>Monté à la première ouverture du dossier, et non au démarrage. Un serveur absent ne retient jamais le démarrage.</summary>
    public bool OnDemand { get; set; } = true;

    /// <summary>Autres options de montage, séparées par des virgules ; elles l'emportent (<c>soft,timeo=100</c>).</summary>
    public string? Options { get; set; }
}

/// <summary>Façon d'ouvrir un partage.</summary>
public enum LinuxShareOpening
{
    /// <summary>Dossier du système, pour tous.</summary>
    Folder,

    /// <summary>Signet du gestionnaire de fichiers : chacun ouvre le partage sous sa propre identité.</summary>
    Bookmark,
}

/// <summary>Identité présentée au serveur d'un partage.</summary>
public enum LinuxShareSignIn
{
    /// <summary>Aucune : invité pour SMB, adresse du poste pour NFS.</summary>
    None,

    /// <summary>Le même compte pour tous, gardé dans un fichier lisible par root seul (SMB).</summary>
    Account,

    /// <summary>Le ticket Kerberos de chaque utilisateur, sur un poste du domaine.</summary>
    Kerberos,
}
