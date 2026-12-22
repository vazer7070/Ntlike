using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Scripts de l'utilisateur (<c>linux.scripts</c>).</summary>
public sealed class LinuxScriptsViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Scripts";

    public override string Glyph => "\uE756";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 90;

    public override PageSystems Systems => PageSystems.Linux;
}
