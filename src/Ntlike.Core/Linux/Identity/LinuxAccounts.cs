using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Identity;

/// <summary>Comptes du preset, vus de la même façon par les étapes et par les réponses de l'installeur.</summary>
public static class LinuxAccounts
{
    /// <summary>
    /// Compte que l'installeur crée d'après les réponses de NTLike : le premier compte ordinaire. Il ne doit pas exister dans l'image
    /// (Subiquity échoue alors) ; une étape de fin d'installation, ou du premier démarrage, le crée ou le complète. Null si aucune installation
    /// n'a de réponses de NTLike, ou si l'installeur refuse ce nom : le compte est alors traité comme les autres.
    /// </summary>
    public static LinuxAccount? OfInstaller(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        return LinuxAnswers.AreWritten(image, options) && First(image, options) is { } first && CanCreate(image, options, first) ? first : null;
    }

    /// <summary>Premier compte ordinaire du preset ; null s'il est créé au premier démarrage.</summary>
    internal static LinuxAccount? First(LinuxImageInfo image, LinuxOptions options) =>
        LinuxAnswers.IsAskedLater(image, options.Install) ? null : options.Identity.Accounts.FirstOrDefault(IsOrdinary);

    /// <summary>L'installeur de l'image accepte le nom de ce compte.</summary>
    internal static bool CanCreate(LinuxImageInfo image, LinuxOptions options, LinuxAccount account) => InstallerNames.CanCreate(image.Installer, options.Identity, account.Name);

    /// <summary>Le preset en fait un administrateur du poste.</summary>
    internal static bool IsAdministrator(LinuxAccount account) => account.Administrator || account.PasswordlessSudo || account.Groups.Any(IsAdministratorGroup);

    /// <summary>Groupe que les règles sudo d'une distribution nomment ; « admin » vient d'Ubuntu.</summary>
    internal static bool IsAdministratorGroup(string name) => name is "sudo" or "wheel" or "admin";

    /// <summary>Le groupe que le système crée au nom du compte a déjà tous les droits dans les règles sudo de la distribution.</summary>
    internal static bool IsNamedAdministrator(LinuxAccount account, LinuxImageInfo? image) => account.Name switch
    {
        "admin" => image is null or { Family: LinuxFamily.Debian, Distribution: not ("debian" or "kali" or "raspbian") },
        "sudo" => image is null or { Family: LinuxFamily.Debian },
        "wheel" => image is null or { Family: not LinuxFamily.Debian },
        _ => false,
    };

    /// <summary>Compte d'une personne : ni root, ni un service.</summary>
    public static bool IsOrdinary(LinuxAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account is { System: false, Name.Length: > 0 } && account.Name != "root";
    }

    /// <summary>
    /// Empreinte d'un mot de passe pour <c>/etc/shadow</c>, preseed, autoinstall, kickstart… ; null sans mot de passe, ou avec une erreur
    /// du plan s'il ne peut être résolu.
    /// </summary>
    /// <param name="context">Contexte du plan.</param>
    /// <param name="secret">Mot de passe, ou empreinte déjà faite.</param>
    /// <param name="purpose">Libellé de la saisie (<see cref="Purpose"/>).</param>
    /// <param name="path">Chemin dans le preset.</param>
    public static string? PasswordHash(LinuxPlanContext context, SecretValue? secret, string purpose, string path)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Secret(secret, purpose, path) is { Length: > 0 } password
            ? context.Common.Secrets.IsPlaceholder(password) ? DeferredSecret.HashOf(password) ?? password : LinuxPasswordHash.Of(password)
            : null;
    }

    /// <summary>Libellé du mot de passe d'un compte.</summary>
    public static string Purpose(string name) => $"Mot de passe de « {name} »";

    /// <summary>Dossier personnel ; null pour un compte de service qui n'en a pas.</summary>
    public static string? Home(LinuxAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Home is { Length: > 0 } home ? home : account.System ? null : account.Name == "root" ? "/root" : "/home/" + account.Name;
    }

    /// <summary>Groupe dont les membres administrent le poste.</summary>
    public static string AdministratorGroup(LinuxFamily family) => family is LinuxFamily.Debian or LinuxFamily.Unknown ? "sudo" : "wheel";

    /// <summary>Le nom contient un jeton calculé sur chaque poste.</summary>
    public static bool HasToken(string? hostName) => hostName is not null && hostName.Contains('{', StringComparison.Ordinal);

    /// <summary>
    /// Nom que l'installeur peut écrire : celui du preset, ou sans ses jetons s'il en a (<c>PC-{SERIAL:8}</c> → <c>PC</c>), en attendant
    /// le premier démarrage ; null sans nom.
    /// </summary>
    public static string? InstallerHostName(string? hostName)
    {
        if (string.IsNullOrWhiteSpace(hostName) || !HasToken(hostName))
        {
            return string.IsNullOrWhiteSpace(hostName) ? null : hostName.Trim();
        }

        var text = LinuxHostName.Token().Replace(hostName, string.Empty).Trim().Trim('-', '.');
        return text.Length > 0 ? text : "linux";
    }
}
