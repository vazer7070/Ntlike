using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Registry;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Catalog;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.App.ViewModels.Pages;

/// <summary>
/// Page « Réglages » : catalogue des réglages de registre prêts à l'emploi, avec leur applicabilité à l'édition visée, les
/// incompatibilités et le détail exact de ce qui sera écrit. Écrit les identifiants dans <c>registry.tweaks</c>.
/// </summary>
public sealed partial class TweaksViewModel : PageViewModel
{
    /// <summary>Catégorie des identifiants du preset absents du catalogue.</summary>
    public const string UnknownCategory = "Inconnus du catalogue";

    private readonly IDialogService _dialogs;
    private readonly IMessenger _messenger;
    private readonly PresetSectionValidator _validator;
    private readonly TweakCatalog _catalog = TweakCatalog.Default;

    /// <summary>Avertissements propres à l'édition visée (ex. réglage peu fiable sur cette build), par identifiant.</summary>
    private Dictionary<string, List<string>> _targetWarnings = new(StringComparer.OrdinalIgnoreCase);

    public TweaksViewModel(ProjectSession session, IDialogService dialogs, IMessenger messenger, PresetSectionValidator validator)
        : base(session)
    {
        _dialogs = dialogs;
        _messenger = messenger;
        _validator = validator;
        Checklist = new ChecklistViewModel(ConfirmRisky) { EmptyText = "Aucun réglage dans le catalogue." };
        Checklist.ItemChanged += OnItemChanged;
        Checklist.PropertyChanged += OnChecklistPropertyChanged;
        session.PresetReplaced += (_, _) => Reload();
        session.PropertyChanged += OnSessionPropertyChanged;
        Reload();
    }

    public override string Title => "Réglages";

    public override string? Subtitle => "Réglages de registre prêts à l'emploi : confidentialité, interface, mises à jour, sécurité…";

    public override string Glyph => "\uE9E9";

    public override NavGroup Group => NavGroup.Configure;

    public override int Order => 10;

    /// <summary>Liste filtrable des réglages.</summary>
    public ChecklistViewModel Checklist { get; }

    /// <summary>Détail du réglage sélectionné, ou null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(DetailsHeader))]
    private TweakDetails? _details;

    public bool HasDetails => Details is not null;

    /// <summary>En-tête du détail repliable (fenêtre étroite).</summary>
    public string DetailsHeader => Details is null ? "Détail du réglage" : $"Détail : {Details.Name}";

    /// <summary>Vrai si une édition est choisie ou montée : les limites de build et d'édition sont vérifiées.</summary>
    public bool HasTarget => TargetEdition.Of(Session) is not null;

    /// <summary>Édition pour laquelle les réglages sont vérifiés, ou explication s'il n'y en a pas.</summary>
    public string TargetText => TargetEdition.Describe(Session) is { } edition
        ? $"Réglages vérifiés pour {edition}. Ceux qui ne s'y appliquent pas sont grisés."
        : "Aucune édition choisie : les limites de build et d'édition sont indiquées, mais pas vérifiées.";

    /// <summary>Relit le preset (chargement, nouveau preset).</summary>
    public void Reload()
    {
        var selectedId = Checklist.SelectedItem?.Id;
        _targetWarnings = ReadTargetWarnings();
        var tweaks = PresetTweaks;
        var items = _catalog.Entries.Select(CreateItem).ToList();
        items.AddRange(tweaks
            .Where(id => !string.IsNullOrWhiteSpace(id) && !_catalog.Contains(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(CreateUnknownItem));
        Checklist.SetItems(items);
        var selected = tweaks.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Checklist.SetChecked(i => selected.Contains(i.Id));
        StatusMessage = null;
        RefreshNotes();

        // Un réglage est toujours sélectionné : le détail montre d'emblée ce que la page fait.
        Checklist.SelectedItem = (selectedId is null ? null : Checklist.Find(selectedId)) ?? Checklist.AllItems.FirstOrDefault();
        UpdateDetails();
        RecommendedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Coche les réglages recommandés qui s'appliquent à l'édition visée.</summary>
    [RelayCommand(CanExecute = nameof(CanSelectRecommended))]
    private void Recommended()
    {
        var recommended = _catalog.Recommended.Select(e => Checklist.Find(e.Id)).OfType<ChecklistItem>().ToList();
        var missing = recommended.Where(i => i.IsAvailable && !i.IsChecked).ToList();
        foreach (var item in missing)
        {
            item.IsChecked = true;
        }

        var added = missing.Count(i => i.IsChecked);
        var skipped = recommended.Count(i => !i.IsAvailable);
        StatusMessage = (added switch
        {
            0 => "Aucun réglage ajouté.",
            1 => "1 réglage recommandé ajouté.",
            _ => $"{added} réglages recommandés ajoutés.",
        }) + (skipped switch
        {
            0 => string.Empty,
            1 => " 1 autre ne s'applique pas à l'édition visée.",
            _ => $" {skipped} autres ne s'appliquent pas à l'édition visée.",
        });
    }

    private bool CanSelectRecommended() =>
        _catalog.Recommended.Any(e => Checklist.Find(e.Id) is { IsAvailable: true, IsChecked: false });

    [RelayCommand]
    private void GoToSource() => _messenger.Send(new NavigateToPageNamedRequest(ImageStatusViewModel.SourcePageTypeName));

    private List<string> PresetTweaks => Session.Preset.Registry.Tweaks;

    private bool IsInPreset(string id) => PresetTweaks.Any(t => string.Equals(t?.Trim(), id, StringComparison.OrdinalIgnoreCase));

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ProjectSession.SelectedEdition) or nameof(ProjectSession.Mounted))
        {
            _targetWarnings = ReadTargetWarnings();
            RefreshNotes();
            UpdateDetails();
            OnPropertyChanged(nameof(HasTarget));
            OnPropertyChanged(nameof(TargetText));
            RecommendedCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnChecklistPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChecklistViewModel.SelectedItem))
        {
            UpdateDetails();
        }
    }

    private void OnItemChanged(object? sender, ChecklistItemChangedEventArgs e)
    {
        if (e.IsChecked)
        {
            if (IsInPreset(e.Item.Id))
            {
                return;
            }

            if (!ResolveConflicts(e.Item))
            {
                e.Item.IsChecked = false;
                return;
            }

            PresetTweaks.Add(e.Item.Id);
        }
        else if (PresetTweaks.RemoveAll(t => string.Equals(t?.Trim(), e.Item.Id, StringComparison.OrdinalIgnoreCase)) == 0)
        {
            return;
        }

        Session.MarkDirty();
        StatusMessage = null;
        RefreshNotes();
        UpdateDetails();
        RecommendedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Deux réglages incompatibles écrivent la même valeur : propose de décocher l'autre. Faux si l'utilisateur préfère garder
    /// le réglage déjà choisi.
    /// </summary>
    private bool ResolveConflicts(ChecklistItem item)
    {
        var others = ConflictsOf(item.Id).Where(o => IsInPreset(o.Id)).ToList();
        if (others.Count == 0)
        {
            return true;
        }

        var names = string.Join(" et ", others.Select(o => $"« {o.Name} »"));
        if (!_dialogs.Confirm(
                "Réglages incompatibles",
                $"« {item.Name} » et {names} modifient la même valeur de registre : appliqués ensemble, le dernier l'emporterait.\n\n" +
                $"Décocher {names} et garder « {item.Name} » ?"))
        {
            return false;
        }

        foreach (var other in others)
        {
            if (Checklist.Find(other.Id) is { } otherItem)
            {
                otherItem.IsChecked = false;
            }
        }

        return true;
    }

    /// <summary>Réglages déclarés incompatibles avec un réglage, dans un sens ou dans l'autre.</summary>
    private IEnumerable<TweakEntry> ConflictsOf(string id)
    {
        var entry = _catalog.Find(id);
        return entry is null
            ? []
            : _catalog.Entries.Where(o => !ReferenceEquals(o, entry)
                && (entry.Conflicts.Contains(o.Id, StringComparer.OrdinalIgnoreCase) || o.Conflicts.Contains(entry.Id, StringComparer.OrdinalIgnoreCase)));
    }

    private bool ConfirmRisky(IReadOnlyList<ChecklistItem> items)
    {
        if (!Session.Settings.ConfirmRiskyRemovals)
        {
            return true;
        }

        var lines = items.Select(i => $"• {i.Name} — {i.Description}");
        return _dialogs.Confirm(
            items.Count == 1 ? "Réglage risqué" : "Réglages risqués",
            string.Join("\n", lines) + "\n\n" +
            (items.Count == 1
                ? "Ce réglage affaiblit la sécurité ou la stabilité du système. L'ajouter quand même ?"
                : "Ces réglages affaiblissent la sécurité ou la stabilité du système. Les ajouter quand même ?"),
            isDanger: true);
    }

    private static ChecklistItem CreateItem(TweakEntry entry) => new(entry.Id, entry.Name)
    {
        Description = entry.Description,
        Category = entry.Category,
        Risk = entry.Risk,
        Notes = CatalogText.WithoutReferences(entry.Notes),
        Tag = entry,
        Keywords = [.. entry.Tags, .. entry.AllOperations().SelectMany(o => new[] { o.Key, o.Name ?? string.Empty }).Distinct(StringComparer.OrdinalIgnoreCase)],
    };

    private static ChecklistItem CreateUnknownItem(string id) => new(id, id)
    {
        Category = UnknownCategory,
        Risk = RiskLevel.Caution,
        Description = "Ce réglage figure dans le preset, mais pas dans le catalogue de cette version de NTLike.",
    };

    /// <summary>Met à jour l'applicabilité et la remarque affichée sous le nom de chaque réglage.</summary>
    private void RefreshNotes()
    {
        var target = TargetEdition.Of(Session);
        foreach (var item in Checklist.AllItems)
        {
            if (item.Tag is not TweakEntry entry)
            {
                item.StatusNote = "Inconnu du catalogue : la création du plan échouera tant qu'il est coché.";
                continue;
            }

            var resolution = entry.Resolve(target?.Build, target);
            item.IsAvailable = resolution.IsApplicable;
            item.StatusNote = NotApplicableReason(resolution)
                ?? ActiveConflict(item)
                ?? _targetWarnings.GetValueOrDefault(entry.Id)?.FirstOrDefault()
                ?? (target is null || resolution.EditionUnknown ? LimitsOf(entry) : null);
        }
    }

    private string? ActiveConflict(ChecklistItem item)
    {
        if (!item.IsChecked)
        {
            return null;
        }

        var other = ConflictsOf(item.Id).FirstOrDefault(o => IsInPreset(o.Id));
        return other is null ? null : $"Incompatible avec « {other.Name} », également coché.";
    }

    private string? NotApplicableReason(TweakResolution resolution) => resolution.Applicability switch
    {
        TweakApplicability.BuildNotSupported =>
            $"Ne s'applique pas à la build {TargetEdition.Of(Session)?.Build} ({TargetEdition.BuildRange(resolution.Entry.MinBuild, resolution.Entry.MaxBuild)}).",
        TweakApplicability.EditionNotSupported =>
            $"Ne s'applique pas à l'édition visée (réservé à : {TargetEdition.EditionList(resolution.Entry.Editions)}).",
        _ => null,
    };

    /// <summary>Limites de build et d'édition d'un réglage, ou null s'il s'applique partout.</summary>
    private static string? LimitsOf(TweakEntry entry)
    {
        var parts = new List<string>();
        if (TargetEdition.BuildRange(entry.MinBuild, entry.MaxBuild) is { } builds)
        {
            parts.Add(builds);
        }

        if (entry.Editions.Count > 0)
        {
            parts.Add((entry.Editions.Count == 1 ? "édition " : "éditions ") + TargetEdition.EditionList(entry.Editions));
        }

        return parts.Count == 0 ? null : "Seulement : " + string.Join(" ; ", parts) + ".";
    }

    /// <summary>
    /// Avertissements du validateur de presets pour chaque réglage du catalogue et l'édition visée : les règles restent dans
    /// Ntlike.Core, et l'utilisateur les voit avant même de cocher.
    /// </summary>
    private Dictionary<string, List<string>> ReadTargetWarnings()
    {
        var preset = new Preset();
        preset.Registry.Tweaks.AddRange(_catalog.Entries.Select(e => e.Id));
        const string prefix = "registry.tweaks[";
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var issue in _validator.Validate(preset, prefix).Where(i => i.Severity >= IssueSeverity.Warning))
        {
            var end = issue.Path!.IndexOf(']', StringComparison.Ordinal);
            if (end > prefix.Length && int.TryParse(issue.Path[prefix.Length..end], out var index) && index < preset.Registry.Tweaks.Count)
            {
                var id = preset.Registry.Tweaks[index];
                if (!result.TryGetValue(id, out var messages))
                {
                    result[id] = messages = [];
                }

                messages.Add(issue.Message);
            }
        }

        return result;
    }

    private void UpdateDetails() =>
        Details = Checklist.SelectedItem is { } item ? CreateDetails(item) : null;

    private TweakDetails CreateDetails(ChecklistItem item)
    {
        if (item.Tag is not TweakEntry entry)
        {
            return new TweakDetails
            {
                Item = item,
                Warnings = ["Vérifiez l'orthographe de l'identifiant dans le preset, ou décochez ce réglage pour le retirer."],
            };
        }

        var target = TargetEdition.Of(Session);
        var resolution = entry.Resolve(target?.Build, target);
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(entry.ApplyWarning))
        {
            warnings.Add(entry.ApplyWarning.Trim());
        }

        // Le validateur répète la mise en garde de quelques réglages du catalogue : ne pas l'afficher deux fois.
        if (_targetWarnings.TryGetValue(entry.Id, out var messages) && (warnings.Count == 0 || entry.Risk < RiskLevel.Risky))
        {
            warnings.AddRange(messages);
        }

        if (entry.UcpdProtected)
        {
            warnings.Add("Valeur protégée par Windows (UCPD) : NTLike l'écrit directement dans la ruche hors ligne, mais le script PowerShell exporté n'y parvient pas sur un ordinateur récent.");
        }

        warnings.AddRange(ConflictsOf(entry.Id).Select(o => $"Incompatible avec « {o.Name} » : un seul des deux peut être appliqué."));

        return new TweakDetails
        {
            Item = item,
            Entry = entry,
            NotApplicableReason = NotApplicableReason(resolution),
            Limits = LimitsOf(entry),
            Warnings = warnings,
            Sections = CreateSections(entry, resolution, target is not null),
            OnlineScript = entry.HasOnlinePart ? entry.SetupCompleteScript!.Trim() : null,
        };
    }

    private static List<TweakDetailsSection> CreateSections(TweakEntry entry, TweakResolution resolution, bool hasTarget)
    {
        if (entry.Variants.Count == 0)
        {
            return [new TweakDetailsSection("Écrit dans l'image", null, RegistryKeyGroup.Group(entry.Operations))];
        }

        // Variantes par édition : celle de l'édition visée d'abord, puis les autres pour information.
        var covered = TargetEdition.EditionList(entry.Variants.SelectMany(v => v.Editions).Distinct(StringComparer.OrdinalIgnoreCase));
        var known = hasTarget && resolution.IsApplicable && !resolution.EditionUnknown;
        var sections = new List<TweakDetailsSection>();
        var fallback = new TweakDetailsSection(
            known && resolution.Variant is null ? "Écrit dans l'image (édition visée)" : $"Autres éditions que {covered}",
            known ? null : "Appliqué aussi quand l'édition n'est pas connue.",
            RegistryKeyGroup.Group(entry.Operations));
        sections.Add(fallback);
        foreach (var variant in entry.Variants)
        {
            var isTarget = known && ReferenceEquals(variant, resolution.Variant);
            var section = new TweakDetailsSection(
                isTarget ? $"Écrit dans l'image (édition visée : {TargetEdition.EditionList(variant.Editions)})" : $"Éditions {TargetEdition.EditionList(variant.Editions)}",
                string.IsNullOrWhiteSpace(variant.Notes) ? null : variant.Notes.Trim(),
                RegistryKeyGroup.Group(variant.Operations));
            if (isTarget)
            {
                sections.Insert(0, section);
            }
            else
            {
                sections.Add(section);
            }
        }

        return sections;
    }
}

/// <summary>Partie du détail d'un réglage : opérations écrites pour certaines éditions.</summary>
/// <param name="Title">Titre français.</param>
/// <param name="Note">Remarque, ou null.</param>
/// <param name="Groups">Opérations regroupées par clé.</param>
public sealed record TweakDetailsSection(string Title, string? Note, IReadOnlyList<RegistryKeyGroup> Groups);

/// <summary>Détail d'un réglage : ce qu'il fait, ses limites et ce qui sera écrit exactement.</summary>
public sealed class TweakDetails
{
    /// <summary>Ligne correspondante de la liste.</summary>
    public required ChecklistItem Item { get; init; }

    /// <summary>Entrée du catalogue ; null pour un identifiant inconnu.</summary>
    public TweakEntry? Entry { get; init; }

    public string Name => Item.Name;

    public string Id => Item.Id;

    public string? Description => Item.Description;

    public string? Category => Item.Category;

    public RiskLevel Risk => Item.Risk;

    /// <summary>Remarques techniques du catalogue.</summary>
    public string? Notes => Item.Notes;

    /// <summary>Raison pour laquelle le réglage ne s'applique pas à l'édition visée, ou null.</summary>
    public string? NotApplicableReason { get; init; }

    /// <summary>Limites de build et d'édition, ou null.</summary>
    public string? Limits { get; init; }

    /// <summary>Mises en garde.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Opérations de registre, par édition.</summary>
    public IReadOnlyList<TweakDetailsSection> Sections { get; init; } = [];

    /// <summary>Script exécuté sur le poste installé, ou null.</summary>
    public string? OnlineScript { get; init; }

    /// <summary>Une partie des valeurs est écrite à la première ouverture de session de chaque utilisateur.</summary>
    public bool HasDeferredPart => Entry?.UserClasses == true;
}
