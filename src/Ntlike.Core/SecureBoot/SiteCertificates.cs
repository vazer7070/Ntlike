using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Ntlike.Core.SecureBoot;

/// <summary>Certificats de Secure Boot d'un site : PK, KEK ou db à lui, dans un fichier .cer, .der, .pem, .esl ou .auth.</summary>
public static class SiteCertificates
{
    /// <summary>Lit les certificats d'un fichier.</summary>
    /// <exception cref="InvalidDataException">Le fichier ne contient aucun certificat.</exception>
    /// <exception cref="IOException">Lecture impossible.</exception>
    public static IReadOnlyList<X509Certificate2> Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Read(File.ReadAllBytes(path), Path.GetFileName(path));
    }

    /// <inheritdoc cref="Read(string)"/>
    /// <param name="content">Contenu du fichier.</param>
    /// <param name="name">Nom affiché.</param>
    public static IReadOnlyList<X509Certificate2> Read(byte[] content, string name)
    {
        ArgumentNullException.ThrowIfNull(content);
        try
        {
            if (content.AsSpan().IndexOf("-----BEGIN CERTIFICATE-----"u8) >= 0)
            {
                var pem = new X509Certificate2Collection();
                pem.ImportFromPem(System.Text.Encoding.UTF8.GetString(content));
                return [.. pem];
            }

            return content is [0x30, ..] ? [X509CertificateLoader.LoadCertificate(content)]
                : SignatureDatabase.Read(content).Certificates is { Count: > 0 } found ? found
                : throw new InvalidDataException();
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException)
        {
            throw new InvalidDataException($"{name} : aucun certificat.", ex);
        }
    }
}
