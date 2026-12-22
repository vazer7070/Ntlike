namespace Ntlike.Core.Linux.FirstBoot;

/// <summary>Déroulement du premier démarrage (<c>linux.firstBoot</c>) ; ses étapes viennent des autres modules.</summary>
public sealed class LinuxFirstBootModule : LinuxModule
{
    public override string Section => "firstBoot";

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.Options.FirstBoot;
        if (options.NetworkTimeoutSeconds < 0)
        {
            context.Error("NTL-LFBT-101", "linux.firstBoot.networkTimeoutSeconds", "Attente du réseau négative.");
        }

        if (options.MaximumRestarts < 0)
        {
            context.Error("NTL-LFBT-102", "linux.firstBoot.maximumRestarts", "Nombre de redémarrages négatif.");
        }
    }
}
