using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.SecureBoot;

/// <summary>Ce que Secure Boot regarde d'un fichier de démarrage, lu sans le système : signatures, empreinte, version et numéros de sécurité.</summary>
public sealed record BootFile
{
    /// <summary>Emplacement affiché.</summary>
    public required string Path { get; init; }

    public required long Size { get; init; }

    public ImageArchitecture Architecture { get; init; }

    /// <summary>Programme EFI ; faux pour un exécutable de Windows (hvloader.dll…).</summary>
    public bool IsEfi { get; init; }

    /// <summary>Empreinte Authenticode SHA-256, en hexadécimal : celle que db et dbx retiennent. Ce n'est pas l'empreinte du fichier.</summary>
    public required string Hash { get; init; }

    public Version? Version { get; init; }

    /// <summary>SVN d'un gestionnaire de démarrage de Windows.</summary>
    public SecurityVersion? SecurityVersion { get; init; }

    /// <summary>Nom d'origine, dans la ressource de version ; vide s'il est absent.</summary>
    internal string OriginalName { get; init; } = string.Empty;

    /// <summary>Lu dans l'image de démarrage d'une ISO de Windows : cdboot.efi y porte le nom de secours, <c>EFI\BOOT\BOOTX64.EFI</c>.</summary>
    internal bool IsInDiscImage { get; init; }

    /// <summary>Gestionnaire de démarrage de Windows dont dbx fixe le SVN.</summary>
    public BootManagerKind Kind => KindOf(OriginalName) ?? KindOf(Name) ?? (IsInDiscImage ? BootManagerKind.Media : BootManagerKind.BootManager);

    /// <summary>Génération de chaque composant d'un chargeur de Linux ou d'iPXE.</summary>
    public IReadOnlyList<SbatEntry> Sbat { get; init; } = [];

    /// <summary>Signatures, dans l'ordre du fichier.</summary>
    public IReadOnlyList<BootSignature> Signatures { get; init; } = [];

    /// <summary>Certificats que ce chargeur (shim) accepte pour les fichiers suivants, en plus de ceux du micrologiciel.</summary>
    public IReadOnlyList<X509Certificate2> VendorCertificates { get; init; } = [];

    public string Name => Path[(Path.LastIndexOfAny(['/', '\\']) + 1)..];

    public bool IsSigned => Signatures.Count > 0;

    /// <summary>shim : charge un second chargeur qu'il contrôle avec ses propres certificats. MokManager, du même projet, n'en a pas.</summary>
    public bool IsShim => VendorCertificates.Count > 0;

    /// <summary>Autorités des signatures valables, sans doublon.</summary>
    public IReadOnlyList<BootAuthority> Authorities => [.. Signatures.Where(s => s.IsValid).Select(s => s.Authority).Distinct()];

    /// <summary>« Windows UEFI CA 2023 », « Microsoft UEFI CA 2011 + Microsoft UEFI CA 2023 », « non signé ».</summary>
    public string SignedBy => IsSigned ? string.Join(" + ", Signatures.Select(s => s.AuthorityName).Distinct()) : BootAuthorities.Name(BootAuthority.None);

    /// <summary>« SVN 7.0 », « shim 4, shim.ubuntu 1 », « sans SBAT » pour un shim d'avant 2021, ou vide.</summary>
    public string Level => SecurityVersion is { } version ? $"SVN {version}" : IsShim && Sbat.Count == 0 ? "sans SBAT" : string.Join(", ", Sbat.Where(e => e.Component != "sbat"));

    private static BootManagerKind? KindOf(string name) =>
        name.Contains("cdboot", StringComparison.OrdinalIgnoreCase) ? BootManagerKind.Media
        : name.Contains("wdsmgfw", StringComparison.OrdinalIgnoreCase) ? BootManagerKind.Wds
        : name.Contains("bootmg", StringComparison.OrdinalIgnoreCase) ? BootManagerKind.BootManager
        : null;
}

/// <summary>Lecteur de fichiers de démarrage. Les certificats du site font reconnaître ce qu'il a signé.</summary>
public sealed class BootFileReader
{
    /// <summary>Un noyau de Linux reste loin de cette taille.</summary>
    public const long MaxSize = 512L * 1024 * 1024;

    private const int ResourceData = 10;
    private const int MaxSbat = 64;

    private readonly Dictionary<string, BootAuthority> _authorities = new(StringComparer.Ordinal);

    public BootFileReader(IReadOnlyList<X509Certificate2>? siteCertificates = null)
        : this(siteCertificates, BootAuthorities.Certificates)
    {
    }

    /// <param name="siteCertificates">Certificats du site.</param>
    /// <param name="authorities">Certificats de Microsoft, ou ceux d'un essai.</param>
    internal BootFileReader(IReadOnlyList<X509Certificate2>? siteCertificates, IReadOnlyDictionary<BootAuthority, X509Certificate2> authorities)
    {
        SiteCertificates = siteCertificates ?? [];
        KnownCertificates = [.. SiteCertificates, .. authorities.Values];
        foreach (var certificate in SiteCertificates)
        {
            _authorities[BootAuthorities.Fingerprint(certificate)] = BootAuthority.Site;
        }

        foreach (var (authority, certificate) in authorities)
        {
            _authorities[BootAuthorities.Fingerprint(certificate)] = authority;
        }
    }

    public IReadOnlyList<X509Certificate2> SiteCertificates { get; }

    internal IReadOnlyList<X509Certificate2> KnownCertificates { get; }

    internal BootAuthority? AuthorityOf(X509Certificate2 certificate) =>
        _authorities.TryGetValue(BootAuthorities.Fingerprint(certificate), out var authority) ? authority : null;

    /// <summary>Lit un fichier de l'ordinateur ; null si ce n'est pas un exécutable.</summary>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public BootFile? Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Read(stream, path);
    }

    /// <summary>Lit un flux ; null si ce n'est pas un exécutable.</summary>
    /// <param name="stream">Contenu.</param>
    /// <param name="path">Emplacement affiché.</param>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public BootFile? Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var start = new byte[2];
        if (stream.ReadAtLeast(start, 2, throwOnEndOfStream: false) < 2 || start[0] != 'M' || start[1] != 'Z')
        {
            return null;
        }

        using var content = new MemoryStream();
        content.Write(start);
        var buffer = new byte[1 << 17];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (content.Length + read > MaxSize)
            {
                throw new IOException($"{path} dépasse {FrenchFormat.Size(MaxSize)}.");
            }

            content.Write(buffer.AsSpan(0, read));
        }

        return Read(content.ToArray(), path);
    }

    /// <summary>Lit un contenu ; null si ce n'est pas un exécutable.</summary>
    public BootFile? Read(byte[] content, string path)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(path);
        if (PortableExecutable.Read(content) is not { } file)
        {
            return null;
        }

        try
        {
            return new BootFile
            {
                Path = path,
                Size = content.Length,
                Architecture = file.Architecture,
                IsEfi = file.IsEfi,
                Hash = Convert.ToHexString(file.Hash(HashAlgorithmName.SHA256)),
                Version = PeVersion.Read(new MemoryStream(content, writable: false)),
                SecurityVersion = SecurityVersion.Read(file.Resource(ResourceData, SecureBoot.SecurityVersion.ResourceName)),
                OriginalName = file.VersionText("OriginalFilename"),
                Sbat = Sbat(file.SectionData(".sbat")),
                Signatures = [.. file.Signatures().Select(m => BootSignature.Read(m, file, this))],
                VendorCertificates = VendorCertificates(file.SectionData(".vendor_cert")),
            };
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static List<SbatEntry> Sbat(ReadOnlySpan<byte> section)
    {
        var entries = new List<SbatEntry>();
        foreach (var line in Encoding.UTF8.GetString(section).TrimEnd('\0').Split('\n', MaxSbat))
        {
            var fields = line.Split(',');
            if (fields.Length > 1 && fields[0].Length > 0 && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var generation))
            {
                entries.Add(new SbatEntry(fields[0].Trim(), generation));
            }
        }

        return entries;
    }

    /// <summary>
    /// Table de shim : tailles puis positions des certificats acceptés et refusés. Le premier est un certificat seul, ou une liste de signatures EFI.
    /// </summary>
    private static IReadOnlyList<X509Certificate2> VendorCertificates(ReadOnlySpan<byte> section)
    {
        if (section.Length < 16)
        {
            return [];
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(section);
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(section[8..]);
        if (size == 0 || offset > section.Length || size > section.Length - offset)
        {
            return [];
        }

        var data = section.Slice((int)offset, (int)size).ToArray();
        try
        {
            return data[0] == 0x30 ? [X509CertificateLoader.LoadCertificate(data)] : SignatureDatabase.Read(data).Certificates;
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException)
        {
            return [];
        }
    }
}
