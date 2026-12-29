using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.SecureBoot;

/// <summary>Autorité qui rend un fichier de démarrage acceptable par Secure Boot.</summary>
public enum BootAuthority
{
    /// <summary>Aucune signature valable.</summary>
    None,

    /// <summary>Microsoft Windows Production PCA 2011 : gestionnaire de démarrage de Windows d'origine.</summary>
    WindowsPca2011,

    /// <summary>Windows UEFI CA 2023 : gestionnaire de démarrage de Windows renouvelé.</summary>
    WindowsUefiCa2023,

    /// <summary>Microsoft Corporation UEFI CA 2011 : chargeurs des tiers (shim de Linux et d'iPXE).</summary>
    MicrosoftUefiCa2011,

    /// <summary>Microsoft UEFI CA 2023 : chargeurs des tiers, renouvelée.</summary>
    MicrosoftUefiCa2023,

    /// <summary>Microsoft Option ROM UEFI CA 2023 : microprogrammes des cartes.</summary>
    MicrosoftOptionRomCa2023,

    /// <summary>Microsoft Corporation KEK CA 2011 : modifie db et dbx.</summary>
    MicrosoftKek2011,

    /// <summary>Microsoft Corporation KEK 2K CA 2023 : modifie db et dbx.</summary>
    MicrosoftKek2023,

    /// <summary>Certificat du site, donné par l'utilisateur.</summary>
    Site,

    /// <summary>Signature valable d'une autorité que NTLike ne connaît pas.</summary>
    Other,
}

/// <summary>Certificats de Secure Boot publiés par Microsoft, reconnus par leur empreinte et non par leur nom.</summary>
public static class BootAuthorities
{
    private static readonly Lazy<IReadOnlyDictionary<BootAuthority, X509Certificate2>> Loaded = new(() =>
        EmbeddedCatalog.Load<List<Entry>>("secureboot-certificates.json").ToDictionary(e => e.Authority, e => X509CertificateLoader.LoadCertificate(e.Data)));

    private static readonly Lazy<Dictionary<string, BootAuthority>> Fingerprints = new(() =>
        Loaded.Value.ToDictionary(e => Fingerprint(e.Value), e => e.Key, StringComparer.Ordinal));

    /// <summary>Certificats connus, par autorité.</summary>
    public static IReadOnlyDictionary<BootAuthority, X509Certificate2> Certificates => Loaded.Value;

    /// <summary>Autorité dont c'est le certificat ; null s'il n'est pas de Microsoft.</summary>
    public static BootAuthority? Of(X509Certificate2 certificate) =>
        Fingerprints.Value.TryGetValue(Fingerprint(certificate), out var authority) ? authority : null;

    /// <summary>Empreinte SHA-256 du certificat, en hexadécimal.</summary>
    public static string Fingerprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    /// <summary>Nom affiché d'une autorité.</summary>
    public static string Name(BootAuthority authority) => authority switch
    {
        BootAuthority.WindowsPca2011 => "Windows Production PCA 2011",
        BootAuthority.WindowsUefiCa2023 => "Windows UEFI CA 2023",
        BootAuthority.MicrosoftUefiCa2011 => "Microsoft UEFI CA 2011",
        BootAuthority.MicrosoftUefiCa2023 => "Microsoft UEFI CA 2023",
        BootAuthority.MicrosoftOptionRomCa2023 => "Microsoft Option ROM UEFI CA 2023",
        BootAuthority.MicrosoftKek2011 => "Microsoft KEK CA 2011",
        BootAuthority.MicrosoftKek2023 => "Microsoft KEK 2K CA 2023",
        BootAuthority.Site => "certificat du site",
        BootAuthority.Other => "autre autorité",
        _ => "non signé",
    };

    /// <summary>Nom court d'un certificat : son nom commun, sinon son organisation.</summary>
    public static string Name(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var name = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        return string.IsNullOrWhiteSpace(name) ? certificate.Subject : name;
    }

    private sealed class Entry
    {
        public BootAuthority Authority { get; set; }

        public byte[] Data { get; set; } = [];
    }
}
