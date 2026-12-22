namespace Ntlike.Core.Linux.Services;

/// <summary>Unités systemd (<c>linux.services</c>).</summary>
public sealed class LinuxServiceModule : LinuxModule
{
    public override string Section => "services";
}
