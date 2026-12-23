using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Linux.Devices;

/// <summary>Montage d'un partage : son dossier, ses options de <c>fstab</c>, le fichier de son compte.</summary>
public static class LinuxShareMount
{
    /// <summary>Dossier des comptes, lisibles par root seul.</summary>
    internal const string Accounts = "/etc/ntlike-shares/";

    /// <summary>Compte de l'ordinateur, écrit après la jonction au domaine.</summary>
    internal const string Computer = Accounts + "computer";

    /// <summary>Options opposées l'une à l'autre sans que l'une soit la négation de l'autre.</summary>
    private static readonly (string, string)[] Opposites = [("ro", "rw"), ("hard", "soft"), ("guest", "credentials"), ("tcp", "udp")];

    /// <summary>Dossier où le partage apparaît.</summary>
    public static string Folder(LinuxShareOptions share, LinuxShareSource source)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(source);
        var folder = share.Folder?.Trim() is { Length: > 0 } given ? given : "/mnt/" + source.Name.Trim('$');
        return folder.Length > 1 ? folder.TrimEnd('/') : folder;
    }

    /// <summary>Fichier du compte d'un partage SMB : deux dossiers proches (<c>/mnt/a b</c>, <c>/mnt/a-b</c>) ont chacun le leur.</summary>
    internal static string AccountFile(string folder) =>
        $"{Accounts}{LinuxShell.Slug(folder.TrimStart('/'))}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..8]}";

    /// <summary>Identité présentée au serveur : un compte écrit dans l'adresse (<c>smb://alice@serveur/x</c>) en est une.</summary>
    public static LinuxShareSignIn SignIn(LinuxShareOptions share, LinuxShareSource source)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(source);
        return share.SignIn == LinuxShareSignIn.None && source is { Kind: LinuxShareKind.Smb, User: not null } ? LinuxShareSignIn.Account : share.SignIn;
    }

    /// <summary>Le poste décide des droits : c'est le serveur avec NFS ou un ticket Kerberos.</summary>
    public static bool HasGroup(LinuxShareOptions share, LinuxShareSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Kind == LinuxShareKind.Smb && SignIn(share, source) != LinuxShareSignIn.Kerberos;
    }

    /// <summary>Compte du champ, sinon celui de l'adresse.</summary>
    internal static string? Account(LinuxShareOptions share, LinuxShareSource source) => string.IsNullOrWhiteSpace(share.Account) ? source.User : share.Account.Trim();

    /// <summary>Options de <c>fstab</c>. Un serveur absent ne retient jamais le démarrage, sauf si l'utilisateur le demande.</summary>
    public static IReadOnlyList<string> Options(LinuxShareOptions share, LinuxShareSource source)
    {
        ArgumentNullException.ThrowIfNull(share);
        ArgumentNullException.ThrowIfNull(source);
        var isSmb = source.Kind == LinuxShareKind.Smb;
        var signIn = SignIn(share, source);
        List<string> options = [share.ReadOnly ? "ro" : "rw"];
        if (signIn == LinuxShareSignIn.Kerberos)
        {
            options.Add("sec=krb5");
            if (isSmb)
            {
                options.AddRange(["multiuser", "credentials=" + Computer]);
            }
        }
        else if (isSmb)
        {
            options.Add(signIn == LinuxShareSignIn.Account ? "credentials=" + AccountFile(Folder(share, source)) : "guest");
            // Tout appartient à root : sans ces droits, seul root écrirait.
            var group = share.Group?.Trim();
            var mode = (string.IsNullOrEmpty(group), share.ReadOnly) switch { (true, false) => "0777", (true, true) => "0755", (false, false) => "0770", _ => "0750" };
            options.AddRange([.. string.IsNullOrEmpty(group) ? Array.Empty<string>() : ["gid=" + group], "file_mode=" + mode, "dir_mode=" + mode]);
        }

        if (share.Version?.Trim() is { Length: > 0 } version)
        {
            options.Add("vers=" + version);
        }

        if (source.Port is { } port)
        {
            options.Add(FormattableString.Invariant($"port={port}"));
        }

        options.AddRange(["nosuid", "nodev", "nofail", "_netdev"]);
        if (share.OnDemand)
        {
            options.Add("x-systemd.automount");
        }

        // Quelqu'un attend devant un dossier ouvert à la demande ; personne n'attend un montage du démarrage, qui n'est essayé qu'une fois.
        options.AddRange([share.OnDemand ? "x-systemd.mount-timeout=30" : "x-systemd.mount-timeout=90", "x-gvfs-show"]);
        if (share.Name?.Trim() is { Length: > 0 } name)
        {
            options.Add("x-gvfs-name=" + Uri.EscapeDataString(name));
        }

        foreach (var option in Split(share.Options))
        {
            options.RemoveAll(o => Replaces(Key(option), Key(o)));
            options.Add(option);
        }

        return options;
    }

    /// <summary>Options écrites par l'utilisateur, une par une.</summary>
    internal static IEnumerable<string> Split(string? options) => (options ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <remarks><c>user</c> sans valeur ne nomme personne : cette option de <c>fstab</c> laisse un utilisateur ordinaire monter le partage.</remarks>
    private static string Key(string option) => option.Split('=')[0] switch
    {
        "username" or "user" or "cred" when option.Contains('=', StringComparison.Ordinal) => "credentials",
        "nfsvers" => "vers",
        "gvfs-hide" or "x-gvfs-hide" => "x-gvfs-show",
        "fmask" => "file_mode",
        "dmask" => "dir_mode",
        var key => key,
    };

    private static bool Replaces(string key, string other) =>
        key == other || key == "no" + other || other == "no" + key || Opposites.Contains((key, other)) || Opposites.Contains((other, key));
}
