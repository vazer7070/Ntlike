using Ntlike.Core.Linux.Images;

namespace Ntlike.Core.Linux.Media;

/// <summary>Ubuntu et dérivées (<c>casper/</c>) : une couche ajoutée au-dessus de chaque variante installée.</summary>
public sealed class CasperMedia : LayeredMedia
{
    public override IReadOnlyList<LinuxImageKind> Kinds { get; } = [LinuxImageKind.Casper];
}
