using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Réglages du catalogue et valeurs libres (<c>linux.settings</c>).</summary>
public sealed class LinuxSettingsViewModel(ProjectSession session) : PageViewModel(session)
{
    public override string Title => "Réglages";

    public override string Glyph => "\uE9E9";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 20;

    public override PageSystems Systems => PageSystems.Linux;
}
