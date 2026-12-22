using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Réseau, pare-feu, SSH et certificats (<c>linux.network</c>, <c>linux.security</c>).</summary>
public sealed class LinuxNetworkViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Réseau et sécurité";

    public override string Glyph => "\uE774";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 60;

    public override PageSystems Systems => PageSystems.Linux;
}
