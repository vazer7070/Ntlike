using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Import;

/// <summary>Profils Wi-Fi de cet ordinateur, exportés par Windows (<c>netsh wlan export profile</c>).</summary>
public static class WifiProfileReader
{
    private static readonly XNamespace Ns = "http://www.microsoft.com/networking/WLAN/profile/v1";

    /// <summary>Lit les profils ; une carte absente ou un service arrêté n'en donne aucun.</summary>
    /// <param name="runner">Lancement de <c>netsh</c>.</param>
    /// <param name="withKeys">Demande aussi les clés, que Windows ne donne qu'à un administrateur. Elles passent par un dossier temporaire privé, effacé aussitôt.</param>
    /// <param name="secret">Forme donnée aux clés.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Profils repris, et noms de ceux qui ne le sont pas.</returns>
    public static async Task<(IReadOnlyList<WifiProfileAddition> Profiles, IReadOnlyList<NotImportedItem> NotImported)> ReadAsync(
        IProcessRunner runner, bool withKeys, Func<string, SecretValue>? secret = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        var folder = Directory.CreateTempSubdirectory("ntlike-wifi-");
        try
        {
            await runner.RunAsync(new ProcessRequest("netsh.exe", $"wlan export profile folder=\"{folder.FullName}\"{(withKeys ? " key=clear" : string.Empty)}"), cancellationToken: cancellationToken).ConfigureAwait(false);
            var profiles = new List<WifiProfileAddition>();
            var missing = new List<NotImportedItem>();
            foreach (var file in folder.EnumerateFiles("*.xml").OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                Add(await File.ReadAllTextAsync(file.FullName, cancellationToken).ConfigureAwait(false), secret ?? SecretValue.FromPlain, profiles, missing);
            }

            return (profiles, missing);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return ([], [new NotImportedItem("Wi-Fi", null, ex.Message)]);
        }
        finally
        {
            try
            {
                folder.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Dossier temporaire tenu par un antivirus : Windows le nettoiera.
            }
        }
    }

    internal static void Add(string xml, Func<string, SecretValue> secret, List<WifiProfileAddition> profiles, List<NotImportedItem> missing)
    {
        XElement? root;
        try
        {
            root = ImportXml.Load(xml).Root;
        }
        catch (XmlException)
        {
            return;
        }

        if (root?.Name != Ns + "WLANProfile" || root.Element(Ns + "SSIDConfig")?.Element(Ns + "SSID")?.Element(Ns + "name")?.Value is not { Length: > 0 } ssid)
        {
            return;
        }

        var security = root.Element(Ns + "MSM")?.Element(Ns + "security");
        var authentication = security?.Element(Ns + "authEncryption")?.Element(Ns + "authentication")?.Value;
        WifiSecurity? kind = authentication switch
        {
            "open" => WifiSecurity.Open,
            "WPA2PSK" or "WPAPSK" => WifiSecurity.Wpa2Personal,
            "WPA3SAE" => WifiSecurity.Wpa3Personal,
            _ => null,
        };
        if (kind is null || security?.Element(Ns + "authEncryption")?.Element(Ns + "useOneX")?.Value == "true")
        {
            missing.Add(new NotImportedItem("Wi-Fi " + ssid, authentication, "Réseau d'entreprise : ajoutez son profil exporté."));
            return;
        }

        var shared = security!.Element(Ns + "sharedKey");
        var key = shared?.Element(Ns + "protected")?.Value == "false" ? shared.Element(Ns + "keyMaterial")?.Value : null;
        if (kind != WifiSecurity.Open && key is null)
        {
            missing.Add(new NotImportedItem("Clé Wi-Fi de " + ssid, null, "À saisir."));
        }

        profiles.Add(new WifiProfileAddition
        {
            Ssid = ssid,
            Security = kind.Value,
            Key = key is { Length: > 0 } ? secret(key) : null,
            Hidden = root.Element(Ns + "SSIDConfig")!.Element(Ns + "nonBroadcast")?.Value == "true",
            AutoConnect = root.Element(Ns + "connectionMode")?.Value != "manual",
        });
    }
}
