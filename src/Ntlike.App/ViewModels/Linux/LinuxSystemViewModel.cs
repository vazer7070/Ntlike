using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Nom, langue, clavier, heure et comptes (<c>linux.identity</c>).</summary>
public sealed class LinuxSystemViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Système";

    public override string Glyph => "\uE770";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;
}
