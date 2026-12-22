using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>ISO, disques et archives produits (<c>linux.output</c>).</summary>
public sealed class LinuxOutputViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Sortie";

    public override string Glyph => "\uEDE1";

    public override NavGroup Group => NavGroup.Finish;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;
}
