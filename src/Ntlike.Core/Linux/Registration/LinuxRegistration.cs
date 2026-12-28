using System.Diagnostics.CodeAnalysis;
using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Registration;

/// <summary>Éditeur auprès duquel un poste s'enregistre.</summary>
public enum LinuxPublisher
{
    /// <summary>Ubuntu Pro (<c>pro</c>).</summary>
    Ubuntu,

    /// <summary>Red Hat, Satellite ou Foreman (<c>subscription-manager</c>).</summary>
    RedHat,

    /// <summary>SUSE Customer Center ou RMT (<c>SUSEConnect</c>).</summary>
    Suse,
}

/// <summary>Éditeurs, leurs programmes et leurs mots.</summary>
public static class LinuxRegistration
{
    /// <summary>Éditeur de l'image ; null si elle n'a pas d'abonnement, ou si sa distribution est inconnue.</summary>
    /// <param name="image">Image, ou null si elle n'est pas connue.</param>
    /// <param name="options">Satellite et Foreman servent aussi les distributions proches de RHEL ; null = sans serveur du site.</param>
    public static LinuxPublisher? Of(LinuxImageInfo? image, LinuxRegistrationOptions? options = null) => image?.Distribution switch
    {
        null or "" => null,
        "ubuntu" => LinuxPublisher.Ubuntu,
        "rhel" => LinuxPublisher.RedHat,
        "sles" or "sled" or "sles_sap" or "sle-micro" or "sl-micro" or "sle_hpc" => LinuxPublisher.Suse,
        _ => image.Family == LinuxFamily.RedHat && !string.IsNullOrWhiteSpace(options?.Server) ? LinuxPublisher.RedHat : null,
    };

    /// <summary>« Ubuntu Pro », « Red Hat », « SUSE ».</summary>
    public static string Name(LinuxPublisher publisher) => publisher switch
    {
        LinuxPublisher.Ubuntu => "Ubuntu Pro",
        LinuxPublisher.RedHat => "Red Hat",
        _ => "SUSE",
    };

    /// <summary>Nom que l'éditeur donne à la clé : « Jeton Ubuntu Pro », « Clé d'activation », « Code d'enregistrement ».</summary>
    public static string KeyName(LinuxPublisher publisher) => publisher switch
    {
        LinuxPublisher.Ubuntu => "Jeton Ubuntu Pro",
        LinuxPublisher.RedHat => "Clé d'activation",
        _ => "Code d'enregistrement",
    };

    /// <summary>Paquet du programme d'enregistrement.</summary>
    public static string Package(LinuxPublisher publisher) => publisher switch
    {
        LinuxPublisher.Ubuntu => "ubuntu-pro-client",
        LinuxPublisher.RedHat => "subscription-manager",
        _ => "suseconnect-ng",
    };

    /// <summary>Vrai si la section demande un enregistrement que l'image permet : clé, compte, ou serveur RMT seul.</summary>
    public static bool IsRequested([NotNullWhen(true)] LinuxImageInfo? image, LinuxRegistrationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Of(image, options) switch
        {
            null => false,
            LinuxPublisher.Ubuntu => HasKey(options),
            LinuxPublisher.RedHat => HasKey(options) || HasAccount(options),
            _ => HasKey(options) || !string.IsNullOrWhiteSpace(options.Server),
        };
    }

    internal static bool HasKey(LinuxRegistrationOptions options) => options.Key is { IsEmpty: false };

    internal static bool HasAccount(LinuxRegistrationOptions options) => !string.IsNullOrWhiteSpace(options.Account);

    /// <summary>Adresse d'un serveur du site : hôte, port et chemin ; null si elle est impossible.</summary>
    internal static Uri? Server(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return value.Length > 0 && value.AsSpan().IndexOfAny(" '\"\\\r\n\t") < 0
            && Uri.TryCreate(value.Contains("://", StringComparison.Ordinal) ? value : "https://" + value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length + uri.Fragment.Length == 0
            ? uri : null;
    }
}
