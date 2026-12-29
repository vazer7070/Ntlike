using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Origine d'un logiciel ajouté par la barre de saisie.</summary>
public enum SoftwareOrigin
{
    Winget,
    Chocolatey,

    /// <summary>Adresse https, ou chemin d'un fichier.</summary>
    Address,

    /// <summary>Ligne de commande exécutée sur le poste.</summary>
    Command,
}

/// <summary>Logiciels installés sur le poste (<c>postSetup.software</c>), dans l'ordre d'installation.</summary>
public sealed partial class SoftwareViewModel : PostSetupPageViewModel, ISoftwareItemHost
{
    private const string FileFilter = "Installateurs (*.msi;*.exe;*.msix;*.appx;*.ps1;*.cmd;*.reg)|*.msi;*.msp;*.exe;*.msix;*.msixbundle;*.appx;*.appxbundle;*.ps1;*.cmd;*.bat;*.reg;*.msu|Tous les fichiers (*.*)|*.*";

    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly BusyService _busy;
    private readonly InstallerAnalyzer _analyzer;
    private readonly ScriptFiles _files;
    private readonly IPlanInputs _inputs;
    private readonly IReadOnlyList<ISecretProtector> _protectors;
    private readonly LatestTask _analysis = new();
    private CancellationTokenSource? _hash;
    private CancellationTokenSource? _scan;

    /// <summary>Onglet : 0 installation, 1 catalogue.</summary>
    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private SoftwareOrigin _origin;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddTextCommand))]
    private string _newText = string.Empty;

    /// <summary>Calcul d'empreinte en cours.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelHashCommand))]
    private bool _isHashing;

    /// <summary>Recherche d'installateurs dans un dossier, ou lecture des fichiers ajoutés.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelScanCommand), nameof(BrowseFolderCommand))]
    private bool _isScanning;

    public SoftwareViewModel(
        ProjectSession session,
        PostSetupChecker checker,
        InstallerAnalyzer analyzer,
        IDialogService dialogs,
        IClipboardService clipboard,
        IShellService shell,
        IPlanInputs inputs,
        BusyService busy,
        IEnumerable<ISecretProtector> protectors)
        : base(session, checker)
    {
        _inputs = inputs;
        _protectors = protectors.ToList();
        _dialogs = dialogs;
        _clipboard = clipboard;
        _busy = busy;
        _analyzer = analyzer;
        _files = new ScriptFiles(Title, session, dialogs, clipboard, inputs);
        List = new StagedListViewModel(
            "Aucun logiciel",
            () => Software.Where(s => s is not null).Select(s => new SoftwareItemViewModel(s, this)),
            items =>
            {
                Software.Clear();
                Software.AddRange(items.Select(i => (SoftwareItem)i.Model));
            },
            OnEdited);
        Catalog = new SoftwareCatalogViewModel(dialogs, shell, () => _files.InitialDirectory, AddFromCatalog);
        Load();
    }

    public override string Title => "Logiciels";

    public override string Glyph => "\uE7B8";

    public override NavGroup Group => NavGroup.Integrate;

    public override int Order => 50;

    public StagedListViewModel List { get; }

    public SoftwareCatalogViewModel Catalog { get; }

    public IReadOnlyList<Choice<SoftwareOrigin>> Origins { get; } = Choices.ForEnum<SoftwareOrigin>(o => o switch
    {
        SoftwareOrigin.Winget => "winget",
        SoftwareOrigin.Chocolatey => "Chocolatey",
        SoftwareOrigin.Address => "Adresse ou fichier",
        _ => "Commande",
    });

    public string NewTextPlaceholder => Origin switch
    {
        SoftwareOrigin.Winget => "Éditeur.Logiciel ; Éditeur.Autre",
        SoftwareOrigin.Chocolatey => "paquet ; autre-paquet",
        SoftwareOrigin.Address => "https://exemple.fr/setup.exe",
        _ => "Ligne de commande",
    };

    /// <summary>Fin de la lecture d'installateur en cours.</summary>
    internal Task Analysis => _analysis.Completion;

    private List<SoftwareItem> Software => Session.Preset.PostSetup.Software;

    private bool CanBrowseFolder => !IsScanning;

    private bool CanAddText => !string.IsNullOrWhiteSpace(NewText);

    /// <summary>
    /// Ajoute des fichiers (boîte de dialogue, glisser-déposer) : ils apparaissent tout de suite, puis leur contenu complète le nom
    /// et les arguments.
    /// </summary>
    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var files = paths.Select(IntegrationPaths.Clean).Where(p => p.Length > 0).ToList();
        var folders = files.Where(_inputs.DirectoryExists).ToList();
        await AddInstallersAsync(files.Except(folders).Select(p => (p, false)), CancellationToken.None);
        foreach (var folder in folders)
        {
            await AddFolderAsync(folder);
        }
    }

    /// <summary>Ajoute chaque installateur trouvé dans un dossier et ses sous-dossiers.</summary>
    public async Task AddFolderAsync(string folder)
    {
        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        IsScanning = true;
        try
        {
            var found = await Task.Run(() => InstallerAnalyzer.FindInstallers(folder, _inputs), cancellation.Token).WaitAsync(cancellation.Token);
            if (found.Count == 0)
            {
                _dialogs.ShowInfo(Title, "Aucun installateur dans ce dossier.");
                return;
            }

            await AddInstallersAsync(found, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Demandé par l'utilisateur : ce qui est déjà dans la liste y reste.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
        }
        finally
        {
            _scan = null;
            IsScanning = false;
        }
    }

    private async Task AddInstallersAsync(IEnumerable<(string Path, bool WholeFolder)> files, CancellationToken cancellationToken)
    {
        var added = new List<(SoftwareItemViewModel Item, string Path, string Name)>();
        foreach (var (path, wholeFolder) in files)
        {
            var item = CreateItem(InstallerAnalyzer.FromName(path), _files.Portable(path), wholeFolder);
            added.Add((item, path, item.Name));
        }

        List.Add(added.Select(a => a.Item).ToList());
        foreach (var (item, path, name) in added)
        {
            var source = _files.Portable(path);
            var info = await Task.Run(() => _analyzer.Analyze(source, _files.Resolve(source)), cancellationToken);
            if (!Software.Contains((SoftwareItem)item.Model))
            {
                // Retiré, ou autre preset ouvert pendant la lecture.
                continue;
            }

            item.SetInstaller(info, fill: true, name);
            if (!List.Items.Contains(item))
            {
                // La page a été réaffichée pendant la lecture.
                List.Load();
            }
        }
    }

    public override bool ShowItem(string path, string text)
    {
        if (path != "postSetup.software")
        {
            return false;
        }

        (SelectedTab, Catalog.Search) = (1, text);
        return true;
    }

    public override void OnDeactivated()
    {
        base.OnDeactivated();
        _analysis.Cancel();
        _hash?.Cancel();
    }

    IReadOnlyList<ISecretProtector> ISoftwareItemHost.Protectors => _protectors;

    bool ISoftwareItemHost.UsesFog => Session.Preset.Deployment.Fog.Enabled;

    void ISoftwareItemHost.Copy(string text) => _clipboard.SetText(text);

    void ISoftwareItemHost.BrowseSource(SoftwareItemViewModel item)
    {
        var current = _files.Resolve(((SoftwareItem)item.Model).Source);
        if (_dialogs.OpenFile("Choisir un installateur", FileFilter, current is null ? _files.InitialDirectory : WinPath.GetDirectoryName(current)) is { Length: > 0 } path)
        {
            item.SetSourceFile(_files.Portable(path));
        }
    }

    void ISoftwareItemHost.Analyze(SoftwareItemViewModel item) => _analysis.Start(async token =>
    {
        var source = ((SoftwareItem)item.Model).Source;
        if (string.IsNullOrWhiteSpace(source) || ((SoftwareItem)item.Model).Kind is not (SoftwareKind.Msi or SoftwareKind.Exe))
        {
            return;
        }

        if (EditDelay > TimeSpan.Zero)
        {
            await Task.Delay(EditDelay, token);
        }

        var path = SoftwareItemViewModel.IsUrl(source) ? null : _files.Resolve(source);
        var info = await Task.Run(() => _analyzer.Analyze(source, path), token);
        token.ThrowIfCancellationRequested();
        item.SetInstaller(info);
    });

    async Task ISoftwareItemHost.ComputeHashAsync(SoftwareItemViewModel item)
    {
        if (_files.Resolve(((SoftwareItem)item.Model).Source) is not { } path)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _hash = cancellation;
        IsHashing = true;
        try
        {
            using (_busy.Begin($"Empreinte de {WinPath.GetFileName(path)}…"))
            {
                item.Sha256.Text = await _analyzer.ComputeSha256Async(path, new ImmediateProgress(p => _busy.Report(p)), cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Demandé par l'utilisateur.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dialogs.ShowError(Title, $"Lecture impossible : {ex.Message}");
        }
        finally
        {
            _hash = null;
            IsHashing = false;
        }
    }

    protected override void Load()
    {
        List.Load();
        Catalog.Refresh(Software);
    }

    protected override void ShowIssues(IReadOnlyList<LocatedIssue> issues) => List.SetIssues(issues);

    protected override void OnEdited()
    {
        base.OnEdited();
        Catalog.Refresh(Software);
    }

    [RelayCommand]
    private Task BrowseFilesAsync() => AddFilesAsync(_dialogs.OpenFiles("Ajouter des logiciels", FileFilter, _files.InitialDirectory));

    [RelayCommand(CanExecute = nameof(CanBrowseFolder))]
    private async Task BrowseFolderAsync()
    {
        if (_dialogs.OpenFolder("Ajouter un dossier", _files.InitialDirectory) is { Length: > 0 } folder)
        {
            await AddFolderAsync(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(IsScanning))]
    private void CancelScan() => _scan?.Cancel();

    /// <summary>Ajoute ce qui est saisi : plusieurs paquets ou adresses sont séparés par des points-virgules.</summary>
    [RelayCommand(CanExecute = nameof(CanAddText))]
    private void AddText()
    {
        var parts = Origin == SoftwareOrigin.Command
            ? [NewText.Trim()]
            : NewText.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var items = parts.Select(CreateFromText).ToList();
        NewText = string.Empty;
        List.Add(items);
    }

    [RelayCommand(CanExecute = nameof(IsHashing))]
    private void CancelHash() => _hash?.Cancel();

    partial void OnOriginChanged(SoftwareOrigin value) => OnPropertyChanged(nameof(NewTextPlaceholder));

    private SoftwareItemViewModel CreateFromText(string text)
    {
        switch (Origin)
        {
            case SoftwareOrigin.Winget or SoftwareOrigin.Chocolatey:
                // « Éditeur.Logiciel » : le nom du logiciel suffit dans la liste.
                var name = Origin == SoftwareOrigin.Winget && text.IndexOf('.') is > 0 and var dot && dot < text.Length - 1 ? text[(dot + 1)..] : text;
                return new SoftwareItemViewModel(
                    new SoftwareItem { Name = name, PackageId = text, Kind = Origin == SoftwareOrigin.Winget ? SoftwareKind.Winget : SoftwareKind.Chocolatey },
                    this);
            case SoftwareOrigin.Address:
                var source = IntegrationPaths.Clean(text);
                return CreateItem(InstallerAnalyzer.FromName(source), _files.Portable(source));
            default:
                return new SoftwareItemViewModel(new SoftwareItem { Name = text.Split(' ')[0], Kind = SoftwareKind.Command, Arguments = text }, this);
        }
    }

    private SoftwareItemViewModel CreateItem(InstallerInfo info, string source, bool wholeFolder = false) => new(
        new SoftwareItem { Name = info.Name, Kind = info.Kind, Source = source, CopyWholeFolder = wholeFolder, Arguments = info.Arguments, CatalogId = info.CatalogId },
        this);

    private void AddFromCatalog(IReadOnlyList<SoftwareItem> items)
    {
        foreach (var item in items.Where(i => i.Source is not null && !SoftwareItemViewModel.IsUrl(i.Source)))
        {
            item.Source = _files.Portable(item.Source!);
        }

        List.Add(items.Select(i => new SoftwareItemViewModel(i, this)).ToList());
    }

    private sealed class ImmediateProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
