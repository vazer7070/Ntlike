using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Petits fichiers valides : certificat, police, image, stratégie, pilote d'imprimante, profil Wi-Fi.</summary>
internal static class DesktopSamples
{
    public const string PrinterInf = """
        [Version]
        Signature="$Windows NT$"
        Class=Printer
        Provider=%Contoso%
        DriverVer=01/15/2026,1.2.0.0

        [Manufacturer]
        %Contoso%=Contoso,NTamd64

        [Contoso.NTamd64]
        "Contoso Laser 4000 PCL6"=INSTALL,USBPRINT\Contoso4000
        "Contoso Laser 4000 PS"=INSTALL,USBPRINT\Contoso4000PS

        [Strings]
        Contoso="Contoso"
        """;

    public const string WifiProfile = """
        <?xml version="1.0"?>
        <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
          <name>Contoso-Invites</name>
          <SSIDConfig><SSID><name>Contoso-Invités</name></SSID></SSIDConfig>
          <connectionType>ESS</connectionType>
          <connectionMode>auto</connectionMode>
          <MSM><security>
            <authEncryption><authentication>WPA2PSK</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
            <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>bienvenue</keyMaterial></sharedKey>
          </security></MSM>
        </WLANProfile>
        """;

    /// <param name="password">Mot de passe d'un .pfx avec sa clé, ou null pour un .cer.</param>
    /// <param name="authority">Autorité qui signe ; null : certificat signé par lui-même.</param>
    public static byte[] Certificate(string name = "Contoso Root CA", string? password = null, int from = 2024, int until = 2044, bool isAuthority = false, string? authority = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256);
        if (isAuthority)
        {
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        }

        DateTimeOffset start = new(from, 1, 15, 0, 0, 0, TimeSpan.Zero), end = new(until, 1, 15, 0, 0, 0, TimeSpan.Zero);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = authority is null
            ? request.CreateSelfSigned(start, end)
            : request.Create(new X500DistinguishedName("CN=" + authority), X509SignatureGenerator.CreateForECDsa(signer), start, end, [1, 2, 3, 4]);
        return password is null ? certificate.RawData : certificate.Export(X509ContentType.Pfx, password);
    }

    /// <summary>Police réduite à sa table « name ».</summary>
    public static byte[] Font(string name)
    {
        var text = Encoding.BigEndianUnicode.GetBytes(name);
        var file = new List<byte>();
        void U16(params int[] values) => file.AddRange(values.SelectMany(v => new[] { (byte)(v >> 8), (byte)v }));
        // Répertoire : version 1.0, une table, puis trois champs non lus.
        U16(1, 0, 1, 0, 0, 0);
        file.AddRange("name"u8.ToArray());
        U16(0, 0, 0, 28, 0, 18 + text.Length);
        U16(0, 1, 18, 3, 1, 0x409, 4, text.Length, 0);
        file.AddRange(text);
        return [.. file];
    }

    /// <summary>Image BMP en dégradé.</summary>
    public static byte[] Picture(int width, int height, byte red = 0, byte green = 90, byte blue = 200)
    {
        var stride = ((width * 3) + 3) / 4 * 4;
        var file = new byte[54 + (stride * height)];
        "BM"u8.CopyTo(file);
        foreach (var (offset, value) in new[] { (2, file.Length), (10, 54), (14, 40), (18, width), (22, height), (34, stride * height) })
        {
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(offset), value);
        }

        file[26] = 1;
        file[28] = 24;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var pixel = 54 + (y * stride) + (x * 3);
                var light = (x + y) * 90 / (width + height);
                file[pixel] = (byte)Math.Min(255, blue + light);
                file[pixel + 1] = (byte)Math.Min(255, green + light);
                file[pixel + 2] = (byte)Math.Min(255, red + light);
            }
        }

        return file;
    }

    /// <summary>Fichier <c>Registry.pol</c> : clé, nom, type (1 texte, 4 nombre), donnée.</summary>
    public static byte[] Policy(params (string Key, string Name, uint Type, object Data)[] values)
    {
        var file = new List<byte>([.. "PReg"u8, 1, 0, 0, 0]);
        void Text(string text) => file.AddRange(Encoding.Unicode.GetBytes(text));
        void Number(uint value) => file.AddRange(BitConverter.GetBytes(value));
        foreach (var (key, name, type, data) in values)
        {
            var content = data is string text ? Encoding.Unicode.GetBytes(text + '\0') : BitConverter.GetBytes(Convert.ToUInt32(data, System.Globalization.CultureInfo.InvariantCulture));
            Text("[" + key + "\0;" + name + "\0;");
            Number(type);
            Text(";");
            Number((uint)content.Length);
            Text(";");
            file.AddRange(content);
            Text("]");
        }

        return [.. file];
    }
}
