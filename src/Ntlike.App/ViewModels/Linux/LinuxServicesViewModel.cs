using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Unités systemd (<c>linux.services</c>).</summary>
public sealed class LinuxServicesViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Services";

    public override string Glyph => "\uE9F5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;
}
