using System.Globalization;
using System.Text.Json.Serialization;
using Ntlike.Core.Security;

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

    /// <summary>Dossier de travail sur le système Linux.</summary>
    public string WorkDirectory { get; set; } = "/var/tmp/ntlike";

    /// <summary>Taille maximale du cache, en gigaoctets ; 0 : aucune limite.</summary>
    public int CacheLimit { get; set; } = 20;

    /// <summary>Dossier Windows du disque de la distribution ; null : <c>%LOCALAPPDATA%\NTLike\Linux</c>.</summary>
    public string? WslDirectory { get; set; }

    /// <summary>Dépôt Ubuntu des programmes de la distribution ; null : celui d'Ubuntu.</summary>
    public string? Mirror { get; set; }

    [JsonIgnore]
    internal long? CacheLimitBytes => CacheLimit > 0 ? CacheLimit * 1024L * 1024 * 1024 : null;

    [JsonIgnore]
    public string WslDirectoryOrDefault => string.IsNullOrWhiteSpace(WslDirectory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NTLike", "Linux")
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

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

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
