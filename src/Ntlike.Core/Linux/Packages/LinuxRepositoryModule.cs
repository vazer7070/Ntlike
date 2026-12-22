namespace Ntlike.Core.Linux.Packages;

/// <summary>Dépôts de paquets (<c>linux.repositories</c>).</summary>
public sealed class LinuxRepositoryModule : LinuxModule
{
    public override string Section => "repositories";
}
