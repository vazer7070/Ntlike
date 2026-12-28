using System.Globalization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux;
using Ntlike.Core.Security;

namespace Ntlike.Core.Presets;

/// <summary>Secret référencé par un preset.</summary>
/// <param name="Path">Chemin de la propriété (ex. <c>domain.password</c>).</param>
/// <param name="Purpose">Libellé français (ex. « Mot de passe du compte de jonction au domaine »), utilisable pour une saisie.</param>
/// <param name="Secret">Valeur référencée (jamais affichée : voir <see cref="SecretValue.ToString"/>).</param>
public sealed record PresetSecretReference(string Path, string Purpose, SecretValue Secret);

/// <summary>Inventaire des secrets d'un preset (mots de passe, jetons) pour l'interface, la saisie et la validation.</summary>
public static partial class PresetSecrets
{
    private static readonly Dictionary<string, string> Purposes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["unattend.administratorPassword"] = "Mot de passe de l'administrateur intégré",
        ["unattend.autoLogon.password"] = "Mot de passe de l'ouverture de session automatique",
        ["domain.password"] = "Mot de passe du compte de jonction au domaine",
        ["domain.machinePassword"] = "Mot de passe du compte ordinateur pré-créé",
        ["deployment.fog.apiToken"] = "Jeton d'API FOG",
        ["deployment.fog.userToken"] = "Jeton utilisateur FOG",
        ["deployment.fog.oAuthClientSecret"] = "Secret du client OAuth de FOG",
        ["deployment.fog.agentEnrollmentToken"] = "Jeton d'inscription de l'agent FOG",
        ["deployment.fog.publish.password"] = "Mot de passe du compte FOG",
        ["deployment.fog.ssh.password"] = "Mot de passe SSH du serveur FOG",
        ["deployment.fog.capture.ssh.password"] = "Mot de passe SSH du nœud de stockage FOG",
        ["deployment.wds.clientPassword"] = "Mot de passe du fichier de réponses client WDS",
        ["deployment.network.sharePassword"] = "Mot de passe du partage du kit de déploiement réseau",
    };

    /// <summary>Secrets renseignés (non null) du preset, dans l'ordre des sections.</summary>
    public static IReadOnlyList<PresetSecretReference> Find(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var found = new List<PresetSecretReference>();
        PresetContract.Visit(preset, visit =>
        {
            if (visit.Value is SecretValue secret)
            {
                found.Add(new PresetSecretReference(visit.Path, Describe(preset, visit.Path), secret));
            }
        });
        return found;
    }

    /// <summary>
    /// Nom d'un secret pour un script exporté : <c>linux.identity.accounts[0].password</c> donne <c>LINUX_IDENTITY_ACCOUNTS_0_PASSWORD</c>.
    /// </summary>
    public static string Name(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return NotInName().Replace(path, "_").Trim('_').ToUpperInvariant();
    }

    /// <summary>Variable d'environnement qui donne ce secret à une commande de NTLike à la place d'une saisie.</summary>
    public static string EnvironmentVariable(string path) => "NTLIKE_SECRET_" + Name(path);

    /// <summary>
    /// Fait lire dans l'environnement les secrets à saisir ou chiffrés dont la variable (<see cref="EnvironmentVariable"/>) est définie : un
    /// script exporté donne ainsi à une commande ce qu'il a déjà demandé.
    /// </summary>
    /// <param name="preset">Preset, modifié en mémoire.</param>
    /// <param name="environment">Lecture d'une variable.</param>
    public static void UseEnvironment(Preset preset, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        foreach (var (path, _, secret) in Find(preset).Where(s => s.Secret.Storage is SecretStorage.Prompt or SecretStorage.Protected))
        {
            var name = EnvironmentVariable(path);
            if (!string.IsNullOrEmpty(environment(name)))
            {
                (secret.Storage, secret.Data, secret.Protector) = (SecretStorage.Environment, name, null);
            }
        }
    }

    /// <summary>Vrai si le preset contient au moins un secret en clair non vide.</summary>
    public static bool HasPlainSecrets(Preset preset) =>
        Find(preset).Any(s => s.Secret.Storage == SecretStorage.Plain && !s.Secret.IsEmpty);

    internal static string Describe(Preset preset, string path)
    {
        if (Purposes.TryGetValue(path, out var purpose))
        {
            return purpose;
        }

        var match = LocalAccountPassword().Match(path);
        if (match.Success)
        {
            var name = Item(preset.Unattend?.LocalAccounts, match)?.Name;
            return string.IsNullOrWhiteSpace(name) ? "Mot de passe d'un compte local" : $"Mot de passe du compte local « {name} »";
        }

        match = CertificatePassword().Match(path);
        if (match.Success)
        {
            var file = Item(preset.Additions?.Certificates, match)?.Path;
            return string.IsNullOrWhiteSpace(file) ? "Mot de passe d'un certificat" : $"Mot de passe du certificat « {file} »";
        }

        match = WifiKey().Match(path);
        if (match.Success)
        {
            var ssid = Item(preset.Additions?.WifiProfiles, match)?.Ssid;
            return string.IsNullOrWhiteSpace(ssid) ? "Clé d'un réseau Wi-Fi" : $"Clé du réseau Wi-Fi « {ssid} »";
        }

        match = NetworkDrivePassword().Match(path);
        if (match.Success)
        {
            var account = Item(preset.Additions?.NetworkDrives, match)?.Account;
            return string.IsNullOrWhiteSpace(account) ? "Mot de passe d'un lecteur réseau" : $"Mot de passe du lecteur réseau de « {account} »";
        }

        match = PostSetupArguments().Match(path);
        if (match.Success)
        {
            var name = match.Groups[2].Value == "software"
                ? Item(preset.PostSetup?.Software, match)?.Name
                : Item(preset.PostSetup?.Scripts, match)?.Name;
            return string.IsNullOrWhiteSpace(name) ? "Arguments secrets d'un logiciel ou d'un script" : $"Arguments secrets de « {name} »";
        }

        return LinuxModules.All.Select(m => m.DescribeSecret(preset.Linux, path)).FirstOrDefault(p => p is not null) ?? "Secret « " + path + " »";
    }

    private static T? Item<T>(List<T>? items, Match match)
        where T : class
    {
        var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        return items is not null && index < items.Count ? items[index] : null;
    }

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex NotInName();

    [GeneratedRegex(@"^unattend\.localAccounts\[(\d+)\]\.password$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalAccountPassword();

    [GeneratedRegex(@"^additions\.certificates\[(\d+)\]\.password$", RegexOptions.CultureInvariant)]
    private static partial Regex CertificatePassword();

    [GeneratedRegex(@"^additions\.wifiProfiles\[(\d+)\]\.key$", RegexOptions.CultureInvariant)]
    private static partial Regex WifiKey();

    [GeneratedRegex(@"^additions\.networkDrives\[(\d+)\]\.password$", RegexOptions.CultureInvariant)]
    private static partial Regex NetworkDrivePassword();

    [GeneratedRegex(@"^postSetup\.(?<2>software|scripts)\[(?<1>\d+)\]\.secretArguments$", RegexOptions.CultureInvariant)]
    private static partial Regex PostSetupArguments();
}
