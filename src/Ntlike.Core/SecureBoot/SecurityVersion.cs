using System.Buffers.Binary;
using System.Globalization;

namespace Ntlike.Core.SecureBoot;

/// <summary>Numéro de version de sécurité (SVN) d'un gestionnaire de démarrage de Windows : le gestionnaire refuse de démarrer sous le minimum de dbx.</summary>
public readonly record struct SecurityVersion(ushort Major, ushort Minor) : IComparable<SecurityVersion>
{
    /// <summary>Ressource de bootmgfw.efi : deux entiers de 16 bits, le mineur d'abord.</summary>
    internal const string ResourceName = "BOOTMGRSECURITYVERSIONNUMBER";

    public static bool operator <(SecurityVersion left, SecurityVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(SecurityVersion left, SecurityVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(SecurityVersion left, SecurityVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SecurityVersion left, SecurityVersion right) => left.CompareTo(right) >= 0;

    public int CompareTo(SecurityVersion other) => (Major, Minor).CompareTo((other.Major, other.Minor));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    internal static SecurityVersion? Read(ReadOnlySpan<byte> data) =>
        data.Length < 4 ? null : new(BinaryPrimitives.ReadUInt16LittleEndian(data[2..]), BinaryPrimitives.ReadUInt16LittleEndian(data));
}

/// <summary>Ligne de la section <c>.sbat</c> de shim, GRUB, iPXE… : composant et génération.</summary>
public sealed record SbatEntry(string Component, int Generation)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Component} {Generation}");
}
