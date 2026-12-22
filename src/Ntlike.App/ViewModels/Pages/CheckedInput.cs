using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>Page qui contient des saisies contrôlées en arrière-plan (<see cref="CheckedInput"/>).</summary>
internal interface ICheckedInputOwner
{
    /// <summary>L'utilisateur a modifié la saisie : le preset vient d'être écrit.</summary>
    void OnInputEdited(CheckedInput input);

    /// <summary>Un contrôle commence.</summary>
    void BeginCheck();

    /// <summary>Un contrôle est terminé ou abandonné.</summary>
    void EndCheck();
}

/// <summary>
/// Saisie contrôlée en arrière-plan (fichier à lire, dossier à parcourir). Chaque saisie a son propre contrôle : un partage
/// réseau lent ne retarde ni l'interface ni les autres champs, et une nouvelle modification remplace le contrôle précédent.
/// </summary>
public abstract class CheckedInput : ObservableObject
{
    private CancellationTokenSource? _cancellation;
    private IReadOnlyList<ValidationIssue> _presetIssues = [];
    private SettingCheck _check = SettingCheck.None;
    private bool _isPending;

    private protected CheckedInput(ICheckedInputOwner owner)
    {
        Owner = owner;
    }

    /// <summary>Nom de la saisie dans le résumé des problèmes de la page.</summary>
    public abstract string Label { get; }

    /// <summary>Problèmes signalés, du plus grave au moins grave.</summary>
    public IReadOnlyList<ValidationIssue> Messages => SystemSettingsInspector.Merge(_presetIssues, _check.Issues);

    public bool HasError => Messages.Any(m => m.Severity == IssueSeverity.Error);

    /// <summary>Ce qui sera fait dans l'image, « Vérification… » pendant le contrôle, ou null s'il n'y a rien à annoncer.</summary>
    public string? Effect => _isPending ? "Vérification…" : _check.Effect;

    /// <summary>Gravité de <see cref="Effect"/>, pour son icône : une coche verte seulement s'il n'y a aucune remarque.</summary>
    public LogLevel EffectStatus => _isPending ? LogLevel.Debug : IsActive && Messages.Count == 0 ? LogLevel.Success : LogLevel.Info;

    /// <summary>Contrôle en cours, ou terminé.</summary>
    internal Task Completion { get; private set; } = Task.CompletedTask;

    private protected ICheckedInputOwner Owner { get; }

    /// <summary>Faux si la saisie est désactivée : l'effet annoncé n'aura pas lieu.</summary>
    private protected virtual bool IsActive => true;

    private protected abstract Task<SettingCheck> RunCheckAsync(CancellationToken cancellationToken);

    /// <summary>Problèmes signalés par la validation du preset.</summary>
    internal void SetPresetIssues(IReadOnlyList<ValidationIssue> issues)
    {
        _presetIssues = issues;
        NotifyResultChanged();
    }

    /// <summary>Annule le contrôle en cours et en lance un autre après <paramref name="delay"/>.</summary>
    internal void StartCheck(TimeSpan delay)
    {
        StopCheck();
        _cancellation = new CancellationTokenSource();
        Completion = CheckAsync(delay, _cancellation.Token);
    }

    internal void StopCheck()
    {
        _cancellation?.Cancel();
        _cancellation = null;
    }

    private async Task CheckAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Owner.BeginCheck();

        // Le résultat précédent ne correspond plus à la saisie.
        _isPending = true;
        _check = SettingCheck.None;
        NotifyResultChanged();
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(true);
            }

            var check = await RunCheckAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            Complete(check);
        }
        catch (OperationCanceledException)
        {
            // Saisie modifiée ou page quittée : un autre contrôle prend le relais.
        }
        catch (Exception ex)
        {
            Complete(new SettingCheck(
                [new ValidationIssue(IssueSeverity.Error, RegistryIssueCodes.FileSourceNotFound, $"Vérification impossible : {ex.Message}")],
                Effect: null));
        }
        finally
        {
            Owner.EndCheck();
        }
    }

    private void Complete(SettingCheck check)
    {
        _check = check;
        _isPending = false;
        NotifyResultChanged();
    }

    private void NotifyResultChanged()
    {
        OnPropertyChanged(nameof(Messages));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(Effect));
        OnPropertyChanged(nameof(EffectStatus));
    }
}
