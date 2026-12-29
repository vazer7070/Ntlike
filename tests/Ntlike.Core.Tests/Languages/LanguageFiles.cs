using System.Formats.Asn1;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Tests.Drivers;

namespace Ntlike.Core.Tests.Languages;

/// <summary>Fichiers de langue des essais, sous les noms des supports de Microsoft.</summary>
internal static class LanguageFiles
{
    public const string Token = "~31bf3856ad364e35~amd64~~.cab";

    /// <summary>ISO UDF de 960 Ko fait avec genisoimage : modules, composants et fonctionnalités aux noms réels, contenus factices.</summary>
    public static string WriteIso(string directory)
    {
        var path = Path.Combine(directory, "26100.1.240331-1435.ge_release_amd64fre_CLIENT_LOF_PACKAGES_OEM.iso");
        using var source = new GZipStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "TestData", "Languages", "lof.iso.gz")), CompressionMode.Decompress);
        using var target = File.Create(path);
        source.CopyTo(target);
        return path;
    }

    public static string Pack(string tag, string kind = "Client", string architecture = "x64") => $"Microsoft-Windows-{kind}-Language-Pack_{architecture}_{tag.ToLowerInvariant()}.cab";

    public static string Feature(string kind, string tag) => $"Microsoft-Windows-LanguageFeatures-{kind}-{tag.ToLowerInvariant()}-Package{Token}";

    /// <summary>Contenu habituel d'un ISO de langues, pour ces langues.</summary>
    public static string[] Media(params string[] tags) =>
    [
        .. tags.SelectMany(t => new[]
        {
            @"LanguagesAndOptionalFeatures\" + Pack(t),
            @"LanguagesAndOptionalFeatures\" + Feature("Basic", t),
            @"LanguagesAndOptionalFeatures\" + Feature("OCR", t),
            @"LanguagesAndOptionalFeatures\" + Feature("Handwriting", t),
            @"LanguagesAndOptionalFeatures\" + Feature("TextToSpeech", t),
            @"LanguagesAndOptionalFeatures\" + Feature("Speech", t),
            $@"Windows Preinstallation Environment\x64\WinPE_OCs\{t.ToLowerInvariant()}\lp.cab",
        }),
        @"LanguagesAndOptionalFeatures\OpenSSH-Server-Package" + Token,
    ];

    /// <summary>Cabinet minimal avec la zone réservée d'une signature Authenticode, signé par ce certificat.</summary>
    public static byte[] SignedCab(X509Certificate2? certificate, int payload = 3000)
    {
        const int Header = 60;
        var file = new byte[Header + payload];
        Random.Shared.NextBytes(file.AsSpan(Header));
        "MSCF"u8.CopyTo(file);
        BitConverter.TryWriteBytes(file.AsSpan(8), file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(16), Header);
        file[24] = 3;
        file[25] = 1;
        BitConverter.TryWriteBytes(file.AsSpan(26), (ushort)1);
        BitConverter.TryWriteBytes(file.AsSpan(28), (ushort)1);
        if (certificate is null)
        {
            return file;
        }

        BitConverter.TryWriteBytes(file.AsSpan(30), (ushort)4);
        BitConverter.TryWriteBytes(file.AsSpan(36), (ushort)20);
        BitConverter.TryWriteBytes(file.AsSpan(40), 0x00100000);
        var digest = SHA256.HashData([.. file[..4], .. file[8..34], .. file[56..]]);
        var signature = TestCatalog.Sign(certificate, Indirect(digest), "1.3.6.1.4.1.311.2.1.4");
        BitConverter.TryWriteBytes(file.AsSpan(44), file.Length);
        BitConverter.TryWriteBytes(file.AsSpan(48), signature.Length);
        return [.. file, .. signature];
    }

    private static byte[] Indirect(byte[] digest)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.25");
            }

            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
                    writer.WriteNull();
                }

                writer.WriteOctetString(digest);
            }
        }

        return writer.Encode();
    }
}
