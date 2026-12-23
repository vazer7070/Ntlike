using System.Globalization;
using System.Text.Json.Serialization;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Système Linux qui construit.</summary>
public enum LinuxHostKind
{
    /// <summary>Cet ordinateur sous Linux ; sous Windows, WSL 2 s'il est utilisable, sinon la machine SSH.</summary>
    Auto,

    /// <summary>Distribution « NTLike » de WSL 2.</summary>
    Wsl,

    /// <summary>Cet ordinateur, sous Linux.</summary>
    Local,

    /// <summary>Autre ordinateur, par SSH.</summary>
    Ssh,
}

/// <summary>Réglages du système Linux qui construit, communs à la fenêtre et à la ligne de commande.</summary>
public sealed class LinuxHostSettings
{
    public LinuxHostKind Host { get; set; }

    public LinuxSshSettings Ssh { get; set; } = new();

    /// <summary>Dossier de travail sur le système Linux ; NTLike s'y tient dans <see cref="WorkFolder"/>.</summary>
    public string WorkDirectory { get; set; } = "/var/tmp/ntlike";

    /// <summary>Taille maximale du cache, en gigaoctets ; 0 : aucune limite.</summary>
    public int CacheLimit { get; set; } = 20;

    /// <summary>Dossier Windows du disque de la distribution ; null : <c>%LOCALAPPDATA%\NTLike\Linux</c>.</summary>
    public string? WslDirectory { get; set; }

    /// <summary>Dépôt Ubuntu des programmes de la distribution ; null : celui d'Ubuntu.</summary>
    public string? Mirror { get; set; }

    /// <summary>Ce qui empêche d'employer ce dossier de travail, ou null.</summary>
    public static string? CheckWorkDirectory(string? path)
    {
        var text = path?.Trim() ?? string.Empty;
        return text is ['/', not '/', ..] && !text.Split('/').Contains("..") && !text.Any(char.IsControl)
            ? null
            : "Dossier Linux absolu attendu (/var/tmp/ntlike).";
    }

    /// <summary>
    /// Dossier que NTLike emploie, vide et retire : celui qui est choisi s'il se nomme « ntlike », sinon un dossier « ntlike » dedans. Le
    /// script exporté suit la même règle.
    /// </summary>
    public static string WorkFolder(string? path)
    {
        var folder = string.IsNullOrWhiteSpace(path) ? "/var/tmp/ntlike" : "/" + string.Join('/', path.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."));
        return folder.EndsWith("/ntlike", StringComparison.Ordinal) ? folder : folder.TrimEnd('/') + "/ntlike";
    }

    /// <summary>Adresse de dépôt utilisable par apt.</summary>
    public static bool IsMirror(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !address!.Trim().Any(char.IsWhiteSpace);

    /// <summary>Copie.</summary>
    public LinuxHostSettings Clone() => NtlikeJson.Clone(this);

    [JsonIgnore]
    internal long? CacheLimitBytes => CacheLimit > 0 ? CacheLimit * 1024L * 1024 * 1024 : null;

    [JsonIgnore]
    public string WslDirectoryOrDefault => string.IsNullOrWhiteSpace(WslDirectory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "Linux")
        : WslDirectory.Trim();
}

/// <summary>Machine Linux jointe par SSH.</summary>
public sealed class LinuxSshSettings
{
    public string? Host { get; set; }

    public int Port { get; set; } = 22;

    /// <summary>Compte ; sans être root, il passe par <c>sudo</c>.</summary>
    public string UserName { get; set; } = "root";

    /// <summary>Mot de passe du compte, donné aussi à <c>sudo</c> quand il le demande.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Clé privée ; null : mot de passe.</summary>
    public string? KeyFile { get; set; }

    public SecretValue? KeyPassphrase { get; set; }

    /// <summary>Empreinte attendue de la clé de la machine (<c>SHA256:…</c>) ; sans elle, aucune connexion.</summary>
    public string? HostKeyFingerprint { get; set; }

    /// <summary>Empreinte sous la forme <c>SHA256:…</c>, ou null si ce n'en est pas une.</summary>
    public static string? NormalizeFingerprint(string? value) => FogServerShell.NormalizeFingerprint(value);

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    /// <summary><c>compte@machine</c>, suivi du port s'il n'est pas 22.</summary>
    [JsonIgnore]
    public string Address
    {
        get
        {
            var host = Host?.Trim() ?? string.Empty;
            return $"{UserName}@" + (Port == 22 ? host : $"{(host.Contains(':', StringComparison.Ordinal) ? $"[{host}]" : host)}:{Port.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    /// <summary>Copie dont l'hôte, le port et le compte viennent de <c>[compte@]machine[:port]</c>.</summary>
    /// <returns>Null si l'adresse est incorrecte.</returns>
    public LinuxSshSettings? WithAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var text = address.Trim();
        var copy = (LinuxSshSettings)MemberwiseClone();
        var at = text.LastIndexOf('@');
        if (at >= 0)
        {
            copy.UserName = text[..at];
            text = text[(at + 1)..];
        }

        // Une adresse IPv6 s'écrit entre crochets quand un port la suit.
        var colon = text.LastIndexOf(':');
        if (colon > 0 && (text[colon - 1] == ']' || text.IndexOf(':') == colon))
        {
            if (!int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            {
                return null;
            }

            copy.Port = port;
            text = text[..colon];
        }

        text = text.Trim('[', ']');
        if (text.Length == 0 || copy.UserName.Length == 0 || text.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\'))
        {
            return null;
        }

        if (!string.Equals(text, Host, StringComparison.OrdinalIgnoreCase) || copy.Port != Port)
        {
            // La clé et le mot de passe enregistrés sont ceux d'une autre machine.
            copy.HostKeyFingerprint = null;
            copy.Password = null;
        }

        copy.Host = text;
        return copy;
    }
}
