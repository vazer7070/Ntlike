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
    /// (Subiquity échoue alors) ; une étape de fin d'installation le complète. Null si l'installeur n'a pas de réponses de NTLike.
    /// </summary>
    public static LinuxAccount? OfInstaller(LinuxImageInfo image, LinuxOptions options)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(options);
        return options.Install is { Enabled: true, AnswerFile: null or "" } && image.Installer != LinuxInstaller.None
            ? options.Identity.Accounts.FirstOrDefault(a => !a.System && a.Name.Length > 0 && a.Name != "root")
            : null;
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
            ? context.Common.Secrets.IsPlaceholder(password) ? password : LinuxPasswordHash.Of(password)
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
