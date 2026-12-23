using System.Buffers.Binary;
using System.Text;

namespace Ntlike.Core.Linux.Domain;

/// <summary>
/// Compte d'ordinateur créé par <c>djoin /provision</c> : ce qu'un poste Linux en emploie. Le contenu décrit par Microsoft (« offline domain
/// join », <c>ODJ_PROVISION_DATA</c>) est sérialisé par NDR.
/// </summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre pas le mot de passe.</remarks>
public sealed class OfflineJoinAccount
{
    private const int Windows7Format = 1;

    private OfflineJoinAccount(string domain, string? netbiosDomain, string computer, string password) =>
        (Domain, NetbiosDomain, Computer, Password) = (domain, netbiosDomain, computer, password);

    /// <summary>Nom DNS du domaine.</summary>
    public string Domain { get; }

    /// <summary>Nom court du domaine.</summary>
    public string? NetbiosDomain { get; }

    /// <summary>Nom de l'ordinateur.</summary>
    public string Computer { get; }

    /// <summary>Mot de passe du compte de l'ordinateur.</summary>
    public string Password { get; }

    public override string ToString() => $"{Computer} ({Domain})";

    /// <summary>Lit un blob en base64 normalisé (<see cref="Core.Domain.OfflineDomainBlob"/>) ; null si son contenu n'est pas celui de djoin.</summary>
    public static OfflineJoinAccount? Read(string? blob)
    {
        if (string.IsNullOrEmpty(blob))
        {
            return null;
        }

        var bytes = new byte[(blob.Length * 3 / 4) + 3];
        if (!Convert.TryFromBase64String(blob, bytes, out var length))
        {
            return null;
        }

        // ODJ_PROVISION_DATA : version, nombre de parties, puis pour chacune son format, sa taille et son contenu.
        var outer = new Ndr(bytes.AsSpan(0, length));
        outer.Header();
        outer.Integer();
        var count = outer.Integer();
        outer.Integer();
        outer.Integer();
        if (outer.Failed || count is < 1 or > 64)
        {
            return null;
        }

        var parts = new List<(int Format, bool Present)>();
        for (var i = 0; i < count; i++)
        {
            var format = outer.Integer();
            outer.Integer();
            parts.Add((format, outer.Integer() != 0));
        }

        foreach (var (format, present) in parts)
        {
            if (!present)
            {
                continue;
            }

            var content = outer.Bytes(outer.Integer());
            if (outer.Failed)
            {
                return null;
            }

            if (format == Windows7Format)
            {
                return Account(content);
            }
        }

        return null;
    }

    /// <summary>ODJ_WIN7BLOB : les pointeurs d'abord, puis les textes dans le même ordre.</summary>
    private static OfflineJoinAccount? Account(ReadOnlySpan<byte> bytes)
    {
        var reader = new Ndr(bytes);
        reader.Header();
        var pointers = (Domain: reader.Integer(), Computer: reader.Integer(), Password: reader.Integer());
        int Name(ref Ndr ndr)
        {
            ndr.Integer();
            return ndr.Integer();
        }

        var netbios = Name(ref reader);
        var dns = Name(ref reader);
        Name(ref reader);
        reader.Bytes(16);
        reader.Integer();

        // DOMAIN_CONTROLLER_INFO (trois pointeurs et entier, GUID, quatre valeurs), puis les options.
        reader.Bytes((3 * 4) + 16 + (5 * 4) + 4);
        var given = pointers.Domain == 0 ? null : reader.Text();
        var computer = pointers.Computer == 0 ? null : reader.Text();
        var password = pointers.Password == 0 ? null : reader.Text();
        var netbiosName = netbios == 0 ? null : reader.Text();
        var dnsName = dns == 0 ? null : reader.Text();
        var domain = string.IsNullOrEmpty(dnsName) ? given : dnsName;
        return reader.Failed || string.IsNullOrEmpty(domain) || string.IsNullOrEmpty(computer) || password is null
            ? null
            : new OfflineJoinAccount(domain.TrimEnd('.'), string.IsNullOrEmpty(netbiosName) ? null : netbiosName, computer.TrimEnd('$'), password);
    }

    private ref struct Ndr(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _position;

        public bool Failed { get; private set; }

        /// <summary>En-tête de sérialisation (16 octets), puis le pointeur vers la structure.</summary>
        public void Header()
        {
            if (Bytes(16) is not [0x01, 0x10, ..])
            {
                Failed = true;
            }

            Integer();
        }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (Failed || count < 0 || count > _bytes.Length - _position)
            {
                Failed = true;
                return [];
            }

            var bytes = _bytes.Slice(_position, count);
            _position += count;
            return bytes;
        }

        /// <summary>Entier de 32 bits, aligné.</summary>
        public int Integer()
        {
            Bytes(-_position & 3);
            return Bytes(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadInt32LittleEndian(bytes) : 0;
        }

        /// <summary>Texte : taille réservée, décalage, longueur en caractères, UTF-16.</summary>
        public string Text()
        {
            Integer();
            Integer();
            var length = Integer();
            var bytes = length is >= 0 and < 65536 ? Bytes(length * 2) : Bytes(-1);

            // Encoding.Unicode remplacerait un demi-caractère isolé d'un mot de passe tiré au hasard ; les octets sont repris tels quels.
            var text = new char[bytes.Length / 2];
            for (var i = 0; i < text.Length; i++)
            {
                text[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]);
            }

            return new string(text).TrimEnd('\0');
        }
    }
}
