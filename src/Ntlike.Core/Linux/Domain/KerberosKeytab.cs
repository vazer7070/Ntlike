using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Core.Linux.Domain;

/// <summary>Clé d'un compte dans un fichier de clés.</summary>
/// <param name="Principal">Nom sans le domaine (<c>POSTE$</c>, <c>host/poste.exemple.local</c>).</param>
/// <param name="Realm">Domaine Kerberos (<c>EXEMPLE.LOCAL</c>).</param>
/// <param name="Version">Version de la clé.</param>
/// <param name="Encryption">Chiffrement : 17 = AES-128, 18 = AES-256.</param>
/// <param name="Key">Clé.</param>
public sealed record KerberosKey(string Principal, string Realm, int Version, int Encryption, byte[] Key)
{
    /// <summary>Sans la clé.</summary>
    public override string ToString() => $"{Principal}@{Realm} ({Encryption})";
}

/// <summary>Fichier de clés Kerberos (<c>/etc/krb5.keytab</c>, format 5.2 de MIT) et clés AES d'un compte d'ordinateur.</summary>
public static class KerberosKeytab
{
    /// <summary>Taille maximale lue.</summary>
    public const int MaxFileSizeBytes = 1024 * 1024;

    private const int Aes128 = 17;
    private const int Aes256 = 18;
    private const int Iterations = 4096;

    /// <summary>« kerberos » étendu à 128 bits (RFC 3961) : constante de dérivation des clés AES.</summary>
    private static ReadOnlySpan<byte> Constant => [0x6b, 0x65, 0x72, 0x62, 0x65, 0x72, 0x6f, 0x73, 0x7b, 0x9b, 0x5b, 0x2b, 0x93, 0x13, 0x2b, 0x93];

    /// <summary>Le contenu commence comme un fichier de clés.</summary>
    public static bool IsKeytab(ReadOnlySpan<byte> bytes) => bytes is [0x05, 0x01 or 0x02, ..];

    /// <summary>Clés d'un fichier ; null s'il est tronqué ou d'un autre format.</summary>
    public static IReadOnlyList<KerberosKey>? Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes is not [0x05, 0x02, ..])
        {
            return null;
        }

        var keys = new List<KerberosKey>();
        var rest = bytes[2..];
        while (rest.Length >= 4)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(rest);
            rest = rest[4..];
            if (size == 0)
            {
                break;
            }

            // Une taille négative est la place laissée par une clé retirée.
            if (size == int.MinValue || Math.Abs(size) > rest.Length)
            {
                return null;
            }

            if (size > 0)
            {
                if (Entry(rest[..size]) is not { } key)
                {
                    return null;
                }

                keys.Add(key);
            }

            rest = rest[Math.Abs(size)..];
        }

        return keys;
    }

    /// <summary>Contenu d'un fichier de clés.</summary>
    public static byte[] Write(IEnumerable<KerberosKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        using var stream = new MemoryStream();
        stream.Write([0x05, 0x02]);
        foreach (var key in keys)
        {
            using var entry = new MemoryStream();
            var parts = key.Principal.Split('/');
            Short(entry, parts.Length);
            Text(entry, key.Realm);
            foreach (var part in parts)
            {
                Text(entry, part);
            }

            Integer(entry, 1);
            Integer(entry, 0);
            entry.WriteByte((byte)key.Version);
            Short(entry, key.Encryption);
            Short(entry, key.Key.Length);
            entry.Write(key.Key);
            Integer(entry, key.Version);
            Integer(stream, (int)entry.Length);
            entry.WriteTo(stream);
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Fichier de clés d'un ordinateur dont le mot de passe est connu. Sa version de clé ne compte pas pour s'annoncer au domaine ; elle est
    /// corrigée quand le poste renouvelle son mot de passe.
    /// </summary>
    /// <param name="computer">Nom du compte, sans « $ ».</param>
    /// <param name="domain">Nom DNS du domaine.</param>
    /// <param name="password">Mot de passe, tel que l'annuaire l'a reçu.</param>
    public static byte[] ForComputer(string computer, string domain, string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(computer);
        ArgumentException.ThrowIfNullOrEmpty(domain);
        ArgumentNullException.ThrowIfNull(password);
        var realm = domain.ToUpperInvariant();
        var name = computer.ToUpperInvariant();
        var full = $"{computer.ToLowerInvariant()}.{domain.ToLowerInvariant()}";
        var salt = $"{realm}host{full}";
        List<(int Type, byte[] Key)> keys = [(Aes256, StringToKey(Aes256, password, salt)), (Aes128, StringToKey(Aes128, password, salt))];
        return Write(
            from principal in new[] { name + "$", "host/" + name, "host/" + full }
            from key in keys
            select new KerberosKey(principal, realm, 2, key.Type, key.Key));
    }

    /// <summary>Clé AES d'un mot de passe (RFC 3962). Un demi-caractère UTF-16 isolé devient U+FFFD, comme dans l'annuaire.</summary>
    internal static byte[] StringToKey(int encryption, string password, string salt, int iterations = Iterations)
    {
        var size = encryption == Aes256 ? 32 : 16;
        using var aes = Aes.Create();
        aes.Key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), Encoding.UTF8.GetBytes(salt), iterations, HashAlgorithmName.SHA1, size);
        var key = new byte[size];
        var block = Constant.ToArray();
        for (var i = 0; i < size; i += 16)
        {
            block = aes.EncryptEcb(block, PaddingMode.None);
            block.CopyTo(key, i);
        }

        return key;
    }

    private static KerberosKey? Entry(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes);
        var count = reader.Short();
        var realm = reader.Text();
        var parts = new List<string?>();
        for (var i = 0; i < count && !reader.Failed; i++)
        {
            parts.Add(reader.Text());
        }

        reader.Skip(8);
        var version = reader.Byte();
        var encryption = reader.Short();
        var key = reader.Bytes(reader.Short());
        if (reader.Failed || count == 0)
        {
            return null;
        }

        // La version complète est facultative, à la fin.
        if (reader.Left >= 4 && reader.Integer() is var full and not 0)
        {
            version = full;
        }

        return new KerberosKey(string.Join('/', parts), realm, version, encryption, key.ToArray());
    }

    private static void Short(MemoryStream stream, int value) => stream.Write([(byte)(value >> 8), (byte)value]);

    private static void Integer(MemoryStream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void Text(MemoryStream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Short(stream, bytes.Length);
        stream.Write(bytes);
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _rest = bytes;

        public bool Failed { get; private set; }

        public readonly int Left => _rest.Length;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (Failed || count > _rest.Length)
            {
                Failed = true;
                return [];
            }

            var bytes = _rest[..count];
            _rest = _rest[count..];
            return bytes;
        }

        public void Skip(int count) => Bytes(count);

        public int Byte() => Bytes(1) is [var value] ? value : 0;

        public int Short() => Bytes(2) is { Length: 2 } value ? BinaryPrimitives.ReadUInt16BigEndian(value) : 0;

        public int Integer() => Bytes(4) is { Length: 4 } value ? BinaryPrimitives.ReadInt32BigEndian(value) : 0;

        public string Text() => Encoding.UTF8.GetString(Bytes(Short()));
    }
}
