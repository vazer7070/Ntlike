using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Source;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Fichier généré, montré avant son écriture ; les mots de passe y sont masqués.</summary>
/// <param name="Name">Chemin relatif au dossier de sortie.</param>
public sealed record WdsFileRow(string Name, string Content)
{
    /// <summary>Nom du fichier sans son dossier.</summary>
    public string FileName => WinPath.GetFileName(Name);
}

/// <summary>Contenu des fichiers que donneraient les réglages actuels.</summary>
/// <remarks>Vue : <c>WdsFilesView</c>.</remarks>
public sealed partial class WdsFilesViewModel : ObservableObject
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);

    private readonly WdsNetworkKitPlans _plans;
    private readonly WdsKitPart _part;
    private readonly IClipboardService _clipboard;
    private readonly LatestTask _reading = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Content))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    private WdsFileRow? _selected;

    /// <summary>Raison pour laquelle rien n'est généré, ou null.</summary>
    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _errorDetail;

    public WdsFilesViewModel(WdsNetworkKitPlans plans, WdsKitPart part, IClipboardService clipboard)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
        _part = part;
    }

    public ObservableCollection<WdsFileRow> Files { get; } = [];

    public string? Content => Selected?.Content;

    /// <summary>Fin de la dernière lecture demandée.</summary>
    public Task Completion => _reading.Completion;

    /// <summary>Recalcule les fichiers ; une demande plus récente remplace celle en cours.</summary>
    /// <param name="wait">Attend la fin de la saisie.</param>
    public Task RefreshAsync(bool wait = false) => _reading.Start(async token =>
    {
        if (wait)
        {
            await Task.Delay(Delay, token);
        }

        try
        {
            var plan = await _plans.PrepareAsync(new WdsKitRequest(_part) { Preview = true }, token);
            token.ThrowIfCancellationRequested();
            Show(plan!.Files.Select(f => new WdsFileRow(f.Path[plan.Root.Length..].TrimStart(WinPath.Separator), f.Content)));
            Error = ErrorDetail = null;
        }
        catch (Exception ex) when (SourceErrors.IsExpected(ex))
        {
            token.ThrowIfCancellationRequested();
            Show([]);
            Error = ex.Message;
            ErrorDetail = (ex as SourceOperationException)?.Explanation;
        }
    });

    private void Show(IEnumerable<WdsFileRow> files)
    {
        var name = Selected?.Name;
        Files.Clear();
        foreach (var file in files)
        {
            Files.Add(file);
        }

        Selected = Files.FirstOrDefault(f => f.Name == name) ?? Files.FirstOrDefault();
    }

    private bool HasSelection() => Selected is not null;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Copy() => _clipboard.SetText(Selected!.Content);
}
