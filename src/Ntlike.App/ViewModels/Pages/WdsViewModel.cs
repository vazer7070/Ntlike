using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>WDS : images à importer, client, serveur et scripts.</summary>
public sealed class WdsViewModel : PageViewModel
{
    private const string Section = "deployment.wds";
    private const int ScriptsTab = 3;

    private readonly PresetSectionValidator _validator;
    private int _selectedTab;
    private bool _isActive;

    public WdsViewModel(
        ProjectSession session,
        PresetSectionValidator validator,
        IWdsServerClient client,
        WdsNetworkKitPlans plans,
        PageOperation operation,
        IEnumerable<ISecretProtector> protectors,
        IHostEnvironment host,
        IDialogService dialogs,
        IShellService shell,
        IClipboardService clipboard,
        ActivityLog log)
        : base(session)
    {
        _validator = validator;
        Operation = operation;
        Import = new WdsImportViewModel(session, dialogs, plans);
        Client = new WdsClientViewModel(session, protectors);
        Server = new WdsServerViewModel(session, client, operation, dialogs, log);
        Scripts = new WdsScriptsViewModel(session, plans, operation, host, dialogs, shell, clipboard, log);
        foreach (var form in Forms)
        {
            form.Changed += (_, _) => OnPresetChanged();
        }

        // Après un import, les listes montrent ce que contient le serveur, si elles avaient été lues.
        Scripts.Imported += (_, _) =>
        {
            if (Server.HasStatus)
            {
                Server.ReadCommand.Execute(null);
            }
        };
        Server.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WdsServerViewModel.Status))
            {
                Import.SetGroups(Server.Status?.Groups ?? []);
            }
        };
        session.PresetReplaced += (_, _) => Reload();
        Validate();
    }

    public override string Title => "WDS";

    public override string Glyph => "\uE968";

    public override NavGroup Group => NavGroup.Deploy;

    public override int Order => 30;

    public PageOperation Operation { get; }

    public WdsImportViewModel Import { get; }

    public WdsClientViewModel Client { get; }

    public WdsServerViewModel Server { get; }

    public WdsScriptsViewModel Scripts { get; }

    /// <summary>Scripts générés à la construction.</summary>
    public bool Enabled
    {
        get => Wds.Enabled;
        set
        {
            if (value != Wds.Enabled)
            {
                Wds.Enabled = value;
                Session.MarkDirty();
                OnPropertyChanged();
                OnPresetChanged();
            }
        }
    }

    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (SetProperty(ref _selectedTab, value) && value == ScriptsTab)
            {
                _ = Scripts.Preview.RefreshAsync();
            }
        }
    }

    private WdsOptions Wds => Session.Preset.Deployment.Wds;

    private IEnumerable<WdsFormViewModel> Forms => [Server, Client, Import];

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Import.RefreshContext();
        Scripts.RefreshContext();
        Validate();
        return SelectedTab == ScriptsTab ? Scripts.Preview.RefreshAsync() : Task.CompletedTask;
    }

    public override void OnDeactivated() => _isActive = false;

    private void Reload()
    {
        foreach (var form in Forms)
        {
            form.Reload();
        }

        Scripts.RefreshContext();
        OnPropertyChanged(nameof(Enabled));
        OnPresetChanged();
    }

    private void OnPresetChanged()
    {
        Import.RefreshContext();
        Validate();
        if (_isActive && SelectedTab == ScriptsTab)
        {
            _ = Scripts.Preview.RefreshAsync(wait: true);
        }
    }

    /// <summary>Remarques du moteur, chacune à son champ ; elles ne portent que sur une section activée.</summary>
    private void Validate()
    {
        var issues = WdsIssues.Read(_validator, Session.Preset, Section);
        foreach (var form in Forms)
        {
            issues = form.TakeIssues(issues, takeAll: ReferenceEquals(form, Import));
        }
    }
}
