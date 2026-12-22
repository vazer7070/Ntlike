using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Commandes libres exécutées sur cet ordinateur pendant la construction (<c>commands</c>).</summary>
public sealed partial class CommandsViewModel : PostSetupPageViewModel
{
    /// <summary>Au-delà, les premières lignes de la sortie sont oubliées.</summary>
    private const int MaxOutputLines = 2000;

    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly BusyService _busy;
    private readonly CommandTester _tester;
    private readonly ScriptFiles _files;
    private CancellationTokenSource? _test;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand), nameof(StopCommand))]
    private bool _isTesting;

    /// <summary>Résultat du dernier essai, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    private string? _testResult;

    public CommandsViewModel(
        ProjectSession session,
        PostSetupChecker checker,
        CommandTester tester,
        IDialogService dialogs,
        IClipboardService clipboard,
        IPlanInputs inputs,
        IUiDispatcher dispatcher,
        BusyService busy)
        : base(session, checker)
    {
        _dialogs = dialogs;
        _dispatcher = dispatcher;
        _busy = busy;
        _tester = tester;
        _files = new ScriptFiles(Title, session, dialogs, clipboard, inputs);
        List = new StagedListViewModel(
            "Aucune commande",
            () => Commands.Where(c => c is not null).Select(c => new CommandItemViewModel(c, _files)),
            items =>
            {
                Commands.Clear();
                Commands.AddRange(items.Select(i => (BuildCommandItem)i.Model));
            },
            OnEdited);
        List.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StagedListViewModel.Selected))
            {
                RefreshTest();
            }
        };
        busy.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BusyService.IsBusy))
            {
                RefreshTest();
            }
        };
        Load();
    }

    public override string Title => "Commandes";

    public override string Glyph => "\uE943";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 100;

    public StagedListViewModel List { get; }

    /// <summary>Sortie du dernier essai.</summary>
    public ObservableCollection<string> Output { get; } = new();

    public bool HasOutput => Output.Count > 0 || TestResult is not null;

    /// <summary>Pourquoi l'essai est impossible, ou ce que fait le bouton.</summary>
    public string TestToolTip => Selected is { } item && _tester.WhyUnavailable((BuildCommandItem)item.Model) is { } reason
        ? reason
        : "Exécuter maintenant sur cet ordinateur";

    private List<BuildCommandItem> Commands => Session.Preset.Commands;

    private CommandItemViewModel? Selected => List.Selected as CommandItemViewModel;

    private bool CanTest => !IsTesting && !_busy.IsBusy && Selected is { } item && _tester.WhyUnavailable((BuildCommandItem)item.Model) is null;

    /// <summary>Ajoute des fichiers de script.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var items = new List<StagedItemViewModel>();
        foreach (var script in paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0).Select(_files.CreateScript).OfType<ScriptItem>())
        {
            items.Add(new CommandItemViewModel(
                new BuildCommandItem
                {
                    Name = script.Name,
                    Path = script.Path,
                    Content = script.Content,
                    Kind = script.Kind == ScriptKind.Cmd ? BuildCommandKind.Cmd : BuildCommandKind.PowerShell,
                },
                _files));
        }

        List.Add(items);
    }

    protected override void Load()
    {
        List.Load();
        RefreshTest();
    }

    protected override void ShowIssues(IReadOnlyList<LocatedIssue> issues) => List.SetIssues(issues);

    protected override void OnEdited()
    {
        base.OnEdited();
        RefreshTest();
    }

    protected override void OnSessionChanged() => RefreshTest();

    [RelayCommand]
    private void NewCommand() => List.Add([new CommandItemViewModel(new BuildCommandItem { Name = "Nouvelle commande" }, _files)]);

    [RelayCommand]
    private void BrowseFiles() => AddFiles(_dialogs.OpenFiles("Ajouter des commandes", ScriptFiles.ScriptFilter, _files.InitialDirectory));

    /// <summary>Exécute la commande sélectionnée hors d'une construction.</summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        if (Selected is not { } item || !CanTest)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _test = cancellation;
        Output.Clear();
        TestResult = null;
        IsTesting = true;
        try
        {
            using (_busy.Begin($"Essai : {item.DisplayName}"))
            {
                var result = await _tester.RunAsync(NtlikeJson.Clone((BuildCommandItem)item.Model), line => _dispatcher.Post(() => AddOutput(line)), cancellation.Token);
                TestResult = result.TimedOut ? "Délai dépassé." : result.ExitCode == 0 ? "Réussi." : $"Échec, code {result.ExitCode}.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            TestResult = "Annulé.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException or NotSupportedException)
        {
            TestResult = "Échec.";
            _dialogs.ShowError(Title, $"Essai impossible : {ex.Message}");
        }
        finally
        {
            _test = null;
            IsTesting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsTesting))]
    private void Stop() => _test?.Cancel();

    [RelayCommand]
    private void CloseOutput()
    {
        Output.Clear();
        TestResult = null;
        OnPropertyChanged(nameof(HasOutput));
    }

    private void AddOutput(string line)
    {
        Output.Add(line);
        if (Output.Count > MaxOutputLines)
        {
            Output.RemoveAt(0);
        }

        if (Output.Count == 1)
        {
            OnPropertyChanged(nameof(HasOutput));
        }
    }

    private void RefreshTest()
    {
        OnPropertyChanged(nameof(TestToolTip));
        TestCommand.NotifyCanExecuteChanged();
    }
}
