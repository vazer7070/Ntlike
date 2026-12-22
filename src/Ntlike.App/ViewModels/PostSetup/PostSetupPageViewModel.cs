using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.PostSetup;

namespace Ntlike.App.ViewModels.PostSetup;

/// <summary>
/// Base des pages « Logiciels », « Post-installation » et « Commandes » : rechargement du preset et contrôle en arrière-plan,
/// relancé après chaque modification.
/// </summary>
public abstract class PostSetupPageViewModel : PageViewModel
{
    private readonly PostSetupChecker _checker;
    private readonly LatestTask _check = new();

    protected PostSetupPageViewModel(ProjectSession session, PostSetupChecker checker)
        : base(session)
    {
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += (_, e) =>
        {
            // Valeurs des jetons et édition visée.
            if (e.PropertyName is nameof(ProjectSession.PresetPath) or nameof(ProjectSession.MediaRoot) or nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
            {
                OnSessionChanged();
                StartCheck(EditDelay);
            }
        };
    }

    /// <summary>Délai avant un traitement pendant une saisie (nul dans les tests).</summary>
    internal TimeSpan EditDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Fin du contrôle en cours.</summary>
    internal Task Check => _check.Completion;

    protected bool IsActive { get; private set; }

    public override Task OnActivatedAsync()
    {
        IsActive = true;
        Load();
        return StartCheck(TimeSpan.Zero);
    }

    public override void OnDeactivated()
    {
        IsActive = false;
        _check.Cancel();
    }

    /// <summary>Relit le preset.</summary>
    protected abstract void Load();

    protected abstract void ShowIssues(IReadOnlyList<LocatedIssue> issues);

    protected virtual void OnSessionChanged()
    {
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    protected virtual void OnEdited()
    {
        Session.MarkDirty();
        StartCheck(EditDelay);
    }

    private void Reload()
    {
        Load();
        StartCheck(TimeSpan.Zero);
    }

    private Task StartCheck(TimeSpan delay) => !IsActive
        ? Task.CompletedTask
        : _check.Start(async token =>
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, token);
            }

            var issues = await _checker.CheckAsync(Session, token);
            token.ThrowIfCancellationRequested();
            ShowIssues(issues);
        });
}
