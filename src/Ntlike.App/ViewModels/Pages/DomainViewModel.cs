using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Jonction au domaine ou à un groupe de travail (<c>domain</c>).</summary>
public sealed partial class DomainViewModel : UnattendPageViewModel
{
    private readonly DomainControllerTester _tester;
    private readonly LatestTask _test = new();
    private string? _tested;

    /// <summary>Remarque sans champ : la plus grave.</summary>
    [ObservableProperty]
    private FieldIssue? _pageIssue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TestText))]
    private bool _isTesting;

    /// <summary>Résultat du dernier essai, effacé dès que le domaine change.</summary>
    [ObservableProperty]
    private TestOutcome? _testOutcome;

    public DomainViewModel(
        ProjectSession session,
        UnattendChecker checker,
        SecretStore secrets,
        DomainControllerTester tester,
        OfflineJoinService offlineJoin,
        IDialogService dialogs,
        IClipboardService clipboard,
        IHostEnvironment host,
        BusyService busy)
        : base(session, checker)
    {
        _tester = tester ?? throw new ArgumentNullException(nameof(tester));
        Join = new DomainSectionViewModel(session, secrets, dialogs, OnEdited);
        ComputerName = new ComputerNameViewModel(session, secrets, OnEdited);
        Offline = new OfflineJoinViewModel(session, offlineJoin, dialogs, clipboard, host, busy, OnOfflineJoinCreated);
        Load();
    }

    public override string Title => "Domaine";

    public override string Glyph => "\uE902";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 80;

    public DomainSectionViewModel Join { get; }

    public ComputerNameViewModel ComputerName { get; }

    public OfflineJoinViewModel Offline { get; }

    public string TestText => IsTesting ? "Arrêter" : "Tester";

    /// <summary>Fin de l'essai en cours.</summary>
    internal Task TestCompletion => _test.Completion;

    private string DomainName => Session.Preset.Domain.Domain?.Trim() ?? string.Empty;

    private bool CanTest => DomainName.Length > 0;

    public override void OnDeactivated()
    {
        _test.Cancel();
        base.OnDeactivated();
    }

    protected override void Load()
    {
        Join.Load();
        ComputerName.Load();
        Offline.Load();
        RefreshDomain();
    }

    protected override void OnEdited()
    {
        base.OnEdited();
        RefreshDomain();
        Join.RefreshMoment();
        Offline.Refresh();
    }

    protected override void OnSessionChanged() => Offline.Refresh();

    protected override void ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        var rest = ComputerName.ShowIssues(Join.ShowIssues(issues));
        PageIssue = FieldIssue.Worst(rest.Where(i => i.Path?.StartsWith("domain", StringComparison.OrdinalIgnoreCase) == true).Select(UnattendText.ToFieldIssue));
    }

    /// <summary>Cherche un contrôleur du domaine et vérifie qu'il répond, depuis cet ordinateur. Pendant l'essai, l'arrête.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private void Test()
    {
        if (IsTesting)
        {
            _test.Cancel();
            return;
        }

        var domain = DomainName;
        _tested = domain;
        TestOutcome = null;
        _ = _test.Start(async token =>
        {
            IsTesting = true;
            try
            {
                var outcome = await _tester.TestAsync(domain, token);
                token.ThrowIfCancellationRequested();
                TestOutcome = outcome;
            }
            finally
            {
                IsTesting = false;
            }
        });
    }

    private void OnOfflineJoinCreated()
    {
        Join.Load();
        ComputerName.Load();
        OnEdited();
    }

    private void RefreshDomain()
    {
        TestCommand.NotifyCanExecuteChanged();
        if (_tested is not null && _tested != DomainName)
        {
            _tested = null;
            _test.Cancel();
            TestOutcome = null;
        }
    }
}
