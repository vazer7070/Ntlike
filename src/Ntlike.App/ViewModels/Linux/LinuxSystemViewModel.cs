using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Nom, langue, clavier, heure et comptes (<c>linux.identity</c>).</summary>
public sealed partial class LinuxSystemViewModel : AdditionPageViewModel
{
    private readonly AdditionServices _services;
    private readonly LinuxContents _contents;
    private readonly LinuxFieldIssues _issues;
    private readonly LatestTask _checking = new();

    [ObservableProperty]
    private int _selectedTab;

    /// <summary>Mot de passe de root, ou son empreinte ; jamais affiché.</summary>
    [ObservableProperty]
    private SecretInputViewModel _rootPassword;

    public LinuxSystemViewModel(AdditionServices services, LinuxContents contents, ActivityLog log)
        : base(services.Session)
    {
        _services = services;
        _contents = contents;
        _issues = new LinuxFieldIssues(services.Session, "linux.identity");
        Reading = new LinuxImageReadingViewModel(contents, log, ReadAsync, () => ShowImage(null));

        HostName = Field("hostName", "Nom de l'ordinateur", () => Model.HostName, v => Model.HostName = v, "poste-{SERIAL:8}");
        Language = new SuggestedFieldViewModel(
            Field("language", "Langue", () => Model.Language, v => Model.Language = v), LinuxChoices.Languages, LinuxChoices.DescribeLanguage, LinuxChoices.SuggestLanguage);
        Locales = Words("locales", "Autres langues disponibles", () => Model.Locales, "en_US.UTF-8, de_DE.UTF-8");
        Keyboard = new SuggestedFieldViewModel(
            Field("keyboardLayout", "Clavier", () => Model.KeyboardLayout, v => Model.KeyboardLayout = v), LinuxChoices.Keyboards, LinuxChoices.DescribeKeyboard);
        KeyboardVariant = new SuggestedFieldViewModel(
            Field("keyboardVariant", "Variante", () => Model.KeyboardVariant, v => Model.KeyboardVariant = v), LinuxChoices.VariantsOf(Keyboard.Field.Text), _ => null);
        Keyboard.Field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextFieldViewModel.Text))
            {
                KeyboardVariant.Offer(LinuxChoices.VariantsOf(Keyboard.Field.Text));
            }
        };
        KeyboardOptions = new SuggestedFieldViewModel(
            Field("keyboardOptions", "Options du clavier", () => Model.KeyboardOptions, v => Model.KeyboardOptions = v), LinuxChoices.KeyboardOptions, LinuxChoices.DescribeOptions);
        TimeZone = new SuggestedFieldViewModel(
            Field("timeZone", "Fuseau horaire", () => Model.TimeZone, v => Model.TimeZone = v), LinuxTimeZones.All, LinuxChoices.DescribeTimeZone, LinuxChoices.SuggestTimeZone);
        TimeServers = Words("timeServers", "Serveurs de temps", () => Model.TimeServers, "ntp1.contoso.com, ntp2.contoso.com");
        SudoRules = Lines("sudoRules", "Règles sudo, une par ligne", () => Model.SudoRules, "%support ALL=(ALL) NOPASSWD: /usr/bin/apt");
        RootSshKeys = Lines("rootSshKeys", "Clés SSH de root, une par ligne", () => Model.RootSshKeys, "ssh-ed25519 AAAA… nom@poste");
        _rootPassword = CreateRootPassword();
        _issues.Track("rootPassword", issue => RootPassword.Issue = issue);
        RootIssue = _issues.Slot("lockRoot");

        Accounts = new AdditionListViewModel("Comptes", "Aucun compte", AdditionSource.Of(() => Model.Accounts, a => new LinuxAccountViewModel(a, services)), OnChanged)
        {
            KindHeader = "Rôle",
            ExtraHeader = "Groupes",
            Actions = [new("Ajouter", new RelayCommand(() => Accounts!.Add([new LinuxAccount { Administrator = Accounts.Count == 0 }])))],
        };
        Groups = new AdditionListViewModel("Groupes", "Aucun groupe", AdditionSource.Of(() => Model.Groups, g => new LinuxGroupViewModel(g, services)), OnChanged)
        {
            KindHeader = "Membres",
            ExtraHeader = "Numéro",
            Actions = [new("Ajouter", new RelayCommand(() => Groups!.Add([new LinuxGroup()])))],
        };
        Lists = [Accounts, Groups];
        RemovedAccounts = new LinuxRemovalsViewModel("Comptes retirés, avec leur dossier", _issues.Slot("removeAccounts"), () => Model.RemoveAccounts, OnChanged);
        RemovedGroups = new LinuxRemovalsViewModel("Groupes retirés", _issues.Slot("removeGroups"), () => Model.RemoveGroups, OnChanged);
        Load();
    }

    public override string Title => "Système";

    public override string Glyph => "\uE770";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 10;

    public override PageSystems Systems => PageSystems.Linux;

    public LinuxImageReadingViewModel Reading { get; }

    /// <summary>Nom, ou modèle à jetons.</summary>
    public TextFieldViewModel HostName { get; }

    /// <summary>Jetons calculés sur chaque poste, ajoutés d'un clic à la fin du nom.</summary>
    public IReadOnlyList<Choice<string>> Tokens { get; } =
    [
        new("{SERIAL:8}", "Fin du numéro de série"),
        new("{MAC:6}", "Fin de l'adresse MAC"),
        new("{RAND:4}", "Caractères aléatoires"),
        new("{ASSET}", "Numéro d'inventaire du BIOS"),
    ];

    public SuggestedFieldViewModel Language { get; }

    public TextFieldViewModel Locales { get; }

    /// <summary>Ajoute les traductions de ces langues.</summary>
    public bool LanguagePacks
    {
        get => Model.LanguagePacks;
        set => Set(Model.LanguagePacks, value, v => Model.LanguagePacks = v, nameof(LanguagePacks));
    }

    public SuggestedFieldViewModel Keyboard { get; }

    public SuggestedFieldViewModel KeyboardVariant { get; }

    public SuggestedFieldViewModel KeyboardOptions { get; }

    public SuggestedFieldViewModel TimeZone { get; }

    public TextFieldViewModel TimeServers { get; }

    public AdditionListViewModel Accounts { get; }

    public AdditionListViewModel Groups { get; }

    public IReadOnlyList<Choice<bool?>> RootStates { get; } = [new(null, "Inchangé"), new(true, "Verrouillé"), new(false, "Ouvert")];

    /// <summary>État du compte root. Choix entier : une liste déroulante ne sait pas chercher une valeur null.</summary>
    public Choice<bool?> RootState
    {
        get => RootStates.First(s => s.Value == Model.LockRoot);
        set => Set(Model.LockRoot, value is null ? Model.LockRoot : value.Value, v => Model.LockRoot = v, nameof(RootState));
    }

    public Desktop.IssueSlot RootIssue { get; }

    public TextFieldViewModel RootSshKeys { get; }

    public TextFieldViewModel SudoRules { get; }

    public LinuxRemovalsViewModel RemovedAccounts { get; }

    public LinuxRemovalsViewModel RemovedGroups { get; }

    public string RemovalsHeader => Model.RemoveAccounts.Count + Model.RemoveGroups.Count is > 0 and var count ? $"Retraits ({count})" : "Retraits";

    internal override Task Inspection => Task.WhenAll(base.Inspection, Reading.Completion, _checking.Completion);

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private LinuxIdentityOptions Model => Session.Preset.Linux.Identity;

    public override async Task OnActivatedAsync()
    {
        await base.OnActivatedAsync();
        await Reading.ActivateAsync();
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _checking.Cancel();
        Reading.Deactivate();
    }

    protected override void Load()
    {
        base.Load();
        _issues.Reload();
        RootPassword = CreateRootPassword();
        RemovedAccounts.Load();
        RemovedGroups.Load();
        _issues.Show();
        OnPropertyChanged(string.Empty);
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        OnPropertyChanged(nameof(RemovalsHeader));
        _ = _checking.Start(async token =>
        {
            await Task.Delay(EditDelay, token);
            _issues.Show();

            // Un doublon ou un membre inconnu concerne aussi les autres éléments.
            foreach (var list in Lists)
            {
                list.InspectAll();
            }
        });
    }

    [RelayCommand]
    private void AddToken(string? token) => HostName.Text += token;

    private SecretInputViewModel CreateRootPassword() => new("Mot de passe de root", _services.Secrets, () => Model.RootPassword, v => Model.RootPassword = v, OnChanged);

    private TextFieldViewModel Field(string property, string label, Func<string?> read, Action<string?> write, string? placeholder = null) =>
        _issues.Track(property, new TextFieldViewModel(label, read, TextFieldViewModel.Free(write), OnChanged) { Placeholder = placeholder });

    private TextFieldViewModel Words(string property, string label, Func<List<string>> words, string placeholder) =>
        Field(property, label, () => string.Join(", ", words()), text => LinuxText.Replace(words(), LinuxText.Words(text)), placeholder);

    private TextFieldViewModel Lines(string property, string label, Func<List<string>> lines, string placeholder) =>
        Field(property, label, () => string.Join('\n', lines()), text => LinuxText.Replace(lines(), LinuxText.Lines(text)), placeholder);

    private void Set<T>(T current, T value, Action<T> write, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            OnPropertyChanged(property);
            OnChanged();
        }
    }

    private async Task ReadAsync(CancellationToken cancellationToken)
    {
        var files = await _contents.ReadAsync(
            "accounts", (root, _) => new[] { root.ReadText("/etc/passwd") ?? string.Empty, root.ReadText("/etc/group") ?? string.Empty }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ShowImage(files);
    }

    /// <summary>Comptes et groupes de l'image, ceux des personnes d'abord.</summary>
    private void ShowImage(string[]? files)
    {
        var accounts = Parse(files?[0]).Select(f => (Name: f[0], Number: Number(f), Detail: f.Length > 5 ? $"{f[2]}, {f[5]}" : f.ElementAtOrDefault(2)));
        var groups = Parse(files?[1]).Select(f => (Name: f[0], Number: Number(f), Detail: f.ElementAtOrDefault(3) is { Length: > 0 } members ? $"{f[2]}, {members.Replace(",", ", ", StringComparison.Ordinal)}" : f.ElementAtOrDefault(2)));
        RemovedAccounts.Show(Sort(accounts));
        RemovedGroups.Show(Sort(groups));

        static IEnumerable<string[]> Parse(string? text) => (text ?? string.Empty).Split('\n').Select(l => l.Trim().Split(':')).Where(f => f.Length > 2 && f[0].Length > 0);
        static int Number(string[] fields) => int.TryParse(fields[2], out var number) ? number : 0;
        static List<(string, string?)> Sort(IEnumerable<(string Name, int Number, string? Detail)> items) =>
            [.. items.OrderBy(i => i.Number is >= 1000 and < 60000 ? 0 : 1).ThenBy(i => i.Name, StringComparer.Ordinal).Select(i => (i.Name, i.Detail))];
    }
}
