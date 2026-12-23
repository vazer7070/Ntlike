using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Desktop;
using Ntlike.App.ViewModels.Linux.Rows;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Desktop;
using Ntlike.Core.Linux.Images;

namespace Ntlike.App.ViewModels.Linux.Look;

/// <summary>Image de fond, de verrouillage ou de connexion, avec sa miniature : fichier de l'ordinateur ou de l'image Linux.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Look.LinuxPictureView</c>.</remarks>
public sealed partial class LinuxPictureViewModel : ObservableObject
{
    internal const string Filter = "Images (*.jpg;*.jpeg;*.png;*.webp;*.svg;*.jxl)|*.jpg;*.jpeg;*.png;*.webp;*.svg;*.jxl|" + AdditionServices.AllFiles;

    /// <summary>Au-delà, la miniature n'est pas affichée.</summary>
    private const long MaxPreviewSize = 32 * 1024 * 1024;

    private readonly AdditionServices _services;
    private readonly LinuxContents _contents;
    private readonly LatestTask _reading = new();

    /// <summary>Contenu du fichier affiché, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private byte[]? _preview;

    /// <summary>« 3840 × 2160 », « Image actuelle », « Absente de l'image ».</summary>
    [ObservableProperty]
    private string? _caption;

    internal LinuxPictureViewModel(TextFieldViewModel field, AdditionServices services, LinuxContents contents)
    {
        _services = services;
        _contents = contents;
        File = new RowSuggestion(field);
        field.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextFieldViewModel.Text))
            {
                ClearCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(IsChosen));
                if (IsActive)
                {
                    _ = ReadAsync();
                }
            }
        };
    }

    public string Label => File.Field.Label;

    public RowSuggestion File { get; }

    public bool HasPreview => Preview is not null;

    public bool IsChosen => !string.IsNullOrWhiteSpace(File.Field.Text);

    /// <summary>La page est affichée : la miniature suit la saisie.</summary>
    internal bool IsActive { get; set; }

    /// <summary>Fichier de l'image utilisé sans choix du preset, ou null.</summary>
    internal string? Original { get; set; }

    internal Task Reading => _reading.Completion;

    internal void Cancel() => _reading.Cancel();

    /// <summary>Lit la miniature ; une image illisible n'en a pas.</summary>
    internal Task ReadAsync() => _reading.Start(async token =>
    {
        var chosen = File.Field.Text.Trim();
        var inImage = chosen.Length == 0 ? Original : LinuxDesktopModule.IsInImage(chosen) ? chosen : null;
        byte[]? content = null;
        try
        {
            content = inImage is not null
                ? await _contents.ReadAsync("picture:" + inImage, (root, _) => ReadImage(root, inImage), token)
                : _services.Paths.TryResolve(chosen) is { } file ? await _services.Inspector.ReadAsync(file, MaxPreviewSize, token) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            // La page dit déjà que l'image ne se lit pas.
        }

        token.ThrowIfCancellationRequested();
        Preview = content is { Length: > 0 } ? content : null;
        Caption = content is null ? null
            : content.Length == 0 ? "Absente de l'image"
            : chosen.Length == 0 ? "Image actuelle"
            : PictureSize.Read(content) is { } size ? $"{size.Width} × {size.Height}" : null;
    });

    /// <summary>Vide si le fichier est absent ou trop gros.</summary>
    private static byte[] ReadImage(ILinuxRoot root, string path)
    {
        if (root.Find(path) is null)
        {
            return [];
        }

        using var source = root.OpenRead(path);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = source.Read(buffer)) > 0)
        {
            content.Write(buffer, 0, count);
            if (content.Length > MaxPreviewSize)
            {
                return [];
            }
        }

        return content.ToArray();
    }

    /// <summary>Garde l'image de la distribution.</summary>
    [RelayCommand(CanExecute = nameof(IsChosen))]
    private void Clear() => File.Field.Text = string.Empty;
}
