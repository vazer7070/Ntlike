using System.Diagnostics.CodeAnalysis;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Épinglage de l'autorité de certification racine de FOG par son empreinte SHA-256 (FOG Configuration → Certificates,
/// ligne Root). Le nom du serveur reste vérifié ; seule la confiance dans la racine est remplacée par l'empreinte.
/// </summary>
public static class FogCertificatePinning
{
    /// <summary>Normalise une empreinte SHA-256 (séparateurs <c>:</c>, <c>-</c> et espaces ignorés) en 64 chiffres hexadécimaux minuscules.</summary>
    public static bool TryNormalizeFingerprint(string? value, [NotNullWhen(true)] out string? fingerprint)
    {
        fingerprint = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var text = value.Trim();
        if (text.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            text = text["sha256:".Length..];
        }

        var hex = new string(text.Where(c => c is not (':' or '-' or ' ')).ToArray());
        if (hex.Length != 64 || !hex.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        fingerprint = hex.ToLowerInvariant();
        return true;
    }

    /// <summary>Normalise une empreinte ou lève <see cref="FormatException"/>.</summary>
    public static string NormalizeFingerprint(string value) =>
        TryNormalizeFingerprint(value, out var fingerprint)
            ? fingerprint
            : throw new FormatException("Empreinte SHA-256 invalide : 64 chiffres hexadécimaux attendus (séparateurs « : » acceptés).");

    /// <summary>Empreinte SHA-256 (hexadécimal minuscule) d'un certificat encodé en DER.</summary>
    public static string ComputeFingerprint(ReadOnlySpan<byte> derCertificate) => Convert.ToHexStringLower(SHA256.HashData(derCertificate));

    /// <summary>Empreinte SHA-256 (hexadécimal minuscule) d'un certificat.</summary>
    public static string ComputeFingerprint(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return ComputeFingerprint(certificate.RawData);
    }

    /// <summary>Comparaison à temps constant de deux empreintes (formes acceptées par <see cref="TryNormalizeFingerprint"/>).</summary>
    public static bool FingerprintsEqual(string? a, string? b)
    {
        if (!TryNormalizeFingerprint(a, out var left) || !TryNormalizeFingerprint(b, out var right))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(left), Convert.FromHexString(right));
    }

    /// <summary>Indique si le certificat a l'empreinte attendue.</summary>
    public static bool MatchesFingerprint(X509Certificate2 certificate, string fingerprint) =>
        FingerprintsEqual(ComputeFingerprint(certificate), fingerprint);

    /// <summary>
    /// Décision de validation (fonction pure) : refuse un certificat absent ou dont le nom ne correspond pas, puis accepte
    /// si la chaîne construite avec <paramref name="pinnedRoot"/> comme seule racine de confiance aboutit à cette racine,
    /// ou, sans racine connue, si un élément de la chaîne présentée a l'empreinte épinglée et la chaîne y aboutit.
    /// </summary>
    /// <param name="certificate">Certificat présenté par le serveur.</param>
    /// <param name="presentedChain">Certificats intermédiaires présentés (ou chaîne construite par le système).</param>
    /// <param name="errors">Erreurs constatées par la pile TLS.</param>
    /// <param name="fingerprint">Empreinte SHA-256 épinglée.</param>
    /// <param name="pinnedRoot">Certificat de la racine épinglée (vérifié au préalable), si disponible.</param>
    public static bool Validate(
        X509Certificate2? certificate,
        IEnumerable<X509Certificate2>? presentedChain,
        SslPolicyErrors errors,
        string fingerprint,
        X509Certificate2? pinnedRoot = null)
    {
        if (certificate is null || !TryNormalizeFingerprint(fingerprint, out var pin))
        {
            return false;
        }

        if ((errors & (SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateNotAvailable)) != 0)
        {
            return false;
        }

        var intermediates = (presentedChain ?? []).Where(c => c is not null).ToList();
        var root = pinnedRoot;
        if (root is not null && !MatchesFingerprint(root, pin))
        {
            return false;
        }

        if (root is null)
        {
            if (MatchesFingerprint(certificate, pin))
            {
                // Certificat autosigné épinglé directement.
                return IsSelfSigned(certificate) && ChainsTo(certificate, [], certificate);
            }

            root = intermediates.FirstOrDefault(c => MatchesFingerprint(c, pin));
            if (root is null)
            {
                return false;
            }
        }

        return ChainsTo(certificate, intermediates, root);
    }

    /// <summary>Rappel de validation pour <see cref="SocketsHttpHandler"/> (<c>SslOptions.RemoteCertificateValidationCallback</c>).</summary>
    public static RemoteCertificateValidationCallback CreateCallback(string fingerprint, X509Certificate2? pinnedRoot = null)
    {
        var pin = NormalizeFingerprint(fingerprint);
        return (sender, certificate, chain, errors) =>
        {
            errors = CompleteNameCheck(sender, certificate, errors);
            using var leaf = certificate is null ? null : new X509Certificate2(certificate);
            var presented = chain?.ChainElements.Select(e => e.Certificate).Skip(1).ToList() ?? [];
            if (chain is not null)
            {
                presented.AddRange(chain.ChainPolicy.ExtraStore);
            }

            return Validate(leaf, presented, errors, pin, pinnedRoot);
        };
    }

    /// <summary>
    /// Ajoute <see cref="SslPolicyErrors.RemoteCertificateNameMismatch"/> quand le nom ne correspond pas et que la pile TLS ne l'a pas dit :
    /// Windows ne contrôle pas le nom d'un certificat dont la chaîne est incomplète, le cas d'une autorité épinglée.
    /// </summary>
    internal static SslPolicyErrors CompleteNameCheck(object sender, X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (certificate is null || (sender as SslStream)?.TargetHostName is not { Length: > 0 } host)
        {
            return errors;
        }

        using var leaf = new X509Certificate2(certificate);
        return CompleteNameCheck(leaf, host, errors);
    }

    /// <inheritdoc cref="CompleteNameCheck(object, X509Certificate?, SslPolicyErrors)"/>
    internal static SslPolicyErrors CompleteNameCheck(X509Certificate2 certificate, string host, SslPolicyErrors errors)
    {
        const SslPolicyErrors name = SslPolicyErrors.RemoteCertificateNameMismatch;
        if (errors == SslPolicyErrors.None || errors.HasFlag(name))
        {
            return errors;
        }

        try
        {
            return certificate.MatchesHostname(host) ? errors : errors | name;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            // Nom du serveur ou liste des noms du certificat illisibles : rien ne prouve que c'est le bon serveur.
            return errors | name;
        }
    }

    /// <summary>Charge un certificat PEM ou DER (contenu d'un fichier <c>ca.cert.pem</c> / <c>ca.cert.der</c>).</summary>
    public static X509Certificate2 LoadCertificate(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = System.Text.Encoding.ASCII.GetString(content);
        if (text.Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal))
        {
            return X509Certificate2.CreateFromPem(text);
        }

        return X509CertificateLoader.LoadCertificate(content);
    }

    private static bool IsSelfSigned(X509Certificate2 certificate) =>
        certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData);

    private static bool ChainsTo(X509Certificate2 leaf, IReadOnlyList<X509Certificate2> intermediates, X509Certificate2 root)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        foreach (var intermediate in intermediates)
        {
            if (!intermediate.RawData.AsSpan().SequenceEqual(root.RawData))
            {
                chain.ChainPolicy.ExtraStore.Add(intermediate);
            }
        }

        if (!chain.Build(leaf))
        {
            return false;
        }

        var last = chain.ChainElements[^1].Certificate;
        return last.RawData.AsSpan().SequenceEqual(root.RawData);
    }
}
