using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Snaps de l'image et snaps ajoutés.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxSnapsView</c>.</remarks>
public sealed class LinuxSnapsViewModel : LinuxBundleListViewModel
{
    internal const string Filter = "Snaps (*.snap)|*.snap|" + AdditionServices.AllFiles;

    public LinuxSnapsViewModel(LinuxPackageChoices choices, AdditionServices services)
        : base(choices, "Retirer", "Aucun snap")
    {
        ArgumentNullException.ThrowIfNull(services);
        Added = new AdditionListViewModel("Ajouter", "Aucun snap", AdditionSource.Of(() => Options.Install, s => new LinuxSnapViewModel(s, services)), choices.Changed)
        {
            KindHeader = "Canal",
            Actions =
            [
                new("Ajouter", new RelayCommand(() => Added!.Add([new LinuxSnap()]))),
                new("Fichiers…", new RelayCommand(() => Added!.Add(services.OpenFiles("Ajouter des snaps", Filter).Select(f => FromFile(f, services.Paths))))),
            ],
            AddPaths = paths => Added!.Add(paths.Where(p => p.EndsWith(".snap", StringComparison.OrdinalIgnoreCase)).Select(p => FromFile(services.Paths.ToPortablePath(p), services.Paths))),
        };
        Reload();
    }

    /// <summary>Retire tous les snaps, snapd compris.</summary>
    public bool RemoveSnapd
    {
        get => Options.RemoveSnapd || Groups.Contains(LinuxRemovalRequest.SnapdGroup);
        set
        {
            if (value != RemoveSnapd)
            {
                Options.RemoveSnapd = value;
                Groups.RemoveAll(g => g == LinuxRemovalRequest.SnapdGroup);
                Choices.Changed();
            }
        }
    }

    public AdditionListViewModel Added { get; }

    protected override IReadOnlyList<string> GroupLines => RemoveSnapd ? ["*"]
        : LinuxRemovalRequest.Of(Choices.Session.Preset.Linux, Choices.Inventory?.Family ?? Core.Linux.Images.LinuxFamily.Debian, Choices.Session.LinuxImage?.Distribution).GroupSnaps;

    private LinuxSnapOptions Options => Choices.Session.Preset.Linux.Snaps;

    private List<string> Groups => Choices.Session.Preset.Linux.Packages.RemoveGroups;

    protected override List<string> ListOf(LinuxOptions options) => options.Snaps.Remove;

    protected override IEnumerable<LinuxBundleRow> Read(LinuxPackageInventory inventory) => inventory.Snaps.Select(s => Row(s.Name, s.Name, s.Channel ?? string.Empty, s.Size));

    /// <summary>Garder un seul snap : tous les autres partent, et snapd reste.</summary>
    protected override void BeforeRestore()
    {
        if (RemoveSnapd)
        {
            Options.RemoveSnapd = false;
            Groups.RemoveAll(g => g == LinuxRemovalRequest.SnapdGroup);
            if (!Options.Remove.Contains("*"))
            {
                Options.Remove.Add("*");
            }
        }
    }

    protected override void Reload()
    {
        base.Reload();
        OnPropertyChanged(nameof(RemoveSnapd));
        Added.Load();
        Added.InspectAll();
    }

    /// <summary>« firefox_4848.snap » : firefox, avec le fichier .assert voisin que « snap download » écrit.</summary>
    private static LinuxSnap FromFile(string file, PresetPathResolver paths)
    {
        var name = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
        var extension = name.LastIndexOf('.') is > 0 and var dot ? name.Length - dot : 0;
        var assertion = file[..^extension] + ".assert";
        var found = paths.TryResolve(assertion) is { } path && File.Exists(LocalPathFileSystem.PathForThisComputer(path));
        return new LinuxSnap { Name = name[..^extension].Split('_')[0], File = file, Assertion = found ? assertion : null };
    }
}

/// <summary>Snap ajouté.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxSnapView</c>.</remarks>
public sealed class LinuxSnapViewModel : AdditionRowViewModel
{
    private readonly LinuxSnap _item;

    public LinuxSnapViewModel(LinuxSnap item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        SnapName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, "firefox");
        Channel = Field("channel", "Canal", () => _item.Channel, v => _item.Channel = v, "latest/stable");
        File = PathField("file", "Fichier", () => _item.File, v => _item.File = v, () => Browse(File!, LinuxSnapsViewModel.Filter), "Téléchargé du magasin");
        Assertion = PathField("assertion", "Fichier .assert", () => _item.Assertion, v => _item.Assertion = v, () => Browse(Assertion!, "Assertions (*.assert)|*.assert|" + AdditionServices.AllFiles));
        Update();
    }

    public override object Model => _item;

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set
        {
        }
    }

    public override string Kind => _item.Channel ?? (_item.File is null ? "stable" : "Fichier");

    public TextFieldViewModel SnapName { get; }

    public TextFieldViewModel Channel { get; }

    public TextFieldViewModel File { get; }

    public TextFieldViewModel Assertion { get; }

    /// <summary>Confinement classique.</summary>
    public bool Classic
    {
        get => _item.Classic;
        set => Set(_item.Classic, value, v => _item.Classic = v);
    }

    protected override string? NameText => _item.Name;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Snaps.Install.Add(NtlikeJson.Clone(_item));
        return new AdditionQuery(preset, "linux.snaps.install[0]");
    }

    protected override void OnEdited()
    {
        Update();
        OnPropertyChanged(nameof(Classic));
        base.OnEdited();
    }

    private void Update() => Assertion.IsVisible = _item.File is not null || _item.Assertion is not null;

    private void Browse(TextFieldViewModel field, string filter)
    {
        if (Services.OpenFile(field.Label, filter, field.Text) is { } file)
        {
            field.Text = file;
        }
    }
}
