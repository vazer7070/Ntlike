using System.Security.Cryptography.X509Certificates;

namespace Ntlike.Core.SecureBoot;

/// <summary>Un micrologiciel, Secure Boot actif, laisse-t-il démarrer ce fichier ?</summary>
/// <param name="Starts">Vrai s'il démarre.</param>
/// <param name="Reason">Ce qui le bloque, ou ce qui l'accepte.</param>
public sealed record StartResult(bool Starts, string Reason);

/// <summary>Ce qu'un micrologiciel accepte et refuse, Secure Boot actif : une famille de PC, ou un PC lu.</summary>
public sealed record FirmwareTrust
{
    private static readonly BootAuthority[] Authorities2011 = [BootAuthority.WindowsPca2011, BootAuthority.MicrosoftUefiCa2011];
    private static readonly BootAuthority[] Authorities2023 = [BootAuthority.WindowsUefiCa2023, BootAuthority.MicrosoftUefiCa2023];

    /// <summary>PC qui ne connaît que les certificats de 2011.</summary>
    public static FirmwareTrust Only2011 { get; } = new() { Name = "2011 seul", Trusted = Authorities2011, Forbidden = SignatureDatabase.Published };

    /// <summary>PC qui a reçu les certificats de 2023.</summary>
    public static FirmwareTrust Both { get; } = Only2011 with { Name = "2011 et 2023", Trusted = [.. Authorities2011, .. Authorities2023] };

    /// <summary>
    /// PC où Windows Production PCA 2011 est révoqué ; l'autorité des tiers de 2011 ne l'est pas. Un Windows à jour d'avril 2026 ou après impose en même
    /// temps le SVN 5.0 (KB5025885).
    /// </summary>
    public static FirmwareTrust Revoked2011 { get; } = Both with
    {
        Name = "2011 révoqué",
        Revoked = [BootAuthority.WindowsPca2011],
        MinimumVersions = [new(BootManagerKind.BootManager, new SecurityVersion(5, 0))],
    };

    /// <summary>PC livré sans les certificats de Windows de 2011. Il ne fait pas partie des tableaux : pour Windows, il se comporte comme un PC révoqué.</summary>
    public static FirmwareTrust Only2023 { get; } = Only2011 with { Name = "2023 seul", Trusted = Authorities2023 };

    /// <summary>Les trois familles, de la plus ancienne à la plus récente.</summary>
    public static IReadOnlyList<FirmwareTrust> Families { get; } = [Only2011, Both, Revoked2011];

    public required string Name { get; init; }

    /// <summary>Autorités acceptées.</summary>
    public IReadOnlyList<BootAuthority> Trusted { get; init; } = [];

    /// <summary>Autorités refusées.</summary>
    public IReadOnlyList<BootAuthority> Revoked { get; init; } = [];

    /// <summary>Il refuse les fichiers de Windows signés en 2011.</summary>
    public bool Refuses2011 => Revoked.Contains(BootAuthority.WindowsPca2011) || !Trusted.Contains(BootAuthority.WindowsPca2011);

    /// <summary>SVN minimaux d'un PC lu, en plus de ceux de <see cref="Forbidden"/>.</summary>
    public IReadOnlyList<RequiredSecurityVersion> MinimumVersions { get; init; } = [];

    /// <summary>Base db d'un PC lu, en plus de <see cref="Trusted"/>.</summary>
    public SignatureDatabase Database { get; init; } = SignatureDatabase.Empty;

    /// <summary>Base dbx, en plus de <see cref="Revoked"/>.</summary>
    public SignatureDatabase Forbidden { get; init; } = SignatureDatabase.Empty;

    /// <summary>PC dont les variables sont connues.</summary>
    public static FirmwareTrust Of(string name, SignatureDatabase database, SignatureDatabase? forbidden = null) =>
        new() { Name = name, Database = database, Forbidden = forbidden ?? SignatureDatabase.Empty };

    /// <summary>
    /// Règles du micrologiciel (UEFI 32.5.3.3) : une empreinte ou une autorité refusée arrête tout, même si une autre signature conviendrait ; sinon une
    /// signature acceptée suffit. Les dates des certificats ne comptent pas.
    /// </summary>
    /// <param name="file">Fichier à démarrer.</param>
    /// <param name="shim">Chargeur shim qui l'ouvre ; null si c'est le micrologiciel.</param>
    public StartResult Check(BootFile file, BootFile? shim = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (shim is not null && !shim.IsShim)
        {
            shim = null;
        }

        if (shim is not null && Check(shim) is { Starts: false } blocked)
        {
            return new StartResult(false, $"{shim.Name} : {blocked.Reason}");
        }

        if (Forbidden.Contains(file))
        {
            return new StartResult(false, "empreinte révoquée");
        }

        foreach (var signature in file.Signatures)
        {
            if (Revoked.Contains(signature.Authority) || signature.Chain.Any(Forbidden.Contains))
            {
                return new StartResult(false, $"{AuthorityName(signature)} révoqué");
            }
        }

        if (file.SecurityVersion is { } version
            && Forbidden.SecurityVersions.Concat(MinimumVersions).Where(v => v.Kind == file.Kind).Select(v => v.Version).DefaultIfEmpty().Max() is var minimum && version < minimum)
        {
            return new StartResult(false, $"SVN {version}, minimum {minimum}");
        }

        if (file.Signatures.FirstOrDefault(s => s.IsValid && (Trusted.Contains(s.Authority) || Accepts(Database.Certificates, s))) is { } accepted)
        {
            return new StartResult(true, accepted.AuthorityName);
        }

        if (Database.Contains(file))
        {
            return new StartResult(true, "empreinte acceptée");
        }

        if (shim is not null && file.Signatures.FirstOrDefault(s => s.IsValid && Accepts(shim.VendorCertificates, s)) is not null)
        {
            return new StartResult(true, $"accepté par {shim.Name}");
        }

        return new StartResult(false, file.Signatures switch
        {
            [] => "non signé",
            _ when file.Signatures.Any(s => s.IsValid) => "autorité inconnue",
            [var first, ..] => first.Problem!,
        });
    }

    /// <summary>Un des certificats est dans la chaîne, ou a signé son dernier maillon.</summary>
    private static bool Accepts(IReadOnlyList<X509Certificate2> certificates, BootSignature signature) =>
        certificates.Any(c => signature.Chain.Any(link => link.RawDataMemory.Span.SequenceEqual(c.RawDataMemory.Span))
            || CertificateSignature.IsSignedBy(signature.Chain[^1], c));

    private static string AuthorityName(BootSignature signature) =>
        signature.Authority == BootAuthority.None && signature.Chain.Count > 0 ? BootAuthorities.Name(signature.Chain[^1]) : signature.AuthorityName;
}
