using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Media;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Fichier ou dossier copié sur le support d'installation.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.MediaFileView</c>.</remarks>
public sealed partial class MediaFileViewModel : AdditionRowViewModel
{
    private readonly MediaFile _item;

    public MediaFileViewModel(MediaFile item, AdditionServices services)
        : base(services)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Source = PathField("source", "Source", () => _item.Source, v => _item.Source = v ?? string.Empty, BrowseFile, @"{preset}\support\outils");
        Destination = Field("destination", "Destination sur le support", () => _item.Destination, v => _item.Destination = v ?? string.Empty, @"sources\$OEM$\", toolTip: "Avec \\ à la fin : dossier qui reçoit la source");
    }

    public override object Model => _item;

    public override bool IsEnabled
    {
        get => _item.Enabled;
        set => Set(_item.Enabled, value, v => _item.Enabled = v);
    }

    public override string Kind => _item.Destination;

    public TextFieldViewModel Source { get; }

    public TextFieldViewModel Destination { get; }

    /// <summary>Chemin créé sur le support, ou null s'il n'est pas valable.</summary>
    internal string? MediaPath
    {
        get
        {
            if (MediaPaths.TryNormalize(_item.Destination, out _) is not { } path)
            {
                return null;
            }

            var name = WinPath.GetFileName(_item.Source.TrimEnd('\\', '/'));
            var intoFolder = _item.Destination.TrimEnd() is var raw && (raw.EndsWith('\\') || raw.EndsWith('/'));
            if (path.Length > 0)
            {
                return intoFolder && name.Length > 0 ? WinPath.Combine(path, name) : path;
            }

            // À la racine, seul un fichier garde son nom ; le contenu d'un dossier y est fusionné.
            return WinPath.GetExtension(name).Length > 0 ? name : null;
        }
    }

    protected override string MainProperty => "source";

    protected override string? NameText => WinPath.GetFileName(_item.Source.TrimEnd('\\', '/'));

    protected override string? SearchText => _item.Source;

    public override object CloneModel() => NtlikeJson.Clone(_item);

    internal override AdditionQuery CreateQuery()
    {
        var item = NtlikeJson.Clone(_item);
        item.Enabled = true;
        return new AdditionQuery(new Preset { Media = { Files = { item } } }, "media.files[0]");
    }

    private void BrowseFile()
    {
        if (Services.OpenFile("Fichier à copier", AdditionServices.AllFiles, _item.Source) is { } file)
        {
            Source.Text = file;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (Services.OpenFolder("Dossier à copier", _item.Source) is { } folder)
        {
            Source.Text = folder;
        }
    }
}
