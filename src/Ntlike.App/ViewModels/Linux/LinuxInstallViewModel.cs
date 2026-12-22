using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Installation sans question (<c>linux.install</c>).</summary>
public sealed class LinuxInstallViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Installation";

    public override string Glyph => "\uE8A5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 70;

    public override PageSystems Systems => PageSystems.Linux;
}
