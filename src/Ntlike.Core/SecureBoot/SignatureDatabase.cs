using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Catalog;

namespace Ntlike.Core.SecureBoot;

/// <summary>Gestionnaire de démarrage de Windows auquel s'applique un SVN de dbx.</summary>
public enum BootManagerKind
{
    Unknown,

    /// <summary>bootmgfw.efi et bootmgr.efi.</summary>
    BootManager,

    /// <summary>cdboot.efi : démarrage d'un support.</summary>
    Media,

    /// <summary>wdsmgfw.efi : démarrage de WDS.</summary>
    Wds,
}

/// <summary>SVN minimal exigé par dbx.</summary>
public sealed record RequiredSecurityVersion(BootManagerKind Kind, SecurityVersion Version);

/// <summary>
/// Base de signatures de Secure Boot (PK, KEK, db, dbx) : listes EFI_SIGNATURE_LIST d'une variable du micrologiciel, d'un fichier <c>DBXUpdate.bin</c>
/// (en-tête d'authentification compris) ou de <c>/sys/firmware/efi/efivars</c>.
/// </summary>
public sealed class SignatureDatabase
{
    private static readonly Guid Sha256Type = new("c1c41626-504c-4092-aca9-41f936934328");
    private static readonly Guid X509Type = new("a5c059a1-94e4-4aa7-87b5-ab155c2bf072");
    private static readonly Guid X509Sha256Type = new("3bd2a492-96c0-4079-b420-fcf98ef103ed");
    private static readonly Guid AuthenticatedType = new("4aafd29d-68df-49ee-8aa9-347d375665a7");

    /// <summary>Applications dont dbx porte le SVN ; l'identifiant est celui de l'application dans le BCD.</summary>
    private static readonly Dictionary<Guid, BootManagerKind> Applications = new()
    {
        [new("9d132b61-59d5-4388-ab1c-185c3cb2eb92")] = BootManagerKind.BootManager,
        [new("e8f82e9d-e127-4158-a488-4c18abe2f284")] = BootManagerKind.Media,
        [new("c999cac2-7ffe-496f-8127-9e2a8a535976")] = BootManagerKind.Wds,
    };

    private readonly HashSet<string> _hashes;
    private readonly HashSet<string> _signedParts = new(StringComparer.Ordinal);
    private readonly List<X509Certificate2> _certificates = [];
    private readonly List<RequiredSecurityVersion> _versions = [];

    /// <summary>Base vide.</summary>
    public static SignatureDatabase Empty { get; } = new();

    /// <summary>
    /// Empreintes que Microsoft a révoquées et que Windows Update met dans dbx, pour x64, x86, ARM64 et ARM, à jour du 7 juillet 2026
    /// (<c>dbx_info_msft_latest.json</c> de microsoft/secureboot_objects). Une révocation plus récente demande un fichier dbx.
    /// </summary>
    public static SignatureDatabase Published { get; } = new(EmbeddedCatalog.Load<List<string>>("secureboot-revocations.json"));

    private SignatureDatabase(IEnumerable<string>? hashes = null) => _hashes = new(hashes ?? [], StringComparer.Ordinal);

    /// <summary>Certificats acceptés (db, KEK, PK) ou refusés (dbx).</summary>
    public IReadOnlyList<X509Certificate2> Certificates => _certificates;

    /// <summary>Autorités connues parmi les certificats.</summary>
    public IReadOnlyList<BootAuthority> Authorities => [.. _certificates.Select(BootAuthorities.Of).OfType<BootAuthority>().Distinct()];

    /// <summary>Nombre d'empreintes de fichiers.</summary>
    public int HashCount => _hashes.Count;

    /// <summary>SVN minimaux.</summary>
    public IReadOnlyList<RequiredSecurityVersion> SecurityVersions => _versions;

    /// <summary>Lit une base.</summary>
    /// <exception cref="InvalidDataException">Le contenu n'est pas une base de signatures.</exception>
    public static SignatureDatabase Read(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var database = new SignatureDatabase();
        var at = Start(content);
        while (at < content.Length)
        {
            if (content.Length - at < 28)
            {
                throw Damaged();
            }

            var type = new Guid(content.AsSpan(at, 16));
            var listSize = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(at + 16));
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(at + 20));
            var size = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(at + 24));
            if (listSize < 28 || listSize > content.Length - at || size < 16 || headerSize > listSize - 28 || (listSize - 28 - headerSize) % size != 0)
            {
                throw Damaged();
            }

            var end = at + (int)listSize;
            for (var item = at + 28 + (int)headerSize; item < end; item += (int)size)
            {
                database.Add(type, content.AsSpan(item + 16, (int)size - 16));
            }

            at = end;
        }

        return database;
    }

    /// <summary>Cette base et une autre.</summary>
    public SignatureDatabase With(SignatureDatabase other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var both = new SignatureDatabase(_hashes.Concat(other._hashes));
        both._certificates.AddRange(_certificates.Concat(other._certificates));
        both._versions.AddRange(_versions.Concat(other._versions));
        both._signedParts.UnionWith(_signedParts.Concat(other._signedParts));
        return both;
    }

    /// <summary>La base contient l'empreinte Authenticode de ce fichier.</summary>
    public bool Contains(BootFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _hashes.Contains(file.Hash);
    }

    /// <summary>La base contient ce certificat, entier ou par l'empreinte de sa partie signée.</summary>
    public bool Contains(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return _certificates.Exists(c => c.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span))
            || (_signedParts.Count > 0 && _signedParts.Contains(Convert.ToHexString(CertificateSignature.SignedPartHash(certificate))));
    }

    /// <summary>Début des listes : après les attributs d'efivarfs (4 octets) ou l'en-tête d'une mise à jour authentifiée.</summary>
    private static int Start(byte[] content)
    {
        // EFI_VARIABLE_AUTHENTICATION_2 : date (16 octets), puis WIN_CERTIFICATE_UEFI_GUID.
        if (content.Length >= 40
            && BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan(22)) == 0x0EF1
            && new Guid(content.AsSpan(24, 16)) == AuthenticatedType)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(content.AsSpan(16));
            return length <= content.Length - 16 ? 16 + (int)length : throw Damaged();
        }

        return content.Length >= 32 && !IsKnown(content.AsSpan(0, 16)) && IsKnown(content.AsSpan(4, 16)) ? 4 : 0;
    }

    private static bool IsKnown(ReadOnlySpan<byte> type) => new Guid(type) is var id && (id == Sha256Type || id == X509Type || id == X509Sha256Type);

    private void Add(Guid type, ReadOnlySpan<byte> data)
    {
        if (type == X509Type)
        {
            try
            {
                _certificates.Add(X509CertificateLoader.LoadCertificate(data));
            }
            catch (CryptographicException)
            {
                throw Damaged();
            }
        }
        else if (type == X509Sha256Type && data.Length >= 32)
        {
            _signedParts.Add(Convert.ToHexString(data[..32]));
        }
        else if (type == Sha256Type && data.Length == 32)
        {
            // Un SVN est écrit comme une empreinte : version de la structure, application, SVN, puis onze zéros qu'aucune empreinte réelle ne porte.
            if (data[0] == 1 && data[21..].IndexOfAnyExcept((byte)0) < 0 && SecurityVersion.Read(data[17..21]) is { } version)
            {
                _versions.Add(new RequiredSecurityVersion(Applications.GetValueOrDefault(new Guid(data[1..17])), version));
            }
            else
            {
                _hashes.Add(Convert.ToHexString(data));
            }
        }
    }

    private static InvalidDataException Damaged() => new("Ce n'est pas une base de signatures de Secure Boot.");
}
