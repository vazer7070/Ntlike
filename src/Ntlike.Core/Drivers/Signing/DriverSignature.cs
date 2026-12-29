using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Drivers.Signing;

/// <summary>Ce qui signe un pilote, du plus sûr au moins sûr.</summary>
public enum DriverSignatureKind
{
    /// <summary>Microsoft, après les essais de compatibilité (WHQL) ou comme composant de Windows.</summary>
    Microsoft,

    /// <summary>Microsoft, sur la seule attestation du constructeur.</summary>
    Attestation,

    /// <summary>Certificat du constructeur seul.</summary>
    Vendor,

    /// <summary>Aucun catalogue, ou catalogue sans signature.</summary>
    None,

    /// <summary>Catalogue abîmé, signature fausse, ou .inf modifié depuis la signature.</summary>
    Broken,
}

/// <summary>Signature d'un pilote.</summary>
/// <param name="Kind">Nature.</param>
/// <param name="Signer">Nom du signataire.</param>
/// <param name="Reason">Ce qui manque ou ne va pas ; null si la signature est intacte.</param>
public sealed record DriverSignature(DriverSignatureKind Kind, string? Signer = null, string? Reason = null)
{
    /// <summary>La chaîne de confiance a été contrôlée par Windows ; null là où elle ne peut pas l'être.</summary>
    public bool? IsTrusted { get; init; }

    /// <summary>DISM l'accepte sans <c>/ForceUnsigned</c>.</summary>
    public bool IsValid => Kind is DriverSignatureKind.Microsoft or DriverSignatureKind.Attestation or DriverSignatureKind.Vendor;

    /// <summary>« Microsoft (WHQL) », « Attestation », « Constructeur », « Aucune », « Abîmée ».</summary>
    public string Text => TextOf(Kind);

    public static string TextOf(DriverSignatureKind kind) => kind switch
    {
        DriverSignatureKind.Microsoft => "Microsoft (WHQL)",
        DriverSignatureKind.Attestation => "Attestation",
        DriverSignatureKind.Vendor => "Constructeur",
        DriverSignatureKind.Broken => "Abîmée",
        _ => "Aucune",
    };

    /// <summary>Ce que Windows fait d'un tel pilote sur un ordinateur à démarrage sécurisé ; null s'il l'accepte.</summary>
    public string? SecureBootEffect => Kind switch
    {
        DriverSignatureKind.Vendor => "Un pilote noyau signé par son seul constructeur n'est pas chargé quand le démarrage sécurisé est actif.",
        DriverSignatureKind.None or DriverSignatureKind.Broken => "Windows x64 ne charge pas ce pilote, sauf en mode test, que le démarrage sécurisé interdit.",
        _ => null,
    };
}

/// <summary>
/// Lit la signature des pilotes : cherche le catalogue déclaré à côté du .inf, contrôle sa signature et la présence de l'empreinte du .inf. Garde les
/// catalogues lus : plusieurs .inf partagent souvent le même.
/// </summary>
public sealed class DriverSignatureReader(IPlanInputs inputs)
{
    // « How to validate the Microsoft signature » (learn.microsoft.com) : attestation = même usage que WHQL, suivi de .1.
    private const string Whql = "1.3.6.1.4.1.311.10.3.5";
    private const string Attested = "1.3.6.1.4.1.311.10.3.5.1";
    private const string WindowsComponent = "1.3.6.1.4.1.311.10.3.6";

    private readonly Dictionary<string, (DriverCatalog? Catalog, bool? IsTrusted, bool Exists)> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Signature d'un pilote.</summary>
    public DriverSignature Read(InfDriverInfo driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        if (driver.CatalogFiles.Count == 0)
        {
            return new DriverSignature(DriverSignatureKind.None, Reason: "aucun catalogue déclaré");
        }

        var content = inputs.TryReadBytes(driver.Path);
        if (content is null)
        {
            return new DriverSignature(DriverSignatureKind.None, Reason: ".inf illisible");
        }

        // Un .inf peut nommer un catalogue par plateforme : celui qui le couvre le mieux compte.
        return driver.CatalogFiles
            .Select(c => Read(WinPath.Combine(WinPath.GetDirectoryName(driver.Path) ?? string.Empty, c), content))
            .MinBy(s => s.Kind)!;
    }

    private DriverSignature Read(string path, byte[] inf)
    {
        if (!_catalogs.TryGetValue(path, out var entry))
        {
            var bytes = inputs.TryReadBytes(path);
            var read = bytes is null ? null : DriverCatalog.Read(bytes);
            entry = _catalogs[path] = (read, read is { Problem: null, Signer: not null } ? IsTrusted(read) : null, bytes is not null);
        }

        var name = WinPath.GetFileName(path);
        if (!entry.Exists)
        {
            return new DriverSignature(DriverSignatureKind.None, Reason: $"{name} absent");
        }

        if (entry.Catalog is not { } catalog)
        {
            return new DriverSignature(DriverSignatureKind.Broken, Reason: $"{name} illisible");
        }

        var signer = catalog.Signer?.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        if (catalog.Problem is { } problem)
        {
            return new DriverSignature(catalog.Signer is null && problem.Contains("sans signature", StringComparison.Ordinal) ? DriverSignatureKind.None : DriverSignatureKind.Broken, signer, $"{name} : {problem}");
        }

        if (!catalog.Contains(inf))
        {
            return new DriverSignature(DriverSignatureKind.Broken, signer, $".inf absent de {name} ou modifié depuis");
        }

        var usages = catalog.Signer!.Extensions.OfType<X509EnhancedKeyUsageExtension>().SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>()).Select(o => o.Value).ToList();
        var kind = usages.Contains(Attested) ? DriverSignatureKind.Attestation
            : usages.Contains(Whql) || usages.Contains(WindowsComponent) ? DriverSignatureKind.Microsoft
            : DriverSignatureKind.Vendor;

        // N'importe qui peut écrire ces usages dans un certificat : seule la chaîne de Windows les prouve.
        return kind != DriverSignatureKind.Vendor && entry.IsTrusted == false
            ? new DriverSignature(DriverSignatureKind.Broken, signer, $"{name} : autorité inconnue de Windows") { IsTrusted = false }
            : new DriverSignature(kind, signer, entry.IsTrusted == false ? "autorité inconnue de Windows" : null) { IsTrusted = entry.IsTrusted };
    }

    /// <summary>Chaîne de confiance de Windows ; un certificat expiré reste bon, comme le veut l'horodatage des catalogues.</summary>
    private static bool? IsTrusted(DriverCatalog catalog)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        chain.ChainPolicy.ExtraStore.AddRange(catalog.Certificates.ToArray());
        return chain.Build(catalog.Signer!);
    }
}
