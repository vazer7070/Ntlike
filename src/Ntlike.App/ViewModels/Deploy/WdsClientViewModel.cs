using Ntlike.App.Services;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Fichier de réponses du client WDS.</summary>
public sealed class WdsClientViewModel : WdsFormViewModel
{
    public WdsClientViewModel(ProjectSession session, IEnumerable<ISecretProtector> protectors)
        : base(session, "configureClientUnattend", "allowHandsFreeOverride", "clientPassword")
    {
        ClientDomain = Text("Domaine", "clientDomain", () => Wds.ClientDomain, v => Wds.ClientDomain = v, "contoso.local");
        ClientUsername = Text("Compte", "clientUsername", () => Wds.ClientUsername, v => Wds.ClientUsername = v, "Demandé au démarrage");
        ClientPassword = new WdsSecretFieldViewModel("Mot de passe", protectors, () => Wds.ClientPassword, v => Wds.ClientPassword = v, OnChanged);
    }

    public bool ConfigureClientUnattend
    {
        get => Wds.ConfigureClientUnattend;
        set => Set(Wds.ConfigureClientUnattend, value, v => Wds.ConfigureClientUnattend = v);
    }

    public bool AllowHandsFreeOverride
    {
        get => Wds.AllowHandsFreeOverride;
        set => Set(Wds.AllowHandsFreeOverride, value, v => Wds.AllowHandsFreeOverride = v);
    }

    public TextFieldViewModel ClientDomain { get; }

    public TextFieldViewModel ClientUsername { get; }

    public WdsSecretFieldViewModel ClientPassword { get; }

    private WdsOptions Wds => Session.Preset.Deployment.Wds;

    public override void Reload()
    {
        base.Reload();
        ClientPassword.Reload();
    }
}
