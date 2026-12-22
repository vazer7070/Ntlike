using Ntlike.App.Services;
using Ntlike.App.ViewModels.Shared;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Paquets retirés et ajoutés (<c>linux.packages</c>).</summary>
public sealed class LinuxPackagesViewModel : PageViewModel
{
    public LinuxPackagesViewModel(ProjectSession session)
        : base(session)
    {
        Removed = new StringListEditorViewModel(() => Session.Preset.Linux.Packages.Remove, session.MarkDirty, ignoreCase: false) { Header = "Retirer", EmptyText = "Aucun paquet" };
        Added = new StringListEditorViewModel(() => Session.Preset.Linux.Packages.Install, session.MarkDirty, ignoreCase: false) { Header = "Ajouter", EmptyText = "Aucun paquet" };
        session.PresetReplaced += (_, _) =>
        {
            Removed.Reload();
            Added.Reload();
        };
    }

    public override string Title => "Paquets";

    public override string Glyph => "\uEA86";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;

    public StringListEditorViewModel Removed { get; }

    public StringListEditorViewModel Added { get; }
}
