namespace Ntlike.Core.Linux.Kernel;

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed class LinuxKernelModule : LinuxModule
{
    public override string Section => "kernel";
}
