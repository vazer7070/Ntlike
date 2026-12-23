using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog.Linux;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.App.ViewModels.Linux.Packages;

/// <summary>Applications Flatpak de l'image, applications et dépôts ajoutés.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxFlatpaksView</c>.</remarks>
public sealed class LinuxFlatpaksViewModel : LinuxBundleListViewModel
{
    private readonly LinuxLines _added;

    public LinuxFlatpaksViewModel(LinuxPackageChoices choices, AdditionServices services)
        : base(choices, "Retirer", "Aucune application")
    {
        ArgumentNullException.ThrowIfNull(services);
        _added = new LinuxLines(choices, "Ajouter", "Aucune application", o => o.Flatpaks.Install);
        Files = new PathListEditorViewModel(
            () => Options.Files, choices.Changed, services.Dialogs, () => services.Paths.PresetDirectory, value => choices.Problem(p => p.Linux.Flatpaks.Files.Add(value)))
        {
            Header = "Fichiers",
            EmptyText = "Aucun fichier",
            DialogTitle = "Ajouter des applications",
            AllowFolders = false,
            FileFilter = "Flatpak (*.flatpak;*.flatpakref)|*.flatpak;*.flatpakref|" + AdditionServices.AllFiles,
        };
        Remotes = new AdditionListViewModel("Dépôts Flatpak", "Aucun dépôt", AdditionSource.Of(() => Options.Remotes, r => new LinuxFlatpakRemoteViewModel(r, services)), choices.Changed)
        {
            KindHeader = "Adresse",
            Actions = [new("Ajouter", new RelayCommand(() => Remotes!.Add([new LinuxFlatpakRemote()])))],
            Templates = LinuxPackageCatalog.Default.Repositories.Where(r => r.Flatpak is not null)
                .Select(r => new Choice<Func<object>>(() => new LinuxFlatpakRemote { Name = r.Id, Url = r.Flatpak! }, r.Name)).ToList(),
            TemplatesText = "Dépôts connus",
        };
        Reload();
    }

    public StringListEditorViewModel Added => _added.Editor;

    public PathListEditorViewModel Files { get; }

    public AdditionListViewModel Remotes { get; }

    protected override IReadOnlyList<string> GroupLines => LinuxRemovalRequest.Of(
        Choices.Session.Preset.Linux, Choices.Inventory?.Family ?? Core.Linux.Images.LinuxFamily.Debian, Choices.Session.LinuxImage?.Distribution).GroupFlatpaks;

    private LinuxFlatpakOptions Options => Choices.Session.Preset.Linux.Flatpaks;

    protected override List<string> ListOf(LinuxOptions options) => options.Flatpaks.Remove;

    protected override IEnumerable<LinuxBundleRow> Read(LinuxPackageInventory inventory) =>
        inventory.Flatpaks.OrderBy(f => f.IsRuntime).ThenBy(f => f.Name ?? f.Id, StringComparer.CurrentCultureIgnoreCase)
            .Select(f => Row(f.Id, f.Name ?? f.Id, f.IsRuntime ? $"Environnement {f.Branch}" : f.Id, f.Size));

    protected override void Reload()
    {
        base.Reload();
        _added.Reload(Choices);
        if (!Files.Items.SequenceEqual(Options.Files))
        {
            Files.Reload();
        }

        Remotes.Load();
        Remotes.InspectAll();
    }
}

/// <summary>Dépôt Flatpak ajouté.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Packages.LinuxFlatpakRemoteView</c>.</remarks>
public sealed class LinuxFlatpakRemoteViewModel : AdditionRowViewModel
{
    private readonly LinuxFlatpakRemote _item;

    public LinuxFlatpakRemoteViewModel(LinuxFlatpakRemote item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        RemoteName = Field("name", "Nom", () => _item.Name, v => _item.Name = v ?? string.Empty, "flathub");
        Url = PathField("url", "Adresse ou fichier .flatpakrepo", () => _item.Url, v => _item.Url = v ?? string.Empty, Browse, "https://…");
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

    public override string Kind => _item.Url;

    public TextFieldViewModel RemoteName { get; }

    public TextFieldViewModel Url { get; }

    protected override string? NameText => _item.Name;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Flatpaks.Remotes.Add(NtlikeJson.Clone(_item));
        return new AdditionQuery(preset, "linux.flatpaks.remotes[0]");
    }

    private void Browse()
    {
        if (Services.OpenFile("Dépôt Flatpak", "Dépôts (*.flatpakrepo)|*.flatpakrepo|" + AdditionServices.AllFiles, Url.Text) is { } file)
        {
            Url.Text = file;
        }
    }
}
