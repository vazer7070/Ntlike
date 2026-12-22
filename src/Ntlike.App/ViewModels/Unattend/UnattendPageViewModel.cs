using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Unattend;

/// <summary>
/// Base des pages « Fichier de réponses » et « Domaine » : rechargement du preset et contrôle en arrière-plan, relancé après
/// chaque modification.
/// </summary>
public abstract class UnattendPageViewModel : PageViewModel
{
    private readonly UnattendChecker _checker;
    private readonly LatestTask _check = new();

    protected UnattendPageViewModel(ProjectSession session, UnattendChecker checker)
        : base(session)
    {
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
        session.PresetReplaced += (_, _) =>
        {
            Load();
            StartCheck(TimeSpan.Zero);
        };
        session.PropertyChanged += (_, e) =>
        {
            // Dossier du preset, support et édition visée.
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

    /// <summary>Affiche les remarques des sections <c>unattend</c> et <c>domain</c>.</summary>
    protected abstract void ShowIssues(IReadOnlyList<ValidationIssue> issues);

    protected virtual void OnSessionChanged()
    {
    }

    /// <summary>À appeler après chaque modification du preset.</summary>
    protected virtual void OnEdited()
    {
        Session.MarkDirty();
        StartCheck(EditDelay);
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
