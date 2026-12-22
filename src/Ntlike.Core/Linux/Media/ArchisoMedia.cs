using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Arch Linux et dérivées (<c>arch/</c>) : le système racine est refait.</summary>
public sealed class ArchisoMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Archiso];
}
