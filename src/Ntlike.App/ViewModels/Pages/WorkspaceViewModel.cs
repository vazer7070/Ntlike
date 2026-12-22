using Ntlike.App.Services;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Espace de travail : dossier de construction, outils de la machine, montages à nettoyer et préférences.</summary>
public sealed partial class WorkspaceViewModel : PageViewModel
{
    public WorkspaceViewModel(ProjectSession session)
        : base(session)
    {
    }

    public override string Title => "Espace de travail";

    public override string Glyph => "\uE838";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 20;
}
