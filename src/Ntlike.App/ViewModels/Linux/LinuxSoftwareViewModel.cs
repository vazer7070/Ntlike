using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Logiciels hors dépôts (<c>linux.software</c>).</summary>
public sealed class LinuxSoftwareViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Logiciels";

    public override string Glyph => "\uE7B8";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.Linux;
}
