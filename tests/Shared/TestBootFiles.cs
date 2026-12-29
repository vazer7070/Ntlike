using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Ntlike.Tests.Shared;

/// <summary>Autorité d'essai et ce qu'elle signe.</summary>
internal sealed class TestBootAuthority
{
    private readonly RSA _key = RSA.Create(2048);
    private readonly X509Certificate2 _signer;

    public TestBootAuthority(string name)
    {
        var request = Request(name, _key);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var full = request.CreateSelfSigned(From, To);
        Certificate = X509CertificateLoader.LoadCertificate(full.RawData);
        SignerKey = RSA.Create(2048);
        _signer = Request(name + " Signer", SignerKey)
            .Create(request.SubjectName, X509SignatureGenerator.CreateForRSA(_key, RSASignaturePadding.Pkcs1), From, To, RandomNumberGenerator.GetBytes(8));
    }

    /// <summary>Certificat de l'autorité, sans sa clé.</summary>
    public X509Certificate2 Certificate { get; }

    private RSA SignerKey { get; }

    /// <summary>Dates passées : comme les certificats de 2011, elles ne doivent pas compter.</summary>
    private static DateTimeOffset From => new(2011, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset To => new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Message PKCS#7 d'une empreinte Authenticode.</summary>
    public byte[] Sign(byte[] hash)
    {
        var content = new AsnWriter(AsnEncodingRules.DER);
        using (content.PushSequence())
        {
            using (content.PushSequence())
            {
                content.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.15");
                using (content.PushSequence())
                {
                    content.WriteBitString([]);
                }
            }

            using (content.PushSequence())
            {
                Algorithm(content);
                content.WriteOctetString(hash);
            }
        }

        var encoded = content.Encode();
        AsnDecoder.ReadEncodedValue(encoded, AsnEncodingRules.DER, out var offset, out var length, out _);
        var attributes = new AsnWriter(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            Attribute(attributes, "1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.4"));
            Attribute(attributes, "1.2.840.113549.1.9.4", w => w.WriteOctetString(SHA256.HashData(encoded.AsSpan(offset, length))));
        }

        var signed = attributes.Encode();
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (writer.PushSequence(Context(0)))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf())
                {
                    Algorithm(writer);
                }

                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.4");
                    using (writer.PushSequence(Context(0)))
                    {
                        writer.WriteEncodedValue(encoded);
                    }
                }

                using (writer.PushSetOf(Context(0)))
                {
                    writer.WriteEncodedValue(_signer.RawData);
                    writer.WriteEncodedValue(Certificate.RawData);
                }

                using (writer.PushSetOf())
                using (writer.PushSequence())
                {
                    writer.WriteInteger(1);
                    using (writer.PushSequence())
                    {
                        writer.WriteEncodedValue(_signer.IssuerName.RawData);
                        writer.WriteInteger(_signer.SerialNumberBytes.Span);
                    }

                    Algorithm(writer);
                    signed[0] = 0xA0;
                    writer.WriteEncodedValue(signed);
                    signed[0] = 0x31;
                    using (writer.PushSequence())
                    {
                        writer.WriteObjectIdentifier("1.2.840.113549.1.1.1");
                        writer.WriteNull();
                    }

                    writer.WriteOctetString(SignerKey.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                }
            }
        }

        return writer.Encode();
    }

    private static CertificateRequest Request(string name, RSA key) =>
        new($"CN={name}, O=NTLike", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

    private static Asn1Tag Context(int number) => new(TagClass.ContextSpecific, number, isConstructed: true);

    private static void Algorithm(AsnWriter writer)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("2.16.840.1.101.3.4.2.1");
            writer.WriteNull();
        }
    }

    private static void Attribute(AsnWriter writer, string oid, Action<AsnWriter> value)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSetOf())
            {
                value(writer);
            }
        }
    }
}

/// <summary>Programme EFI d'essai, signé comme signtool et sbsign le font.</summary>
internal sealed class TestBootFile
{
    private const int HeadersSize = 0x400;
    private const int PeOffset = 0x80;
    private const int Optional = PeOffset + 24;
    private const int CertificateEntry = Optional + 112 + 32;

    private readonly List<(string Name, byte[] Data)> _sections = [(".text", "\u00C3NTLike"u8.ToArray())];
    private readonly List<TestBootAuthority> _signers = [];

    public ushort Machine { get; init; } = 0x8664;

    public ushort Subsystem { get; init; } = 10;

    public TestBootFile Text(string content) => Section(".data", Encoding.UTF8.GetBytes(content));

    public TestBootFile Sbat(params (string Component, int Generation)[] entries) =>
        Section(".sbat", Encoding.UTF8.GetBytes(string.Concat(entries.Prepend(("sbat", 1)).Select(e => $"{e.Item1},{e.Item2},NTLike,{e.Item1},1,https://localhost/\n"))));

    /// <summary>Certificat que le shim accepte.</summary>
    public TestBootFile Vendor(X509Certificate2 certificate)
    {
        var data = new byte[16 + certificate.RawData.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, certificate.RawData.Length);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 16);
        certificate.RawData.CopyTo(data, 16);
        return Section(".vendor_cert", data);
    }

    /// <summary>SVN d'un gestionnaire de démarrage de Windows.</summary>
    public TestBootFile SecurityVersion(ushort major, ushort minor)
    {
        const string Name = "BOOTMGRSECURITYVERSIONNUMBER";
        var address = Address(_sections.Count);
        var data = new byte[0x100];
        Entry(0x00, isNamed: false, 10, 0x18 | 0x8000_0000);
        Entry(0x18, isNamed: true, 0x80 | 0x8000_0000, 0x30 | 0x8000_0000);
        Entry(0x30, isNamed: false, 0x409, 0x48);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x48), address + 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x4C), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x60), minor);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x62), major);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x80), (ushort)Name.Length);
        Encoding.Unicode.GetBytes(Name).CopyTo(data, 0x82);
        return Section(".rsrc", data);

        void Entry(int at, bool isNamed, uint id, uint target)
        {
            data[at + (isNamed ? 12 : 14)] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 16), id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 20), target);
        }
    }

    /// <summary>Ressource de version qui ne porte que le nom d'origine.</summary>
    public TestBootFile OriginalName(string name)
    {
        var address = Address(_sections.Count);
        var data = new byte[0x200];
        const int At = 0x60;
        foreach (var (at, id, target) in new[] { (0x00, 16u, 0x18 | 0x8000_0000), (0x18, 1u, 0x30 | 0x8000_0000), (0x30, 0x409u, 0x48u) })
        {
            data[at + 14] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 16), id);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at + 20), target);
        }

        // String : taille, taille de la valeur, type, clé, alignement, valeur.
        var key = Encoding.Unicode.GetBytes("OriginalFilename\0");
        var value = (At + 6 + key.Length + 3) & ~3;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x48), address + At);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x4C), (uint)(value - At + ((name.Length + 1) * 2)));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(At + 2), (ushort)(name.Length + 1));
        key.CopyTo(data, At + 6);
        Encoding.Unicode.GetBytes(name).CopyTo(data, value);
        return Section(".rsrc", data);
    }

    public TestBootFile SignedBy(params TestBootAuthority[] authorities)
    {
        _signers.AddRange(authorities);
        return this;
    }

    public byte[] ToArray()
    {
        var file = new List<byte>(new byte[HeadersSize]);
        var headers = new byte[HeadersSize];
        "MZ"u8.CopyTo(headers);
        headers[0x3C] = PeOffset;
        "PE\0\0"u8.CopyTo(headers.AsSpan(PeOffset));
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(PeOffset + 4), Machine);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(PeOffset + 6), (ushort)_sections.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(PeOffset + 20), 240);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(PeOffset + 22), 0x22);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(Optional), 0x20B);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 16), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 32), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 36), 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 56), Address(_sections.Count));
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 60), HeadersSize);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 64), 0x12345678);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(Optional + 68), Subsystem);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 108), 16);
        var names = new List<byte>(new byte[4]);
        for (var i = 0; i < _sections.Count; i++)
        {
            var (name, data) = _sections[i];
            var at = Optional + 240 + (i * 40);
            var shown = name;
            if (name.Length > 8)
            {
                shown = $"/{names.Count}";
                names.AddRange(Encoding.ASCII.GetBytes(name + "\0"));
            }

            Encoding.ASCII.GetBytes(shown).CopyTo(headers, at);
            BinaryPrimitives.WriteInt32LittleEndian(headers.AsSpan(at + 8), data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(at + 12), Address(i));
            BinaryPrimitives.WriteInt32LittleEndian(headers.AsSpan(at + 16), (data.Length + 0x1FF) & ~0x1FF);
            BinaryPrimitives.WriteInt32LittleEndian(headers.AsSpan(at + 20), file.Count);
            if (name == ".rsrc")
            {
                BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(Optional + 112 + 16), Address(i));
                BinaryPrimitives.WriteInt32LittleEndian(headers.AsSpan(Optional + 112 + 20), data.Length);
            }

            file.AddRange(data);
            file.AddRange(new byte[(0x200 - (data.Length % 0x200)) % 0x200]);
        }

        // Table des noms longs, après les sections comme dans shim.
        BinaryPrimitives.WriteInt32LittleEndian(headers.AsSpan(PeOffset + 12), file.Count);
        file.AddRange(names);
        file.AddRange(new byte[(8 - (file.Count % 8)) % 8]);
        var content = file.ToArray();
        headers.CopyTo(content, 0);
        if (_signers.Count == 0)
        {
            return content;
        }

        // Empreinte Authenticode : sans la somme de contrôle ni l'emplacement des signatures.
        var hash = SHA256.HashData([.. content[..(Optional + 64)], .. content[(Optional + 68)..CertificateEntry], .. content[(CertificateEntry + 8)..]]);
        var table = new List<byte>();
        foreach (var signer in _signers)
        {
            var message = signer.Sign(hash);
            var entry = new byte[(8 + message.Length + 7) & ~7];
            BinaryPrimitives.WriteInt32LittleEndian(entry, 8 + message.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(4), 0x200);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(6), 2);
            message.CopyTo(entry, 8);
            table.AddRange(entry);
        }

        BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(CertificateEntry), content.Length);
        BinaryPrimitives.WriteInt32LittleEndian(content.AsSpan(CertificateEntry + 4), table.Count);
        return [.. content, .. table];
    }

    private static uint Address(int section) => 0x1000 * ((uint)section + 1);

    private TestBootFile Section(string name, byte[] data)
    {
        _sections.Add((name, data));
        return this;
    }
}

/// <summary>Listes EFI_SIGNATURE_LIST d'essai.</summary>
internal static class TestSignatureList
{
    private static readonly Guid Owner = new("77fa9abd-0359-4d32-bd60-28f4e78f784b");

    public static byte[] Certificates(params X509Certificate2[] certificates) =>
        [.. certificates.SelectMany(c => List(new Guid("a5c059a1-94e4-4aa7-87b5-ab155c2bf072"), c.RawData))];

    public static byte[] Hashes(params byte[][] hashes) => List(new Guid("c1c41626-504c-4092-aca9-41f936934328"), hashes);

    /// <summary>Entrée d'un SVN de dbx, qui a la forme d'une empreinte.</summary>
    public static byte[] SecurityVersion(Guid application, ushort major, ushort minor)
    {
        var data = new byte[32];
        data[0] = 1;
        application.ToByteArray().CopyTo(data, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(17), minor);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(19), major);
        return data;
    }

    private static byte[] List(Guid type, params byte[][] items)
    {
        var data = new List<byte>(type.ToByteArray());
        var size = 16 + items[0].Length;
        data.AddRange(BitConverter.GetBytes(28 + (size * items.Length)));
        data.AddRange(BitConverter.GetBytes(0));
        data.AddRange(BitConverter.GetBytes(size));
        foreach (var item in items)
        {
            data.AddRange(Owner.ToByteArray());
            data.AddRange(item);
        }

        return [.. data];
    }
}

/// <summary>Image FAT12 d'un seul fichier <c>EFI/BOOT/…</c>, comme efisys.bin.</summary>
internal static class TestFat
{
    private const int Sector = 512;

    private const int Fats = 9;

    private const int Data = 1 + (2 * Fats) + 14;

    public static byte[] Image(string name, byte[] content)
    {
        var image = new byte[2880 * Sector];
        var boot = image.AsSpan();
        new byte[] { 0xEB, 0x3C, 0x90 }.CopyTo(boot);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[11..], Sector);
        boot[13] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[14..], 1);
        boot[16] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[17..], 224);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[19..], 2880);
        boot[21] = 0xF0;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[22..], Fats);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[510..], 0xAA55);

        var last = 3 + ((content.Length + Sector - 1) / Sector);
        for (var cluster = 0; cluster <= last; cluster++)
        {
            var next = cluster < 4 || cluster == last ? 0xFFF : cluster + 1;
            for (var copy = 0; copy < 2; copy++)
            {
                var at = ((1 + (copy * Fats)) * Sector) + cluster + (cluster / 2);
                var value = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(at));
                BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at), (ushort)(value | (cluster % 2 == 0 ? next : next << 4)));
            }
        }

        Entry((1 + (2 * Fats)) * Sector, "EFI", 0x10, 2, 0);
        Entry(Data * Sector, "BOOT", 0x10, 3, 0);
        Entry((Data + 1) * Sector, name, 0x20, 4, content.Length);
        content.CopyTo(image, (Data + 2) * Sector);
        return image;

        void Entry(int at, string text, byte attributes, ushort cluster, int size)
        {
            var parts = text.ToUpperInvariant().Split('.');
            Encoding.ASCII.GetBytes(parts[0].PadRight(8) + (parts.Length > 1 ? parts[1] : string.Empty).PadRight(3)).CopyTo(image, at);
            image[at + 11] = attributes;
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at + 26), cluster);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(at + 28), size);
        }
    }
}
