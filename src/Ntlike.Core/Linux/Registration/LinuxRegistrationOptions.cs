using System.Text.Json.Serialization;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Registration;

/// <summary>Moment de l'enregistrement auprès de l'éditeur.</summary>
public enum LinuxRegistrationTime
{
    /// <summary>Au premier démarrage de chaque poste.</summary>
    FirstBoot,

    /// <summary>À la fin de l'installation ; au premier démarrage pour un disque, une archive ou une image FOG faits par la construction.</summary>
    Install,
}

/// <summary>Abonnement à l'éditeur de la distribution (<c>linux.registration</c>) : Ubuntu Pro, Red Hat, SUSE.</summary>
public sealed class LinuxRegistrationOptions
{
    /// <summary>
    /// Jeton Ubuntu Pro, clé d'activation Red Hat (plusieurs séparées par « , ») ou code d'enregistrement SUSE ; null = aucun, ou compte
    /// Red Hat.
    /// </summary>
    public SecretValue? Key { get; set; }

    /// <summary>Organisation Red Hat ou Satellite ; exigée avec une clé d'activation.</summary>
    public string? Organization { get; set; }

    /// <summary>Compte Red Hat ou Satellite, à la place d'une clé d'activation.</summary>
    public string? Account { get; set; }

    /// <summary>Mot de passe de <see cref="Account"/>.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Adresse électronique du compte SUSE.</summary>
    public string? Email { get; set; }

    /// <summary>
    /// Serveur du site : Satellite ou sa capsule (<c>satellite.exemple.fr</c>), RMT (<c>https://rmt.exemple.fr</c>), serveur de contrats
    /// Ubuntu Pro ; null = celui de l'éditeur.
    /// </summary>
    public string? Server { get; set; }

    /// <summary>Autorité de certification de <see cref="Server"/> : fichier de l'ordinateur (PEM ou DER) ; null = une autorité déjà connue du poste.</summary>
    public string? ServerCertificate { get; set; }

    /// <summary>
    /// Activé après l'enregistrement : services Ubuntu Pro (<c>esm-infra</c>, <c>livepatch</c>), dépôts Red Hat
    /// (<c>codeready-builder-for-rhel-10-x86_64-rpms</c>), modules et extensions SUSE (<c>sle-module-containers</c>, <c>PackageHub/15.7/x86_64</c>).
    /// </summary>
    public List<string> Enable { get; set; } = new();

    /// <summary>Désactivé après l'enregistrement, désigné de la même façon.</summary>
    public List<string> Disable { get; set; } = new();

    /// <summary>Moment de l'enregistrement.</summary>
    public LinuxRegistrationTime When { get; set; }

    /// <summary>Vrai si la section contient autre chose que ses valeurs par défaut.</summary>
    [JsonIgnore]
    public bool HasContent => Key is not null || Password is not null || Enable.Count + Disable.Count > 0
        || new[] { Organization, Account, Email, Server, ServerCertificate }.Any(v => !string.IsNullOrWhiteSpace(v));
}
