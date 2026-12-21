using System.Globalization;
using System.Text.RegularExpressions;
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
        ["deployment.fog.apiToken"] = "Jeton d'API FOG",
        ["deployment.fog.userToken"] = "Jeton utilisateur FOG",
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

    /// <summary>Vrai si le preset contient au moins un secret en clair non vide.</summary>
    public static bool HasPlainSecrets(Preset preset) =>
        Find(preset).Any(s => s.Secret.Storage == SecretStorage.Plain && !s.Secret.IsEmpty);

    private static string Describe(Preset preset, string path)
    {
        if (Purposes.TryGetValue(path, out var purpose))
        {
            return purpose;
        }

        var match = LocalAccountPassword().Match(path);
        if (match.Success)
        {
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var accounts = preset.Unattend?.LocalAccounts;
            var name = accounts is not null && index < accounts.Count ? accounts[index]?.Name : null;
            return string.IsNullOrWhiteSpace(name) ? "Mot de passe d'un compte local" : $"Mot de passe du compte local « {name} »";
        }

        return "Secret « " + path + " »";
    }

    [GeneratedRegex(@"^unattend\.localAccounts\[(\d+)\]\.password$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalAccountPassword();
}
