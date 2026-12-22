using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Jonction au domaine (<c>linux.domain</c>).</summary>
public sealed class LinuxDomainViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Domaine";

    public override string Glyph => "\uE902";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 80;

    public override PageSystems Systems => PageSystems.Linux;
}
