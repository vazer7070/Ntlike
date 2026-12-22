using CommunityToolkit.Mvvm.ComponentModel;
using Ntlike.App.Services.Integrate;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Integrate;

/// <summary>
/// Ligne d'une liste de fichiers à intégrer (mise à jour, source de pilotes, application) : chemin, activation et remarques.
/// L'objet du preset est modifié directement ; les lignes sont recréées quand le preset est remplacé.
/// </summary>
public abstract class IntegrationItem : ObservableObject
{
    private readonly Action _changed;

    /// <param name="changed">Appelé après chaque modification du preset.</param>
    private protected IntegrationItem(Action changed)
    {
        _changed = changed;
        Issues.PropertyChanged += (_, _) => RefreshAttention();
    }

    /// <summary>Emplacement du fichier ou du dossier (créé par la classe dérivée).</summary>
    public PathFieldViewModel Path
    {
        get;
        private protected init
        {
            field = value;
            field.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PathFieldViewModel.Error))
                {
                    RefreshAttention();
                }
            };
        }
    } = null!;

    /// <summary>Remarques sur l'élément, en plus de l'erreur de saisie du chemin.</summary>
    public IssueListViewModel Issues { get; } = new();

    /// <summary>Nom du fichier (sans l'empreinte du catalogue Microsoft) ou du dossier.</summary>
    public virtual string Name =>
        WinPath.GetFileName(ModelPath) is { Length: > 0 } name ? IntegrationText.WithoutHash(name)
        : ModelPath.Length > 0 ? ModelPath
        : "(chemin à indiquer)";

    /// <summary>Dossier parent, pour distinguer deux éléments de même nom.</summary>
    public string? Location => WinPath.GetDirectoryName(ModelPath);

    public bool Enabled
    {
        get => ModelEnabled;
        set
        {
            if (ModelEnabled != value)
            {
                ModelEnabled = value;
                OnPropertyChanged();
                Changed();
            }
        }
    }

    /// <summary>Erreur ou avertissement à signaler dans la liste.</summary>
    public bool NeedsAttention => AttentionSeverity >= IssueSeverity.Warning;

    public IssueSeverity? AttentionSeverity => FieldError is not null ? IssueSeverity.Error : Issues.Highest;

    public string? AttentionGlyph => AttentionSeverity is { } severity ? IssueLine.GlyphFor(severity) : null;

    /// <summary>Tous les messages, un par ligne (infobulle).</summary>
    public string? AttentionText => (FieldError, Issues.Text) switch
    {
        ({ } error, { } issues) => error + "\n" + issues,
        var (error, issues) => error ?? issues,
    };

    /// <summary>Erreur de saisie déjà affichée près d'un champ, ou null.</summary>
    private protected virtual string? FieldError => Path.Error;

    private protected abstract string ModelPath { get; }

    private protected abstract bool ModelEnabled { get; set; }

    /// <summary>Le preset vient d'être modifié.</summary>
    private protected void Changed() => _changed();

    /// <summary>À appeler quand le chemin a changé.</summary>
    private protected virtual void PathChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Location));
        Changed();
    }

    /// <summary>À appeler quand <see cref="FieldError"/> a pu changer.</summary>
    private protected void RefreshAttention()
    {
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(AttentionSeverity));
        OnPropertyChanged(nameof(AttentionGlyph));
        OnPropertyChanged(nameof(AttentionText));
    }
}
