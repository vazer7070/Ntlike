using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Fichier de réponses de Windows (<c>unattend</c>).</summary>
public sealed partial class UnattendViewModel : UnattendPageViewModel
{
    public const int FragmentsTab = 5;

    public const int PreviewTab = 6;

    private const string CommandsPrefix = "unattend.";

    private readonly IDialogService _dialogs;
    private readonly IPlanInputs _inputs;
    private readonly PresetExchangeViewModel _exchange;
    private readonly ImageRegistryReader _registry;
    private readonly LatestTask _reading = new();
    private readonly IReadOnlyList<SectionViewModel> _sections;

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Remarque sur la page entière (fichier désactivé, écrit nulle part…).</summary>
    [ObservableProperty]
    private FieldIssue? _pageIssue;

    /// <summary>Fichiers de réponses que l'image montée contient déjà, dans l'ordre où Windows les lit ; null sans fichier.</summary>
    [ObservableProperty]
    private string? _imageFilesText;

    /// <summary>L'image montée, ou un fichier de réponses qu'elle contient, met Windows en mode S.</summary>
    [ObservableProperty]
    private bool _isSMode;

    [ObservableProperty]
    private FieldIssue? _commandsAttention;

    [ObservableProperty]
    private FieldIssue? _fragmentsAttention;

    public UnattendViewModel(
        ProjectSession session,
        UnattendChecker checker,
        SecretStore secrets,
        AnswerFileService files,
        IDialogService dialogs,
        IClipboardService clipboard,
        IPlanInputs inputs,
        PresetExchangeViewModel exchange,
        ImageRegistryReader registry,
        BusyService busy,
        ActivityLog log)
        : base(session, checker)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
        _exchange = exchange ?? throw new ArgumentNullException(nameof(exchange));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        Preview = new AnswerFilePreviewViewModel(session, files, dialogs, clipboard, busy, log);
        General = new GeneralSectionViewModel(session, secrets, dialogs, OnEdited);
        Disk = new DiskSectionViewModel(session, secrets, EditFragment, OnFragmentsEdited);
        Accounts = new AccountsSectionViewModel(session, secrets, OnEdited);
        Windows = new WindowsSectionViewModel(session, secrets, OnEdited);
        _sections = [General, General.ComputerName, Disk, Accounts, Windows];
        Commands = new StagedListViewModel("Aucune commande", LoadCommands, StoreCommands, OnEdited);
        Fragments = new StagedListViewModel(
            "Aucun autre réglage",
            () => Options.Fragments.OfType<UnattendFragment>().Select(f => new FragmentViewModel(f)),
            items =>
            {
                Options.Fragments.Clear();
                Options.Fragments.AddRange(items.Select(i => (UnattendFragment)i.Model));
            },
            () =>
            {
                Disk.OnFragmentsChanged();
                OnEdited();
            });
        session.Editions.CollectionChanged += (_, _) => General.RefreshEditions();
        Load();
    }

    public override string Title => "Fichier de réponses";

    public override string Glyph => "\uE8A5";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 70;

    public bool IsEnabled
    {
        get => Options.Enabled;
        set => Write(Options.Enabled, value, v => Options.Enabled = v);
    }

    /// <summary><c>autounattend.xml</c> à la racine du support.</summary>
    public bool WriteToMedia
    {
        get => Options.WriteToMedia;
        set => Write(Options.WriteToMedia, value, v => Options.WriteToMedia = v);
    }

    /// <summary><c>Windows\Panther\unattend.xml</c> dans l'image.</summary>
    public bool EmbedInImage
    {
        get => Options.EmbedInImage;
        set => Write(Options.EmbedInImage, value, v => Options.EmbedInImage = v);
    }

    /// <summary>Supprime les fichiers de réponses que l'image contient déjà.</summary>
    public bool RemoveExisting
    {
        get => Options.RemoveExisting;
        set => Write(Options.RemoveExisting, value, v => Options.RemoveExisting = v);
    }

    public GeneralSectionViewModel General { get; }

    public DiskSectionViewModel Disk { get; }

    public AccountsSectionViewModel Accounts { get; }

    public WindowsSectionViewModel Windows { get; }

    /// <summary>Commandes de Windows PE, de l'installation et de la première ouverture de session.</summary>
    public StagedListViewModel Commands { get; }

    public StagedListViewModel Fragments { get; }

    public AnswerFilePreviewViewModel Preview { get; }

    private UnattendOptions Options => Session.Preset.Unattend;

    public override Task OnActivatedAsync()
    {
        Preview.Show(SelectedTab == PreviewTab);
        return base.OnActivatedAsync();
    }

    public override void OnDeactivated()
    {
        Preview.Show(false);
        base.OnDeactivated();
    }

    protected override void Load()
    {
        foreach (var section in _sections)
        {
            section.Load();
        }

        Commands.Load();
        Fragments.Load();
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(WriteToMedia));
        OnPropertyChanged(nameof(EmbedInImage));
        OnPropertyChanged(nameof(RemoveExisting));
        ReadImage();
        Preview.Refresh(TimeSpan.Zero);
    }

    protected override void OnEdited()
    {
        base.OnEdited();
        Windows.RefreshNetworkPage();
        Preview.Refresh(EditDelay);
    }

    protected override void OnSessionChanged()
    {
        Windows.RefreshNetworkPage();
        ReadImage();
        Preview.Refresh(EditDelay);
    }

    protected override void ShowIssues(IReadOnlyList<ValidationIssue> issues)
    {
        IReadOnlyList<ValidationIssue> rest = issues.Where(i => i.Path?.StartsWith("unattend", StringComparison.OrdinalIgnoreCase) == true).Select(ForPage).ToList();
        foreach (var section in _sections)
        {
            var others = section.ShowIssues(rest);
            section.Attention = FieldIssue.Worst(rest.Except(others).Select(UnattendText.ToFieldIssue));
            rest = others;
        }

        General.Attention = FieldIssue.Worst([General.Attention, General.ComputerName.Attention]);
        Disk.Attention = FieldIssue.Worst([Disk.Attention, Disk.PartitionIssue]);

        var located = rest.Select(Locate).ToList();
        Commands.SetIssues(located.OfType<LocatedIssue>().Where(i => i.Model is UnattendCommand));
        Fragments.SetIssues(located.OfType<LocatedIssue>().Where(i => i.Model is UnattendFragment));
        foreach (var fragment in Fragments.Items.OfType<FragmentViewModel>())
        {
            fragment.CheckXml();
        }

        CommandsAttention = FieldIssue.Worst(Commands.Items.Select(i => i.Attention));
        FragmentsAttention = FieldIssue.Worst(Fragments.Items.Where(i => i.Enabled).Select(i => i.Attention));
        PageIssue = FieldIssue.Worst(rest.Where((_, i) => located[i] is null).Select(ToPageIssue));
    }

    /// <summary>Reprend dans le preset le premier fichier que Windows lirait, par la fenêtre d'import.</summary>
    [RelayCommand]
    private async Task ImportFromImageAsync()
    {
        if (ImageFiles() is not [var first, ..])
        {
            ReadImage();
            return;
        }

        var removes = RemoveExisting;
        await _exchange.ImportAsync(WinPath.Combine(Session.Mounted!.MountDirectory, first)).ConfigureAwait(true);
        RemoveExisting |= removes;
    }

    private IReadOnlyList<string> ImageFiles() =>
        Session.Mounted is { Installed: null } image ? ImageAnswerFiles.Find(f => _inputs.FileExists(WinPath.Combine(image.MountDirectory, f))) : [];

    private void ReadImage()
    {
        // Lue quand la page s'affiche, pas dès que l'image est montée.
        if (!IsActive)
        {
            return;
        }
        ImageFilesText = ImageFiles() is { Count: > 0 } files ? "Déjà dans l'image : " + string.Join(", ", files) : null;
        _reading.Start(async token =>
        {
            var isSMode = await ReadSModeAsync(token);
            token.ThrowIfCancellationRequested();
            IsSMode = isSMode;
        });
    }

    /// <summary>Fin de la lecture de l'image.</summary>
    internal Task Reading => _reading.Completion;

    private async Task<bool> ReadSModeAsync(CancellationToken token)
    {
        if (Session.Mounted is not { Installed: null } image)
        {
            return false;
        }

        try
        {
            return ImageFiles().Any(f => SMode.IsRequiredBy(_inputs.TryReadText(WinPath.Combine(image.MountDirectory, f))))
                || SMode.IsSetBy(await _registry.ReadAsync(SMode.PolicyKey, cancellationToken: token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    [RelayCommand]
    private void AddCommand(UnattendPass? pass) =>
        Commands.Add([new SetupCommandViewModel(new UnattendCommand(), pass ?? (Commands.Selected as SetupCommandViewModel)?.Pass ?? UnattendPass.Specialize)]);

    [RelayCommand]
    private void AddFragment() => Fragments.Add([new FragmentViewModel(new UnattendFragment { Name = "Fragment", Pass = (Fragments.Selected as FragmentViewModel)?.Pass ?? UnattendPass.Specialize })]);

    /// <summary>Ajoute le contenu de fichiers XML : composants, passe entière ou fichier de réponses complet.</summary>
    [RelayCommand]
    private void ImportFragments()
    {
        var paths = _dialogs.OpenFiles("Importer du XML", UnattendText.XmlFilter, IntegrationPaths.FromSession(Session).PresetDirectory);
        var items = new List<StagedItemViewModel>();
        foreach (var path in paths)
        {
            try
            {
                if (_inputs.TryReadText(path) is not { } text)
                {
                    _dialogs.ShowError(Title, $"Fichier introuvable : {WinPath.GetFileName(path)}");
                    continue;
                }

                items.Add(new FragmentViewModel(new UnattendFragment { Name = WinPath.GetFileNameWithoutExtension(path), Xml = text }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
            }
        }

        Fragments.Add(items);
    }

    partial void OnSelectedTabChanged(int value) => Preview.Show(value == PreviewTab);

    /// <summary>Le découpage du disque est un fragment : l'éditeur XML montre sa nouvelle valeur.</summary>
    private void OnFragmentsEdited()
    {
        Fragments.Load();
        OnEdited();
    }

    private void EditFragment(UnattendFragment fragment)
    {
        Fragments.Selected = Fragments.Items.FirstOrDefault(i => ReferenceEquals(i.Model, fragment));
        SelectedTab = FragmentsTab;
    }

    private List<UnattendCommand> ListOf(UnattendPass pass) => pass switch
    {
        UnattendPass.WindowsPE => Options.WinPECommands,
        UnattendPass.Specialize => Options.SpecializeCommands,
        _ => Options.FirstLogonCommands,
    };

    private IEnumerable<StagedItemViewModel> LoadCommands() =>
        UnattendText.CommandPasses.SelectMany(p => ListOf(p.Value).OfType<UnattendCommand>().Select(c => new SetupCommandViewModel(c, p.Value)));

    private void StoreCommands(IReadOnlyList<StagedItemViewModel> items)
    {
        foreach (var pass in UnattendText.CommandPasses.Select(p => p.Value))
        {
            var list = ListOf(pass);
            list.Clear();
            list.AddRange(items.OfType<SetupCommandViewModel>().Where(i => i.Pass == pass).Select(i => (UnattendCommand)i.Model));
        }
    }

    /// <summary>Un fichier existant remplace toute la page : la remarque n'est pas propre à son champ.</summary>
    private static ValidationIssue ForPage(ValidationIssue issue) => issue.Code == "NTL-UNATT-103" ? issue with { Path = "unattend" } : issue;

    /// <summary>Sur cette page, la jonction au domaine explique pourquoi le fichier est nécessaire.</summary>
    private static FieldIssue? ToPageIssue(ValidationIssue issue) =>
        UnattendText.ToFieldIssue(issue) is { } shown ? (issue.Code == "NTL-DOM-013" ? shown with { Message = "Nécessaire à la jonction au domaine." } : shown) : null;

    private LocatedIssue? Locate(ValidationIssue issue)
    {
        object? Item<T>(List<T> list, int index)
            where T : class => index < list.Count ? list[index] : null;

        (object Model, string Property)? found = null;
        foreach (var (name, pass) in new[] { ("winPECommands", UnattendPass.WindowsPE), ("specializeCommands", UnattendPass.Specialize), ("firstLogonCommands", UnattendPass.OobeSystem) })
        {
            if (UnattendText.ItemOf(issue.Path, CommandsPrefix + name) is { } item && Item(ListOf(pass), item.Index) is { } command)
            {
                // Le générateur rapporte ses problèmes à la commande entière : ils portent tous sur sa ligne.
                found = (command, item.Property.Length == 0 ? "commandLine" : item.Property);
            }
        }

        if (UnattendText.ItemOf(issue.Path, CommandsPrefix + "fragments") is { } position && Item(Options.Fragments, position.Index) is { } fragment)
        {
            found = (fragment, position.Property);
        }

        return found is { } target && UnattendText.ToFieldIssue(issue) is { } shown
            ? new LocatedIssue(target.Model, target.Property, new ValidationIssue(shown.Severity, string.Empty, shown.Message) { Detail = shown.Detail })
            : null;
    }

    private void Write(bool current, bool value, Action<bool> set, [CallerMemberName] string? property = null)
    {
        if (value != current)
        {
            set(value);
            OnPropertyChanged(property);
            OnEdited();
        }
    }
}
