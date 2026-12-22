using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Desktop;

/// <summary>Police, ou dossier de polices.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Desktop.FontView</c>.</remarks>
public sealed partial class FontViewModel : AdditionRowViewModel
{
    internal const string Filter = "Polices (*.ttf;*.otf;*.ttc;*.otc)|*.ttf;*.otf;*.ttc;*.otc|" + AdditionServices.AllFiles;

    private static readonly string[] Extensions = [".ttf", ".otf", ".ttc", ".otc"];

    private string _path;

    /// <summary>Noms lus dans les fichiers.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _fonts = [];

    public FontViewModel(string path, AdditionServices services)
        : base(services)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        Source = PathField(string.Empty, "Fichier ou dossier", () => _path, v => _path = v ?? string.Empty, BrowseFile, @"{preset}\polices");
    }

    public override object Model => _path;

    public override bool CanDisable => false;

    public override bool IsEnabled
    {
        get => true;
        set => OnPropertyChanged();
    }

    public override string Kind => IsFile ? "Fichier" : "Dossier";

    public TextFieldViewModel Source { get; }

    protected override string? NameText => Fonts.Count switch
    {
        0 => WinPath.GetFileName(_path.TrimEnd('\\', '/')),
        1 => Fonts[0],
        _ when IsFile => Fonts[0],
        _ => $"{WinPath.GetFileName(_path.TrimEnd('\\', '/'))} ({DesktopText.Count(Fonts.Count, "police", "polices")})",
    };

    protected override string? SearchText => _path + " " + string.Join(' ', Fonts);

    private bool IsFile => Extensions.Contains(WinPath.GetExtension(_path.Trim()), StringComparer.OrdinalIgnoreCase);

    public override object CloneModel() => _path;

    internal override bool Represents(object model) => model is string path && path == _path;

    internal override AdditionQuery CreateQuery() =>
        new(new Preset { Additions = { Fonts = { _path } } }, "additions.fonts[0]") { ReadFacts = AdditionFacts.Fonts };

    protected override void ShowFacts(object? facts) => Fonts = facts as IReadOnlyList<string> ?? [];

    private void BrowseFile()
    {
        if (Services.OpenFile("Police", Filter, _path) is { } file)
        {
            Source.Text = file;
        }
    }

    [RelayCommand]
    private void BrowseFolder()
    {
        if (Services.OpenFolder("Dossier de polices", _path) is { } folder)
        {
            Source.Text = folder;
        }
    }
}
