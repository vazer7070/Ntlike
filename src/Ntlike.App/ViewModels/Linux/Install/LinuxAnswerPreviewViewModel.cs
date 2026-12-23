using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Security;

namespace Ntlike.App.ViewModels.Linux.Install;

/// <summary>Fichiers de réponses tels que la construction les écrira, secrets masqués.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Linux.Install.LinuxAnswerPreviewView</c>.</remarks>
public sealed partial class LinuxAnswerPreviewViewModel(ProjectSession session, LinuxAnswerService service, IDialogService dialogs, IClipboardService clipboard, BusyService busy, ActivityLog log)
    : ObservableObject
{
    private const string Title = "Fichier de réponses";

    private readonly LatestTask _refresh = new();
    private bool _isShown;
    private LinuxInstaller _format = LinuxInstaller.Subiquity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSeveral))]
    private IReadOnlyList<LinuxAnswerFile> _files = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Text))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand), nameof(SaveCommand))]
    private LinuxAnswerFile? _file;

    [ObservableProperty]
    private string? _error;

    /// <summary>Résultat du dernier enregistrement.</summary>
    [ObservableProperty]
    private string? _saved;

    /// <summary>Formats proposés sans image : ceux que NTLike sait écrire.</summary>
    public IReadOnlyList<Choice<LinuxInstaller>> Formats { get; } =
    [
        .. new Choice<LinuxInstaller>[]
        {
            new(LinuxInstaller.Subiquity, "Ubuntu Server"),
            new(LinuxInstaller.DesktopProvision, "Ubuntu Desktop"),
            new(LinuxInstaller.Ubiquity, "Ubuntu Desktop 22.04, Mint"),
            new(LinuxInstaller.DebianInstaller, "Debian"),
            new(LinuxInstaller.Anaconda, "Fedora, RHEL"),
            new(LinuxInstaller.Yast, "openSUSE Leap 15"),
            new(LinuxInstaller.Agama, "openSUSE Leap 16"),
            new(LinuxInstaller.Archinstall, "Arch Linux"),
        }.Where(f => LinuxAnswerWriter.For(f.Value) is { IsAvailable: true }),
    ];

    /// <summary>Sans image, le format se choisit.</summary>
    public bool ShowFormats => session.LinuxImage is null;

    public LinuxInstaller Format
    {
        get => _format;
        set
        {
            if (SetProperty(ref _format, value))
            {
                Refresh(TimeSpan.Zero);
            }
        }
    }

    public bool HasSeveral => Files.Count > 1;

    public string? Text => File?.Text;

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Completion => _refresh.Completion;

    private bool HasText => Text is not null;

    /// <summary>L'aperçu n'est calculé que lorsqu'il est affiché.</summary>
    public void Show(bool isShown)
    {
        _isShown = isShown;
        if (isShown)
        {
            Refresh(TimeSpan.Zero);
        }
        else
        {
            _refresh.Cancel();
        }
    }

    /// <summary>Le preset ou l'image ont changé.</summary>
    public void Refresh(TimeSpan delay)
    {
        Saved = null;
        OnPropertyChanged(nameof(ShowFormats));
        if (!_isShown)
        {
            return;
        }

        _ = _refresh.Start(async token =>
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            IReadOnlyList<LinuxAnswerFile> files = [];
            string? error = null;
            try
            {
                files = await service.PreviewAsync(Format, token);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                error = ex.Message;
            }

            token.ThrowIfCancellationRequested();
            var name = File?.Name;
            Files = files;
            File = files.FirstOrDefault(f => f.Name == name) ?? files.FirstOrDefault();
            Error = error ?? Problem(File);
        });
    }

    partial void OnFileChanged(LinuxAnswerFile? value)
    {
        Saved = null;
        Error = Problem(value);
    }

    /// <summary>Premier écart qui arrêterait l'installeur.</summary>
    private string? Problem(LinuxAnswerFile? file) => file switch
    {
        null => null,
        { Text: null } => "Fichier de réponses introuvable.",
        { Source: { } source } when !file.Writer.Reads(source) => null,
        _ => file.Writer.Validate(file.Text, session.LinuxImage).FirstOrDefault(p => p.IsError) is { } problem ? (problem.Line > 0 ? $"Ligne {problem.Line} : {problem.Message}" : problem.Message) : null,
    };

    private static bool IsExpected(Exception exception) =>
        exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or SecretResolutionException;

    [RelayCommand(CanExecute = nameof(HasText))]
    private void Copy()
    {
        if (Text is { } text)
        {
            clipboard.SetText(text);
        }
    }

    /// <summary>Enregistre le fichier prêt à l'emploi : ses secrets sont les vrais, demandés si le preset ne les a pas.</summary>
    [RelayCommand(CanExecute = nameof(HasText))]
    private async Task SaveAsync()
    {
        if (File is not { } file)
        {
            return;
        }

        Saved = null;
        var index = Files.ToList().IndexOf(file);
        var extension = file.Writer.Extension.TrimStart('.');
        if (dialogs.SaveFile("Enregistrer le fichier de réponses", $"Réponses (*.{extension})|*.{extension}|Tous les fichiers|*.*", file.Name, IntegrationPaths.FromSession(session).PresetDirectory) is not { Length: > 0 } path)
        {
            return;
        }

        using (busy.Begin("Enregistrement du fichier de réponses"))
        {
            try
            {
                await service.SaveAsync(Format, index, path);
                Saved = $"{path.Split('\\', '/')[^1]} enregistré";
                log.Info($"Fichier de réponses enregistré : {path}");
                return;
            }
            catch (OperationCanceledException)
            {
                // Secret non saisi : rien n'est écrit.
                return;
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                log.Error($"{Title} : {ex.Message}");
                dialogs.ShowError(Title, ex.Message);
            }
        }
    }
}
