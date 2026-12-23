using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Additions;

/// <summary>Profils Wi-Fi au format XML de Windows (<c>WLANProfile</c>, version 1).</summary>
internal static class WifiProfiles
{
    private static readonly XNamespace Ns = "http://www.microsoft.com/networking/WLAN/profile/v1";

    /// <summary>Clé partagée acceptée : 8 à 63 caractères ASCII, ou 64 chiffres hexadécimaux (WPA2).</summary>
    public static bool IsKey(string key, WifiSecurity security) =>
        (key.Length is >= 8 and <= 63 && key.All(c => c is >= ' ' and <= '~'))
        || (security == WifiSecurity.Wpa2Personal && IsRawKey(key));

    /// <summary>Null si le texte est un profil exporté, sinon le motif du refus.</summary>
    public static string? CheckXml(string text)
    {
        try
        {
            return XDocument.Parse(text).Root?.Name == Ns + "WLANProfile" ? null : "ce n'est pas un profil Wi-Fi exporté par Windows";
        }
        catch (XmlException ex)
        {
            return "XML invalide, ligne " + ex.LineNumber.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Vrai si le profil contient une clé en clair ou protégée.</summary>
    public static bool ContainsKey(string text) => text.Contains("keyMaterial", StringComparison.OrdinalIgnoreCase);

    /// <summary>Vrai si une clé du profil est chiffrée par le poste qui l'a exporté (sans <c>key=clear</c>) : aucun autre poste ne peut la lire.</summary>
    public static bool HasUnreadableKey(string text) => XDocument.Parse(text).Descendants(Ns + "sharedKey").Any(k =>
        k.Element(Ns + "protected")?.Value.Trim() is "true" or "1" && !string.IsNullOrWhiteSpace(k.Element(Ns + "keyMaterial")?.Value));

    public static string BuildXml(WifiProfileAddition profile, string? key)
    {
        var (authentication, encryption) = profile.Security switch
        {
            WifiSecurity.Open => ("open", "none"),
            WifiSecurity.Wpa3Personal => ("WPA3SAE", "AES"),
            _ => ("WPA2PSK", "AES"),
        };
        var document = new XElement(
            Ns + "WLANProfile",
            new XElement(Ns + "name", profile.Ssid),
            new XElement(
                Ns + "SSIDConfig",
                new XElement(Ns + "SSID", new XElement(Ns + "hex", Convert.ToHexString(Encoding.UTF8.GetBytes(profile.Ssid))), new XElement(Ns + "name", profile.Ssid)),
                new XElement(Ns + "nonBroadcast", profile.Hidden ? "true" : "false")),
            new XElement(Ns + "connectionType", "ESS"),
            new XElement(Ns + "connectionMode", profile.AutoConnect ? "auto" : "manual"),
            new XElement(
                Ns + "MSM",
                new XElement(
                    Ns + "security",
                    new XElement(
                        Ns + "authEncryption",
                        new XElement(Ns + "authentication", authentication),
                        new XElement(Ns + "encryption", encryption),
                        new XElement(Ns + "useOneX", "false")),
                    profile.Security == WifiSecurity.Open || key is null
                        ? null
                        : new XElement(
                            Ns + "sharedKey",
                            new XElement(Ns + "keyType", IsRawKey(key) ? "networkKey" : "passPhrase"),
                            new XElement(Ns + "protected", "false"),
                            new XElement(Ns + "keyMaterial", key)))));
        return "<?xml version=\"1.0\"?>\r\n" + document.ToString().ReplaceLineEndings("\r\n") + "\r\n";
    }

    private static bool IsRawKey(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigit);
}
