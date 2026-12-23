using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Protocole d'un partage.</summary>
public enum LinuxShareKind
{
    Smb,

    Nfs,

    /// <summary>Autre adresse, ouverte seulement par le gestionnaire de fichiers.</summary>
    Other,
}

/// <summary>Partage lu dans le preset.</summary>
/// <param name="Kind">Protocole.</param>
/// <param name="Device">Écriture de <c>mount</c> : <c>//serveur/partage</c>, <c>serveur:/chemin</c>, sans compte ni port.</param>
/// <param name="Address">Écriture du gestionnaire de fichiers : <c>smb://alice@serveur:4450/partage</c>, jamais de mot de passe.</param>
/// <param name="Name">Dernier élément du chemin, ou le serveur.</param>
public sealed partial record LinuxShareSource(LinuxShareKind Kind, string Device, string Address, string Name)
{
    /// <summary>Compte écrit dans l'adresse : <c>alice</c>, <c>EXEMPLE\alice</c>.</summary>
    public string? User { get; init; }

    /// <summary>Port écrit dans l'adresse.</summary>
    public int? Port { get; init; }

    /// <summary>Un mot de passe est écrit dans l'adresse ; il n'est gardé nulle part.</summary>
    public bool HasPassword { get; init; }

    /// <summary>Lit <c>//srv/x</c>, <c>\\srv\x</c>, <c>smb://srv/x</c>, <c>srv:/x</c>, <c>nfs://srv/x</c> ou une autre adresse ; null si elle est impossible.</summary>
    /// <remarks>Le serveur peut être précédé d'un compte et suivi d'un port : <c>alice@srv:4450</c>, <c>[2001:db8::5]:4450</c>.</remarks>
    public static LinuxShareSource? Parse(string? source)
    {
        var text = source?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Any(char.IsControl))
        {
            return null;
        }

        if (Url().Match(text) is { Success: true } url)
        {
            var (scheme, server, path) = (url.Groups[1].Value.ToLowerInvariant(), Server.Read(url.Groups[2].Value, isUrl: true), url.Groups[3].Value);
            var plain = Uri.UnescapeDataString(path);
            return plain.Any(char.IsControl) ? null : scheme switch
            {
                "smb" or "cifs" when plain.Trim('/').Length > 0 => Smb(server, plain.Split('/', StringSplitOptions.RemoveEmptyEntries)),
                "nfs" or "nfs4" => plain.Length == 0 ? null : Nfs(server, plain),
                _ => Other(scheme, server, path, plain),
            };
        }

        if (Unc().Match(text) is { Success: true } unc)
        {
            return Smb(Server.Read(unc.Groups[1].Value, isUrl: false), unc.Groups[2].Value.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries));
        }

        return Export().Match(text) is { Success: true } export ? Nfs(Server.Read(export.Groups[1].Value, isUrl: false), export.Groups[2].Value) : null;
    }

    /// <summary>Adresse à montrer, sans ce qui précède le serveur quand un mot de passe peut s'y trouver.</summary>
    internal static string Shown(string? source)
    {
        var text = source?.Trim() ?? string.Empty;
        return Parse(text) is { } share ? (share.Kind == LinuxShareKind.Other ? share.Address : share.Device) : text[(text.LastIndexOf('@') + 1)..];
    }

    /// <summary>mount.cifs veut une adresse IPv6 sans crochets.</summary>
    private static LinuxShareSource? Smb(Server server, string[] parts) => parts.Length == 0 || !server.IsValid ? null : server.Complete(new LinuxShareSource(
        LinuxShareKind.Smb, $"//{server.Host.Trim('[', ']')}/{string.Join('/', parts)}", $"smb://{server.Address}/{string.Join('/', parts.Select(Uri.EscapeDataString))}", parts[^1]));

    private static LinuxShareSource? Nfs(Server server, string path) => !server.IsValid ? null : server.Complete(new LinuxShareSource(
        LinuxShareKind.Nfs, server.Host + ":" + path, $"nfs://{server.Address}{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}", Last(path) ?? server.Host.Trim('[', ']')));

    private static LinuxShareSource? Other(string scheme, Server server, string path, string plain)
    {
        if (server.Host.Length == 0)
        {
            return null;
        }

        var address = $"{scheme}://{server.Address}{path.Replace(" ", "%20", StringComparison.Ordinal)}";
        return server.Complete(new LinuxShareSource(LinuxShareKind.Other, address, address, Last(plain) ?? server.Host.Trim('[', ']')));
    }

    private static string? Last(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries) is [.., var last] ? last : null;

    /// <summary>Serveur d'une adresse.</summary>
    /// <param name="Host">Nom ou adresse IP, entre crochets si elle contient « : ».</param>
    /// <param name="Rest">Ce qui suit « : » : un port, sauf pour quelques protocoles du gestionnaire de fichiers.</param>
    /// <param name="Login">Compte, tel que l'adresse l'écrit.</param>
    private sealed record Server(string Host, string Rest, string Login, bool HasPassword)
    {
        public bool IsValid => Host.Length > 0 && !Host.Any(char.IsWhiteSpace) && (Rest.Length == 0 || Port is not null);

        public string Address => $"{(Login.Length > 0 ? Login + "@" : string.Empty)}{Host}{(Rest.Length > 0 ? ":" + Rest : string.Empty)}";

        private int? Port => int.TryParse(Rest, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and <= 65535 ? port : null;

        public static Server Read(string text, bool isUrl)
        {
            var at = text.LastIndexOf('@');
            var login = text[..Math.Max(at, 0)];
            var host = text[(at + 1)..];
            var secret = login.IndexOf(':', StringComparison.Ordinal);
            var hasPassword = secret >= 0 && secret < login.Length - 1;
            login = secret >= 0 ? login[..secret] : login;

            // Une adresse IPv6 sans crochets n'a pas de port.
            var end = host.StartsWith('[') ? host.IndexOf(']', StringComparison.Ordinal) + 1 : host.IndexOf(':', StringComparison.Ordinal);
            if (end > 0 && host[0] != '[' && host.LastIndexOf(':') != end)
            {
                (host, end) = ($"[{host}]", host.Length + 2);
            }

            var rest = end >= 0 && end < host.Length ? host[end..] : string.Empty;
            return rest.Length > 0 && rest[0] != ':'
                ? new Server(string.Empty, string.Empty, login, hasPassword)
                : new Server(host[..^rest.Length], rest.TrimStart(':'), isUrl ? login : Uri.EscapeDataString(login.Replace('\\', ';')).Replace("%3B", ";", StringComparison.Ordinal), hasPassword);
        }

        public LinuxShareSource Complete(LinuxShareSource source) => source with
        {
            User = Login.Length > 0 ? Uri.UnescapeDataString(Login).Replace(';', '\\') : null,
            Port = Port,
            HasPassword = HasPassword,
        };
    }

    [GeneratedRegex(@"^([A-Za-z][A-Za-z0-9+.-]*)://([^/\s]+)(/.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    /// <summary>Le compte peut contenir l'autre barre : <c>//EXEMPLE\alice@srv/x</c>.</summary>
    [GeneratedRegex(@"^[/\\]{2,}((?<=/)[^/]*@[^/\\]+|(?<=\\)[^\\]*@[^/\\]+|[^/\\]+)[/\\]+(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Unc();

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:.%]+\]|[A-Za-z0-9_][A-Za-z0-9._-]*):(/(?!/).*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Export();
}
