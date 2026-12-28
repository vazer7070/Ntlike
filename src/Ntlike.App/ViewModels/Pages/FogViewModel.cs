using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Deploy;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// FOG : connexion au serveur, image et publication, postes, tâches, rapports, inscription, menu PXE, capture, pilotes par modèle, client et
/// fichiers. Toutes les propriétés de <c>deployment.fog</c> s'y modifient, avec ou sans connexion.
/// </summary>
public sealed partial class FogViewModel : PageViewModel
{
    private const string Root = "deployment.fog";
    private readonly FogContext _context;
    private readonly IReadOnlyList<FogSectionViewModel> _sections;
    private bool _isActive;

    /// <summary>Onglet montré, dans l'ordre des sections.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public FogViewModel(ProjectSession session, FogContext context)
        : base(session)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        Server = new FogServerViewModel(context);
        Image = new FogImageViewModel(context);
        Hosts = new FogHostsViewModel(context);
        Tasks = new FogTasksViewModel(context);
        Reports = new FogReportsViewModel(context);
        Registration = new FogRegistrationViewModel(context);
        Menu = new FogMenuViewModel(context);
        Capture = new FogCaptureViewModel(context);
        Drivers = new FogDriversViewModel(context);
        Client = new FogClientViewModel(context);
        Files = new FogFilesViewModel(context);
        _sections = [Server, Image, Hosts, Tasks, Reports, Registration, Menu, Capture, Drivers, Client, Files];
        foreach (var section in _sections)
        {
            section.PresetChanged += (_, _) => Validate();
        }

        Hosts.TaskLaunched += (_, _) =>
        {
            Tasks.View = FogTaskView.Active;
            SelectedTab = IndexOf(Tasks);
        };
        Session.PresetReplaced += (_, _) => Reload();
        Connection.Changed += (_, _) =>
        {
            foreach (var section in _sections)
            {
                section.OnConnectionChanged();
            }

            Visible(SelectedTab, _isActive);
        };
        Validate();
    }

    public override string Title => "FOG";

    public override string Glyph => "\uE753";

    public override NavGroup Group => NavGroup.Deploy;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.All;

    public FogConnection Connection => _context.Connection;

    public FogServerViewModel Server { get; }

    public FogImageViewModel Image { get; }

    public FogHostsViewModel Hosts { get; }

    public FogTasksViewModel Tasks { get; }

    public FogReportsViewModel Reports { get; }

    public FogRegistrationViewModel Registration { get; }

    public FogMenuViewModel Menu { get; }

    public FogCaptureViewModel Capture { get; }

    public FogDriversViewModel Drivers { get; }

    public FogClientViewModel Client { get; }

    public FogFilesViewModel Files { get; }

    /// <summary>Sections, dans l'ordre des onglets.</summary>
    internal IReadOnlyList<FogSectionViewModel> Sections => _sections;

    public override Task OnActivatedAsync()
    {
        _isActive = true;
        Validate();
        Visible(SelectedTab, true);
        return Task.CompletedTask;
    }

    public override void OnDeactivated()
    {
        _isActive = false;
        Visible(SelectedTab, false);
    }

    partial void OnSelectedTabChanged(int oldValue, int newValue)
    {
        Visible(oldValue, false);
        Visible(newValue, _isActive);
    }

    private void Visible(int tab, bool isVisible)
    {
        if (tab >= 0 && tab < _sections.Count)
        {
            _sections[tab].OnVisibleChanged(isVisible);
        }
    }

    private int IndexOf(FogSectionViewModel section)
    {
        for (var i = 0; i < _sections.Count; i++)
        {
            if (ReferenceEquals(_sections[i], section))
            {
                return i;
            }
        }

        return 0;
    }

    private void Reload()
    {
        foreach (var section in _sections)
        {
            section.Reload();
        }

        Validate();
    }

    /// <summary>Valide une fois et donne à chaque section les problèmes de ses propriétés ; les autres vont à la première.</summary>
    private void Validate()
    {
        List<FogSectionViewModel> sections = [.. _sections, Image.PublishNow];
        var bySection = _context.Validator.Validate(Root)
            .ToLookup(issue => sections
                .SelectMany(s => s.IssuePaths, (Section, Path) => (Section, Path))
                .Where(p => IsUnder(issue.Path, p.Path))
                .OrderByDescending(p => p.Path.Length)
                .Select(p => p.Section)
                .FirstOrDefault() ?? Server);
        foreach (var section in sections)
        {
            section.ShowIssues(bySection[section]);
        }
    }

    private static bool IsUnder(string? path, string prefix) =>
        path is not null && path.Length > Root.Length && path.AsSpan(Root.Length + 1).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}
