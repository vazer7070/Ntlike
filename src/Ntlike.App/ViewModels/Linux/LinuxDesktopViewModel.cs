using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Environnement de bureau (<c>linux.desktop</c>).</summary>
public sealed class LinuxDesktopViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Bureau";

    public override string Glyph => "\uE7F4";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 50;

    public override PageSystems Systems => PageSystems.Linux;
}
