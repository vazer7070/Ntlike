using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Files;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.Core.Linux.Files;

namespace Ntlike.App.ViewModels.Linux;

/// <summary>Fichiers ajoutés, retirés, remplacés (<c>linux.files</c>).</summary>
public sealed partial class LinuxFilesViewModel : AdditionPageViewModel
{
    private readonly AdditionServices _services;
    private readonly LinuxFileLists _lists;

    /// <summary>Onglet : 0 image, 1 à retirer, 2 à copier, 3 textes, 4 remplacements, 5 liens, 6 droits.</summary>
    [ObservableProperty]
    private int _selectedTab;

    public LinuxFilesViewModel(AdditionServices services, LinuxContents contents, LinuxFileExtractor extractor, BusyService busy, ActivityLog log)
        : base(services.Session)
    {
        _services = services;
        Removals = new LinuxRemovalListViewModel(services.Session, OnChanged);
        Copies = new AdditionListViewModel("À copier", "Aucune copie", CopySource.For(services), OnChanged)
        {
            NameHeader = "Destination",
            KindHeader = "Source",
            ExtraHeader = "Droits",
            Actions = [new("Fichiers…", new RelayCommand(AddFiles)), new("Dossier…", new RelayCommand(AddFolder)), new("Ajouter", new RelayCommand(() => Copies!.Add([new LinuxFileCopy()])))],
            CanDisable = false,
            AddPaths = paths => Copies!.Add(paths.Select(p => new LinuxFileCopy { Source = services.Paths.ToPortablePath(p), Path = "/" + LinuxFileText.HostName(p) })),
        };
        Texts = new AdditionListViewModel("Textes", "Aucun texte", TextSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Fichier",
            KindHeader = "Droits",
            Actions = [new("Ajouter", new RelayCommand(() => Texts!.Add([new LinuxTextFile()])))],
        };
        Edits = new AdditionListViewModel("Remplacements", "Aucun remplacement", EditSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Fichier",
            KindHeader = "Texte cherché",
            ExtraHeader = "Remplacé par",
            Actions = [new("Ajouter", new RelayCommand(() => Edits!.Add([new LinuxFileEdit()])))],
        };
        Links = new AdditionListViewModel("Liens", "Aucun lien", LinkSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Lien",
            KindHeader = "Destination",
            Actions = [new("Ajouter", new RelayCommand(() => Links!.Add([new LinuxFileLink()])))],
        };
        Permissions = new AdditionListViewModel("Droits", "Aucun changement", PermissionSource.For(services), OnChanged)
        {
            CanDisable = false,
            NameHeader = "Chemin",
            KindHeader = "Droits",
            ExtraHeader = "Propriétaire",
            Actions = [new("Ajouter", new RelayCommand(() => Permissions!.Add([new LinuxFilePermission { Mode = "0644" }])))],
        };
        _lists = new LinuxFileLists(Texts, Copies, Edits, Links, Permissions);
        Lists = _lists.All;
        Explorer = new LinuxExplorerViewModel(services, contents, extractor, busy, log, _lists, OnChanged, Show);
        Load();
    }

    public override string Title => "Fichiers";

    public override string Glyph => "\uE8B7";

    public override NavGroup Group => NavGroup.Remove;

    public override int Order => 30;

    public override PageSystems Systems => PageSystems.Linux;

    public LinuxExplorerViewModel Explorer { get; }

    public LinuxRemovalListViewModel Removals { get; }

    public AdditionListViewModel Copies { get; }

    public AdditionListViewModel Texts { get; }

    public AdditionListViewModel Edits { get; }

    public AdditionListViewModel Links { get; }

    public AdditionListViewModel Permissions { get; }

    protected override IReadOnlyList<AdditionListViewModel> Lists { get; }

    private static RowSource<LinuxFileCopy> CopySource { get; } = new(
        "files.copy", l => l.Files.Copy, c => LinuxFileModule.Destination(c), c => c.Source, c => c.Mode ?? string.Empty,
        (row, copy) =>
        {
            row.HostFile("source", "Fichier de l'ordinateur", () => copy.Source, v => copy.Source = v ?? string.Empty, AdditionServices.AllFiles, folders: true, placeholder: @"{preset}\motd");
            row.Text("path", "Destination", () => copy.Path, v => copy.Path = v ?? string.Empty, "/etc/motd", "Terminée par « / » : dossier qui reçoit le fichier");
            row.Pair(
                row.Loose("mode", "Droits", () => copy.Mode, v => copy.Mode = v, "0644"),
                row.Loose("owner", "Propriétaire", () => copy.Owner, v => copy.Owner = v ?? string.Empty, "root:root"));
        });

    private static RowSource<LinuxTextFile> TextSource { get; } = new(
        "files.write", l => l.Files.Write, f => f.Path, f => f.Append ? "Complété" : f.Mode, null,
        (row, file) =>
        {
            row.Text("path", "Chemin", () => file.Path, v => file.Path = v ?? string.Empty, "/etc/profile.d/entreprise.sh");
            row.Block("content", "Texte", () => file.Content, v => file.Content = v);
            row.Pair(
                row.Loose("mode", "Droits", () => file.Mode, v => file.Mode = v ?? string.Empty, "0644"),
                row.Loose("owner", "Propriétaire", () => file.Owner, v => file.Owner = v ?? string.Empty, "root:root"));
            row.Check("Compléter le fichier existant", () => file.Append, v => file.Append = v);
        });

    private static RowSource<LinuxFileEdit> EditSource { get; } = new(
        "files.edit", l => l.Files.Edit, e => e.Path, e => Line(e.Find), e => Line(e.Replace),
        (row, edit) =>
        {
            row.Text("path", "Chemin", () => edit.Path, v => edit.Path = v ?? string.Empty, "/etc/ssh/sshd_config", "Joker * accepté");
            row.Block("find", "Texte cherché", () => edit.Find, v => edit.Find = v);
            row.Block("replace", "Remplacé par", () => edit.Replace, v => edit.Replace = v);
            row.Check("Expression régulière", () => edit.Regex, v => edit.Regex = v, @"Syntaxe de « sed -E » ; \1 et & reprennent le texte trouvé");
        });

    private static RowSource<LinuxFileLink> LinkSource { get; } = new(
        "files.links", l => l.Files.Links, l => l.Path, l => l.Target, null,
        (row, link) =>
        {
            row.Text("path", "Lien", () => link.Path, v => link.Path = v ?? string.Empty, "/usr/local/bin/outil");
            row.Text("target", "Destination", () => link.Target, v => link.Target = v ?? string.Empty, "/opt/outil/bin/outil");
        });

    private static RowSource<LinuxFilePermission> PermissionSource { get; } = new(
        "files.permissions", l => l.Files.Permissions, p => p.Path, p => p.Mode ?? string.Empty, p => p.Owner ?? string.Empty,
        (row, permission) =>
        {
            row.Text("path", "Chemin", () => permission.Path, v => permission.Path = v ?? string.Empty, "/srv/partage", "Joker * accepté");
            row.Pair(
                row.Loose("mode", "Droits", () => permission.Mode, v => permission.Mode = v, "Inchangés", "0640, ou u+rwX,o-w"),
                row.Loose("folderMode", "Droits des dossiers", () => permission.FolderMode, v => permission.FolderMode = v, "Comme les fichiers"));
            row.Text("owner", "Propriétaire", () => permission.Owner, v => permission.Owner = v, "Inchangé");
            row.Check("Avec tout le contenu", () => permission.Recursive, v => permission.Recursive = v);
        });

    public override async Task OnActivatedAsync()
    {
        var reading = Explorer.OpenAsync();
        await base.OnActivatedAsync();
        await reading;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        Explorer.Cancel();
    }

    protected override void Load()
    {
        base.Load();
        Removals.Refresh();
        Explorer?.Refresh();
    }

    protected override void OnChanged()
    {
        base.OnChanged();
        Removals.Refresh();
        Explorer.Refresh();
    }

    private static string Line(string text) => text.ReplaceLineEndings(" ⏎ ");

    private void Show(AdditionListViewModel list) => SelectedTab = 2 + new[] { Copies, Texts, Edits, Links, Permissions }.ToList().IndexOf(list);

    private void AddFiles() => Copies.Add(_services.OpenFiles("Fichiers à copier", AdditionServices.AllFiles).Select(NewCopy));

    private void AddFolder()
    {
        if (_services.OpenFolder("Dossier à copier") is { } folder)
        {
            Copies.Add([NewCopy(folder)]);
        }
    }

    private static LinuxFileCopy NewCopy(string source) => new() { Source = source, Path = "/" + LinuxFileText.HostName(source) };
}
