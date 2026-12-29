using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Installed;
using Ntlike.Core.Installed;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Windows déjà installé : cet ordinateur, un autre volume ou un disque virtuel. Rien n'est lu avant « Ouvrir », rien n'est modifié sans une
/// confirmation qui nomme l'ordinateur.
/// </summary>
public sealed partial class InstalledViewModel : PageViewModel
{
    public const string ThisComputer = "Cet ordinateur";

    /// <summary>Rang de l'onglet « Secure Boot ».</summary>
    internal const int SecureBootTab = 4;

    private readonly ImageBrowseService _browse;
    private readonly IHostEnvironment _host;
    private readonly IToolStatusProvider _toolStatus;

    /// <summary>« Cet ordinateur », un volume (<c>E:\</c>) ou un fichier .vhd/.vhdx.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    private string _target = ThisComputer;

    [ObservableProperty]
    private int _selectedTab;

    public InstalledViewModel(ProjectSession session, InstalledContext context, ImageBrowseService browse, IHostEnvironment host, IToolStatusProvider toolStatus, InstalledDraft draft, PresetDocumentService documents)
        : base(session)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
        _browse = browse;
        _host = host;
        _toolStatus = toolStatus;
        Preset = new InstalledPresetViewModel(context, draft, documents);
        Repair = new InstalledRepairViewModel(context);
        Upgrade = new InstalledUpgradeViewModel(context);
        Updates = new InstalledUpdatesViewModel(context);
        SecureBoot = new InstalledSecureBootViewModel(context);
        context.TabRequested += (_, tab) => SelectedTab = tab;
        context.Changed += (_, _) =>
        {
            OpenCommand.NotifyCanExecuteChanged();
            CloseCommand.NotifyCanExecuteChanged();
        };
        context.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(InstalledContext.Windows))
            {
                OnPropertyChanged(nameof(Windows));
                OnPropertyChanged(nameof(IsOpen));
                OnPropertyChanged(nameof(Description));
            }
        };
    }

    public override string Title => "Windows installé";

    public override string Glyph => "\uE977";

    public override NavGroup Group => NavGroup.Source;

    public override int Order => 25;

    public InstalledContext Context { get; }

    public InstalledPresetViewModel Preset { get; }

    public InstalledRepairViewModel Repair { get; }

    public InstalledUpgradeViewModel Upgrade { get; }

    public InstalledUpdatesViewModel Updates { get; }

    public InstalledSecureBootViewModel SecureBoot { get; }

    public ObservableCollection<string> Targets { get; } = [ThisComputer];

    public string? HostWarning => HostRequirements.ExplainMissing(_host);

    public bool CanRestartElevated => _host is { IsWindows: true, IsElevated: false } && _toolStatus.GetElevation().CanRestartElevated;

    public InstalledWindows? Windows => Context.Windows;

    public bool IsOpen => Windows is not null;

    /// <summary>« Windows 11 Professionnel 25H2 (26200.6584) · fr-FR · x64 · C:\ ».</summary>
    public string Description => Windows is not { } w ? string.Empty : string.Join(" · ", new[]
    {
        $"{EditionChoices.ProductName(w.EditionId, w.Build)} {w.Release} ({w.Version})",
        w.Language,
        SourceDiagnostics.ArchitectureText(w.Architecture),
        w.Root,
    }.Where(t => t.Length > 0));

    private bool CanOpen => Context.IsIdle && HostWarning is null && !string.IsNullOrWhiteSpace(Target);

    private bool CanClose => Context.IsReady;

    public override Task OnActivatedAsync()
    {
        OnPropertyChanged(nameof(HostWarning));
        OnPropertyChanged(nameof(CanRestartElevated));
        if (HostWarning is null)
        {
            // Seule la liste des volumes est relue ; aucun Windows n'est ouvert sans demande.
            var known = Targets.Skip(1).Where(InstalledHost.IsDiskFile).ToList();
            var target = Target;
            Sync([ThisComputer, .. Volumes(), .. known]);
            Target = target;
        }

        return Task.CompletedTask;
    }

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        if (Session.Mounted is { } mounted)
        {
            if (!mounted.ReadOnly && !Context.Dialogs.Confirm("Démonter", $"Démonter « {mounted.DisplayName} » sans enregistrer ?\nSes modifications seront perdues.", isDanger: true))
            {
                return;
            }
        }

        var target = Target.Trim();
        await Context.Operation.RunAsync("Lecture du Windows installé…", "Ouvrir", async (progress, token) =>
        {
            await _browse.UnmountAsync(commit: false, progress, token).ConfigureAwait(true);
            var state = await _browse.OpenInstalledAsync(target.Equals(ThisComputer, StringComparison.OrdinalIgnoreCase) ? null : target, token).ConfigureAwait(true);
            Context.Log.Success($"Windows ouvert : {state.Installed!.Label}");
        }).ConfigureAwait(true);
    }

    [RelayCommand]
    private void ChooseDisk()
    {
        if (Context.Dialogs.OpenFile("Disque virtuel", "Disques (*.vhdx;*.vhd)|*.vhdx;*.vhd") is { } path)
        {
            if (!Targets.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                Targets.Add(path);
            }

            Target = path;
        }
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private Task CloseAsync() => Context.Operation.RunAsync("Fermeture…", "Fermer", (progress, token) => _browse.UnmountAsync(commit: false, progress, token));

    [RelayCommand]
    private void RestartElevated() => ElevatedRestart.Run(Session, _toolStatus, Context.Dialogs, Context.Log);

    private IReadOnlyList<string> Volumes()
    {
        try
        {
            return Context.Host.OtherVolumes();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Context.Log.Warning($"Volumes non lus : {ex.Message}");
            return [];
        }
    }

    private void Sync(IReadOnlyList<string> targets)
    {
        if (!Targets.SequenceEqual(targets))
        {
            Targets.Clear();
            foreach (var target in targets)
            {
                Targets.Add(target);
            }
        }
    }
}
