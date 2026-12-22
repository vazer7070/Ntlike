using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>
/// Image de Windows remplacée (fond d'écran, écran de verrouillage, image de compte), avec sa miniature. Sans choix, la miniature
/// est celle de l'image montée.
/// </summary>
public sealed partial class PictureViewModel : InspectedViewModel
{
    private const string Filter = "Images (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp";

    /// <summary>Au-delà, la miniature n'est pas affichée.</summary>
    private const long MaxPreviewSize = 64 * 1024 * 1024;

    private readonly Func<AppearanceOptions, string?> _read;
    private readonly Action<AppearanceOptions, string?> _write;
    private readonly IReadOnlyList<string> _originals;

    /// <summary>Contenu du fichier affiché, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private byte[]? _preview;

    /// <summary>« 3840 × 2160 », « Image actuelle », ou null.</summary>
    [ObservableProperty]
    private string? _caption;

    /// <param name="property">Nom JSON de la propriété de <c>settings.appearance</c>.</param>
    /// <param name="originals">Fichiers de Windows remplacés, relatifs à l'image, dans l'ordre de préférence.</param>
    public PictureViewModel(
        string label, string property, Func<AppearanceOptions, string?> read, Action<AppearanceOptions, string?> write, IReadOnlyList<string> originals, AdditionServices services)
        : base(services)
    {
        Label = label;
        _read = read ?? throw new ArgumentNullException(nameof(read));
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _originals = originals ?? throw new ArgumentNullException(nameof(originals));
        File = PathField(property, label, () => _read(Options), v => _write(Options, v), Browse, "Inchangé");
    }

    public string Label { get; }

    public TextFieldViewModel File { get; }

    public bool HasPreview => Preview is not null;

    public bool IsChosen => !string.IsNullOrWhiteSpace(_read(Options));

    private AppearanceOptions Options => Services.Session.Preset.Settings.Appearance;

    /// <summary>Relit le preset.</summary>
    internal void Reload()
    {
        File.Reload();
        Refresh();
    }

    internal override AdditionQuery CreateQuery()
    {
        var sections = new Preset();
        _write(sections.Settings.Appearance, _read(Options));
        var mount = Services.Session.Mounted?.MountDirectory;
        return new AdditionQuery(sections, "settings.appearance") { ReadFacts = (context, _) => ReadPicture(context, mount) };
    }

    private byte[]? ReadPicture(PlanContext context, string? mount)
    {
        IEnumerable<string> files = _read(context.Preset.Settings.Appearance) is { Length: > 0 } chosen
            ? [FilesPlanner.ResolveInputPath(context, chosen)]
            : mount is null ? [] : _originals.Select(o => WinPath.InImage(mount, o));
        return files
            .Where(f => context.Inputs.GetFileSize(f) is <= MaxPreviewSize)
            .Select(context.Inputs.TryReadBytes)
            .FirstOrDefault(b => b is not null);
    }

    protected override void ShowFacts(object? facts)
    {
        Preview = facts as byte[];
        Caption = Preview is null ? null
            : !IsChosen ? "Image actuelle"
            : PictureSize.Read(Preview) is { } size ? $"{size.Width} × {size.Height}" : null;
    }

    protected override void Refresh()
    {
        base.Refresh();
        OnPropertyChanged(nameof(IsChosen));
        ClearCommand.NotifyCanExecuteChanged();
    }

    private void Browse()
    {
        if (Services.OpenFile(Label, Filter, _read(Options)) is { } file)
        {
            File.Text = file;
        }
    }

    /// <summary>Garde l'image de Windows.</summary>
    [RelayCommand(CanExecute = nameof(IsChosen))]
    private void Clear() => File.Text = string.Empty;
}
