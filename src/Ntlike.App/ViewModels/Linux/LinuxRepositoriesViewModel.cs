using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Dépôts de paquets et leurs clés (<c>linux.repositories</c>).</summary>
public sealed class LinuxRepositoriesViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Dépôts";

    public override string Glyph => "\uE8F1";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;
}
