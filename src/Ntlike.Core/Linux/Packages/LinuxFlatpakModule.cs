namespace Ntlike.Core.Linux.Packages;

/// <summary>Applications Flatpak (<c>linux.flatpaks</c>).</summary>
public sealed class LinuxFlatpakModule : LinuxModule
{
    public override string Section => "flatpaks";
}
