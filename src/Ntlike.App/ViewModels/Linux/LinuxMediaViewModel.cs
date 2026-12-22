using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Contenu du support et menu de démarrage (<c>linux.media</c>).</summary>
public sealed class LinuxMediaViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Support";

    public override string Glyph => "\uE88E";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;
}
