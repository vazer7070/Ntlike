using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Fichiers ajoutés, modifiés et retirés (<c>linux.files</c>).</summary>
public sealed class LinuxFilesViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Fichiers";

    public override string Glyph => "\uE8B7";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;
}
