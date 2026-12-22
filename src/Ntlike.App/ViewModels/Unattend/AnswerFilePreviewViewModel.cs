using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>Onglet « Aperçu » : fichier tel que la construction l'écrira, mots de passe masqués.</summary>
/// <remarks>Vue : <c>Ntlike.Gui.Views.Unattend.AnswerFilePreviewView</c>.</remarks>
public sealed partial class AnswerFilePreviewViewModel : ObservableObject
{
    private const string Title = "Fichier de réponses";

    private readonly ProjectSession _session;
    private readonly AnswerFileService _service;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly BusyService _busy;
    private readonly ActivityLog _log;
    private readonly LatestTask _refresh = new();
    private AnswerFileKind _kind;
    private bool _isShown;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand), nameof(SaveCommand))]
    private string? _text;

    [ObservableProperty]
    private string? _error;

    /// <summary>Résultat du dernier enregistrement.</summary>
    [ObservableProperty]
    private string? _saved;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isSaving;

    public AnswerFilePreviewViewModel(ProjectSession session, AnswerFileService service, IDialogService dialogs, IClipboardService clipboard, BusyService busy, ActivityLog log)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _busy = busy ?? throw new ArgumentNullException(nameof(busy));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public IReadOnlyList<Choice<AnswerFileKind>> Kinds => UnattendText.FileKinds;

    public AnswerFileKind Kind
    {
        get => _kind;
        set
        {
            if (SetProperty(ref _kind, value))
            {
                Refresh(TimeSpan.Zero);
            }
        }
    }

    /// <summary>Fin de la lecture en cours.</summary>
    internal Task Completion => _refresh.Completion;

    private bool HasText => Text is not null;

    private bool CanSave => HasText && !IsSaving;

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

            string? text = null;
            string? error = null;
            try
            {
                text = await _service.PreviewAsync(Kind, token);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                error = ex.Message;
            }

            token.ThrowIfCancellationRequested();
            Text = text;
            Error = error;
        });
    }

    private static bool IsExpected(Exception exception) =>
        exception is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or FormatException or NotSupportedException or SecretResolutionException;

    [RelayCommand(CanExecute = nameof(HasText))]
    private void Copy()
    {
        if (Text is { } text)
        {
            _clipboard.SetText(text);
        }
    }

    /// <summary>Enregistre le fichier prêt à l'emploi : ses mots de passe sont les vrais, demandés si le preset ne les a pas.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        Saved = null;
        var kind = Kind;
        if (_dialogs.SaveFile("Enregistrer le fichier de réponses", UnattendText.XmlFilter, AnswerFileService.FileName(kind), IntegrationPaths.FromSession(_session).PresetDirectory) is not { Length: > 0 } path)
        {
            return;
        }

        string? error = null;
        IsSaving = true;
        using (_busy.Begin("Enregistrement du fichier de réponses"))
        {
            try
            {
                await _service.SaveAsync(kind, path);
                Saved = $"{WinPath.GetFileName(path)} enregistré";
                _log.Info($"Fichier de réponses enregistré : {path}");
            }
            catch (OperationCanceledException)
            {
                // Mot de passe non saisi : rien n'est écrit.
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                error = ex.Message;
            }
            finally
            {
                IsSaving = false;
            }
        }

        if (error is not null)
        {
            _dialogs.ShowError(Title, error);
        }
    }
}
