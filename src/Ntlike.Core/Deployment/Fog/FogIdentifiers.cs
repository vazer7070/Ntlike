using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Adresses MAC au format de FOG (<c>aa:bb:cc:dd:ee:ff</c>, minuscules).</summary>
public static class FogMacAddress
{
    /// <summary>
    /// Normalise une adresse MAC : séparateurs <c>:</c> ou <c>-</c>, notation Cisco <c>xxxx.xxxx.xxxx</c> ou 12 chiffres
    /// hexadécimaux. Renvoie faux si l'adresse est invalide.
    /// </summary>
    public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        string hex;
        if (text.Length == 12)
        {
            hex = text;
        }
        else if (text.Length == 17 && (IsSeparated(text, ':') || IsSeparated(text, '-')))
        {
            hex = text.Replace(":", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        }
        else if (text.Length == 14 && text[4] == '.' && text[9] == '.')
        {
            hex = text.Replace(".", string.Empty, StringComparison.Ordinal);
        }
        else
        {
            return false;
        }

        if (hex.Length != 12 || !hex.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        var lower = hex.ToLowerInvariant();
        var builder = new StringBuilder(17);
        for (var i = 0; i < 12; i += 2)
        {
            if (i > 0)
            {
                builder.Append(':');
            }

            builder.Append(lower, i, 2);
        }

        normalized = builder.ToString();
        return true;
    }

    /// <summary>Normalise une adresse MAC ou lève <see cref="FormatException"/>.</summary>
    public static string Normalize(string value) =>
        TryNormalize(value, out var normalized)
            ? normalized
            : throw new FormatException($"Adresse MAC invalide : « {value} ».");

    private static bool IsSeparated(string text, char separator)
    {
        for (var i = 2; i < text.Length; i += 3)
        {
            if (text[i] != separator)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Règles de nommage des hôtes FOG.</summary>
public static partial class FogHostNames
{
    /// <summary>Longueur maximale d'un nom d'hôte FOG (et NetBIOS).</summary>
    public const int MaxLength = 15;

    /// <summary>Détecte les formes que le serveur ne peut pas développer comme l'aperçu.</summary>
    public static string? RegistrationMaskError(string? mask)
    {
        if (string.IsNullOrWhiteSpace(mask))
        {
            return "Modèle de nom des postes vide.";
        }

        if (mask.Contains("{MAC:", StringComparison.OrdinalIgnoreCase) || mask.Contains("{MAC}", StringComparison.OrdinalIgnoreCase))
        {
            return "FOG attend MAC seul. Le modèle UC{MAC:12} est réservé au nommage Windows.";
        }

        var first = mask.IndexOf('*', StringComparison.Ordinal);
        return first >= 0 && mask.LastIndexOf('*') - first + 1 != mask.Count(c => c == '*')
            ? "Le compteur FOG exige un seul bloc d'étoiles consécutives, par exemple PC-***."
            : null;
    }

    /// <summary>Indique si le nom respecte la règle du serveur FOG (<c>^[\w!@#$%^()\-'{}\.~]{1,15}$</c>, ASCII).</summary>
    public static bool IsValid(string? name) => name is not null && HostNamePattern().IsMatch(name);

    /// <summary>Message d'erreur français si le nom est invalide, sinon null.</summary>
    public static string? Validate(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "Le nom d'hôte FOG est obligatoire.";
        }

        if (name.Length > MaxLength)
        {
            return $"Le nom d'hôte FOG « {name} » dépasse {MaxLength} caractères.";
        }

        return IsValid(name)
            ? null
            : $"Le nom d'hôte FOG « {name} » contient des caractères refusés.";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_!@#$%^()\-'{}.~]{1,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex HostNamePattern();
}

/// <summary>
/// Adresse d'un serveur FOG déduite de l'URL saisie : racine web (ex. <c>https://fog.local/fog</c>) et base de l'API v1
/// (<c>https://fog.local/fog/api/v1/</c>).
/// </summary>
public sealed class FogServerAddress
{
    private FogServerAddress(Uri webRoot, Uri apiBase)
    {
        WebRootUri = webRoot;
        ApiBaseUri = apiBase;
    }

    /// <summary>Racine web, sans barre finale (ex. <c>https://fog.local/fog</c>).</summary>
    public Uri WebRootUri { get; }

    /// <summary>Base de l'API v1, avec barre finale (ex. <c>https://fog.local/fog/api/v1/</c>).</summary>
    public Uri ApiBaseUri { get; }

    /// <summary>Schéma (<c>http</c> ou <c>https</c>).</summary>
    public string Scheme => WebRootUri.Scheme;

    /// <summary>Vrai si les échanges sont chiffrés (HTTPS).</summary>
    public bool IsHttps => string.Equals(Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    /// <summary>Hôte et port non standard (ex. <c>fog.local</c>, <c>fog.local:8443</c>).</summary>
    public string Authority => WebRootUri.Authority;

    /// <summary>Hôte seul (ex. <c>fog.local</c>).</summary>
    public string Host => WebRootUri.Host;

    /// <summary>Chemin de la racine web (ex. <c>/fog</c>, chaîne vide si FOG est à la racine du site).</summary>
    public string WebRootPath => WebRootUri.AbsolutePath.TrimEnd('/');

    /// <summary>URL du serveur pour les clients (<c>schéma://hôte/racine</c>, sans barre finale).</summary>
    public string ServerUrl => WebRootUri.GetLeftPart(UriPartial.Authority) + WebRootPath;

    /// <summary>URL du certificat DER de l'autorité de FOG (<c>management/other/ca.cert.der</c>).</summary>
    public Uri CaCertificateDerUri => new(ServerUrl + "/management/other/ca.cert.der");

    /// <summary>URL d'une route de l'API v1 (ex. <c>host/12</c>).</summary>
    public Uri Api(string relative) => new(ApiBaseUri, relative.TrimStart('/'));

    /// <summary>
    /// Analyse une URL FOG : sans schéma, <c>https://</c> est supposé ; une URL de l'interface (<c>…/management/…</c>) ou de
    /// l'API (<c>…/api/v1</c>) est ramenée à la racine web ; sans chemin, la racine <c>/fog</c> est supposée.
    /// </summary>
    public static bool TryParse(string? serverUrl, [NotNullWhen(true)] out FogServerAddress? address, string? hostOverride = null)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            return false;
        }

        var text = serverUrl.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        var apiIndex = -1;
        for (var i = 0; i + 1 < segments.Count; i++)
        {
            if (segments[i].Equals("api", StringComparison.OrdinalIgnoreCase) && segments[i + 1].Equals("v1", StringComparison.OrdinalIgnoreCase))
            {
                apiIndex = i;
                break;
            }
        }

        List<string> root;
        if (apiIndex >= 0)
        {
            root = segments.Take(apiIndex).ToList();
        }
        else
        {
            var management = segments.FindIndex(s => s.Equals("management", StringComparison.OrdinalIgnoreCase));
            root = management >= 0 ? segments.Take(management).ToList() : segments;
            if (root.Count > 0 && root[^1].EndsWith(".php", StringComparison.OrdinalIgnoreCase))
            {
                root.RemoveAt(root.Count - 1);
            }

            if (segments.Count == 0)
            {
                root = ["fog"];
            }
        }

        var host = uri.Authority;
        if (!string.IsNullOrWhiteSpace(hostOverride))
        {
            host = hostOverride.Trim();
        }

        var rootPath = root.Count == 0 ? string.Empty : "/" + string.Join('/', root);
        if (!Uri.TryCreate($"{uri.Scheme}://{host}{rootPath}", UriKind.Absolute, out var webRoot)
            || !Uri.TryCreate($"{uri.Scheme}://{host}{rootPath}/api/v1/", UriKind.Absolute, out var apiBase))
        {
            return false;
        }

        address = new FogServerAddress(webRoot, apiBase);
        return true;
    }

    /// <summary>Analyse une URL FOG ou lève <see cref="FormatException"/>.</summary>
    public static FogServerAddress Parse(string serverUrl, string? hostOverride = null) =>
        TryParse(serverUrl, out var address, hostOverride)
            ? address
            : throw new FormatException($"URL du serveur FOG invalide : « {serverUrl} ».");

    /// <summary>Normalise une URL FOG vers la base de l'API v1 (<c>…/fog/api/v1/</c>).</summary>
    public static Uri NormalizeApiBase(string serverUrl) => Parse(serverUrl).ApiBaseUri;

    /// <summary>URL du serveur (voir <see cref="ServerUrl"/>).</summary>
    public override string ToString() => ServerUrl;
}
