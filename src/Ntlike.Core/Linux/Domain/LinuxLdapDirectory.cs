using System.Globalization;
using Ntlike.Core.Linux.Network;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Serveur d'un annuaire LDAP, lu d'une adresse du preset.</summary>
/// <param name="Host">Nom ou adresse IP.</param>
/// <param name="Port">Port.</param>
/// <param name="IsTls">Chiffré dès la connexion (<c>ldaps://</c>).</param>
public sealed record LinuxLdapServer(string Host, int Port, bool IsTls)
{
    /// <summary>Lit <c>serveur</c>, <c>serveur:636</c>, <c>ldap://serveur</c> ou <c>ldaps://serveur:port</c> ; null si l'adresse est impossible.</summary>
    public static LinuxLdapServer? Parse(string? text)
    {
        var rest = text?.Trim() ?? string.Empty;
        bool? tls = null;
        foreach (var (scheme, value) in new[] { ("ldaps://", true), ("ldap://", false) })
        {
            if (rest.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
            {
                (rest, tls) = (rest[scheme.Length..], value);
                break;
            }
        }

        rest = rest.TrimEnd('/');
        var port = 0;
        var host = rest;
        if (rest is ['[', ..])
        {
            var end = rest.IndexOf(']', StringComparison.Ordinal);
            if (end < 0 || (end + 1 < rest.Length && rest[end + 1] != ':'))
            {
                return null;
            }

            host = rest[1..end];
            rest = rest[(end + 1)..];
        }

        // Une adresse IPv6 sans crochets a plusieurs « : » et n'a pas de port.
        var colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0 && colon == rest.LastIndexOf(':'))
        {
            host = host == rest ? rest[..colon] : host;
            if (!int.TryParse(rest.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
            {
                return null;
            }
        }

        if (!LinuxNetworkAddress.IsIp(host) && UnattendValidation.CheckDomainName(host) is not null)
        {
            return null;
        }

        var isTls = tls ?? port == 636;
        return new LinuxLdapServer(host, port == 0 ? isTls ? 636 : 389 : port, isTls);
    }

    /// <summary>Adresse que lit SSSD.</summary>
    public override string ToString()
    {
        var port = Port == (IsTls ? 636 : 389) ? string.Empty : string.Create(CultureInfo.InvariantCulture, $":{Port}");
        return $"{(IsTls ? "ldaps" : "ldap")}://{(Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]" : Host)}{port}";
    }
}

/// <summary>Ce qui se déduit des choix d'un annuaire LDAP (<c>linux.domain.ldap</c>).</summary>
public static class LinuxLdapDirectory
{
    /// <summary>Domaine choisi, sinon celui de la base de recherche ; null si aucun des deux ne le donne.</summary>
    public static string? Domain(LinuxDomainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Domain.Trim().TrimEnd('.') is { Length: > 0 } domain ? domain.ToLowerInvariant()
            : options.Ldap.SearchBase?.Trim() is { Length: > 0 } root ? UnattendValidation.DomainFromDistinguishedName(root)?.ToLowerInvariant() : null;
    }

    /// <summary>Base de recherche choisie, sinon celle du domaine ; vide si aucun des deux n'est donné.</summary>
    public static string SearchBase(LinuxDomainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Ldap.SearchBase?.Trim() is { Length: > 0 } root ? root
            : options.Domain.Trim().Trim('.') is { Length: > 0 } domain ? "dc=" + domain.ToLowerInvariant().Replace(".", ",dc=", StringComparison.Ordinal) : string.Empty;
    }

    /// <summary>Serveurs dont l'adresse est possible, dans l'ordre.</summary>
    public static IReadOnlyList<LinuxLdapServer> Servers(LinuxDomainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return [.. options.Ldap.Servers.Select(LinuxLdapServer.Parse).OfType<LinuxLdapServer>()];
    }

    /// <summary>Rien ne se cherche dans le DNS d'un domaine : les serveurs et, au besoin, le domaine Kerberos sont donnés.</summary>
    public static bool IsComplete(LinuxDomainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return SearchBase(options).Length > 0 && Servers(options).Count > 0 && (options.Ldap.SignIn != LinuxLdapSignIn.Kerberos || !string.IsNullOrWhiteSpace(options.Realm));
    }

    /// <summary>Nom à montrer : le domaine, sinon le premier serveur.</summary>
    public static string Name(LinuxDomainOptions options) => Domain(options) ?? (Servers(options) is [var first, ..] ? first.Host : SearchBase(options));

    /// <summary>Les mots de passe de l'annuaire passent-ils en clair sur une des liaisons ?</summary>
    public static bool IsClear(LinuxDomainOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return !options.Ldap.StartTls && (Servers(options) is not { Count: > 0 } servers || servers.Any(s => !s.IsTls));
    }
}
