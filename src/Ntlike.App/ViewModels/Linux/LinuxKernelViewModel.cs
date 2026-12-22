using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Noyaux, modules, pilotes et microprogrammes (<c>linux.kernel</c>).</summary>
public sealed class LinuxKernelViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Noyau et pilotes";

    public override string Glyph => "\uE950";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;
}
