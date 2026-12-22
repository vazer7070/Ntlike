using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Kit de déploiement réseau : réglages, pilotes et menu du partage, construction.</summary>
public sealed class NetworkKitViewModel : PageViewModel
{
    private const string Section = "deployment.network";
    private const int DriversTab = 1;
    private const int MenuTab = 2;
    private const int BuildTab = 3;

    private readonly PresetSectionValidator _validator;
    private int _selectedTab;
    private bool _isActive;

    public NetworkKitViewModel(
        ProjectSession session,
        PresetSectionValidator validator,
        WdsNetworkKitPlans plans,
        PageOperation operation,
        IFileSystem files,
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
        Settings = new NetworkKitSettingsViewModel(session, dialogs, plans, protectors);
        Share = new NetworkKitShareViewModel(session, plans, files, operation, dialogs, shell);
        Build = new NetworkKitBuildViewModel(plans, operation, host, dialogs, shell, clipboard, log);
        Settings.Changed += (_, _) => OnPresetChanged();
        Build.Built += (_, _) => _ = Share.RefreshAsync();
        session.PresetReplaced += (_, _) => Reload();
        Validate();
    }

    public override string Title => "Kit réseau";

    public override string Glyph => "\uE8CE";

    public override NavGroup Group => NavGroup.Deploy;

    public override int Order => 40;

    public PageOperation Operation { get; }

    public NetworkKitSettingsViewModel Settings { get; }

    public NetworkKitShareViewModel Share { get; }

    public NetworkKitBuildViewModel Build { get; }

    /// <summary>Kit construit avec l'image.</summary>
    public bool Enabled
    {
        get => Kit.Enabled;
        set
        {
            if (value != Kit.Enabled)
            {
                Kit.Enabled = value;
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
            if (SetProperty(ref _selectedTab, value))
            {
                _ = RefreshTabAsync();
            }
        }
    }

    private NetworkDeployOptions Kit => Session.Preset.Deployment.Network;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Settings.RefreshContext();
        Build.RefreshContext();
        Share.RefreshLocation();
        Validate();
        return RefreshTabAsync();
    }

    public override void OnDeactivated() => _isActive = false;

    private Task RefreshTabAsync() => SelectedTab switch
    {
        DriversTab or MenuTab => Share.RefreshAsync(),
        BuildTab => Build.Preview.RefreshAsync(),
        _ => Task.CompletedTask,
    };

    private void Reload()
    {
        Settings.Reload();
        Build.RefreshContext();
        OnPropertyChanged(nameof(Enabled));
        OnPresetChanged();
    }

    private void OnPresetChanged()
    {
        Settings.RefreshContext();
        Share.RefreshLocation();
        Validate();
        if (_isActive && SelectedTab == BuildTab)
        {
            _ = Build.Preview.RefreshAsync(wait: true);
        }
    }

    private void Validate() => Settings.TakeIssues(WdsIssues.Read(_validator, Session.Preset, Section), takeAll: true);
}
