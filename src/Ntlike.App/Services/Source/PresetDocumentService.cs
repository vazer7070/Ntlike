using System.Globalization;
using Ntlike.Core.Import;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.App.Services.Source;

/// <summary>Résumé de la vérification d'un preset.</summary>
/// <param name="Errors">Nombre d'erreurs.</param>
/// <param name="Warnings">Nombre d'avertissements.</param>
public sealed record PresetHealth(int Errors, int Warnings)
{
    public bool HasIssues => Errors + Warnings > 0;

    /// <summary>Problèmes, erreurs d'abord, un par ligne (les premiers seulement s'il y en a beaucoup) ; vide si tout va bien.</summary>
    public string Details { get; init; } = string.Empty;

    /// <summary>« 2 erreurs et 1 avertissement ».</summary>
    public string Text
    {
        get
        {
            var parts = new List<string>();
            if (Errors > 0)
            {
                parts.Add(Errors == 1 ? "1 erreur" : $"{Errors} erreurs");
            }

            if (Warnings > 0)
            {
                parts.Add(Warnings == 1 ? "1 avertissement" : $"{Warnings} avertissements");
            }

            return parts.Count == 0 ? "aucun problème" : string.Join(" et ", parts);
        }
    }
}

/// <summary>
/// Fichier de preset de la fenêtre principale : nouveau, modèles, ouverture (avec conversion des anciens formats et
/// avertissements), enregistrement (avec mise en garde avant de perdre des données ou d'écrire des secrets en clair) et
/// propriétés générales.
/// </summary>
/// <remarks>Toutes les méthodes s'appellent sur le fil de l'interface ; aucune ne laisse sortir d'exception attendue.</remarks>
public sealed class PresetDocumentService
{
    /// <summary>Filtre des boîtes « Ouvrir » et « Enregistrer sous ».</summary>
    public const string FileFilter = "Presets NTLike (*.ntlike.json;*.json)|*.ntlike.json;*.json|Tous les fichiers (*.*)|*.*";

    private const int MaxListedIssues = 6;
    private const int MaxHealthDetails = 10;

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly ProjectSession _session;
    private readonly IPresetFileStore _files;
    private readonly IPresetDialogs _presetDialogs;
    private readonly IDialogService _dialogs;
    private readonly IAppSettingsStore _settingsStore;
    private readonly ActivityLog _log;
    private readonly PresetHistory? _history;

    /// <summary>Propriétés inconnues du fichier ouvert : elles disparaîtraient si ce fichier était remplacé.</summary>
    private IReadOnlyList<string> _unknownProperties = [];
    private string? _unknownPropertiesFile;
    private bool _plainSecretsAccepted;

    /// <summary>Contenu du fichier ouvert quand il a été lu ou écrit ; null si on ne le sait pas.</summary>
    private string? _fingerprint;

    public PresetDocumentService(
        ProjectSession session,
        IPresetFileStore files,
        IPresetDialogs presetDialogs,
        IDialogService dialogs,
        IAppSettingsStore settingsStore,
        ActivityLog log,
        PresetHistory? history = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _presetDialogs = presetDialogs ?? throw new ArgumentNullException(nameof(presetDialogs));
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _history = history;
    }

    /// <summary>Résultat de la dernière vérification (après une ouverture ou un enregistrement), ou null.</summary>
    public PresetHealth? Health { get; private set; }

    /// <summary>Nouvelle vérification disponible, ou vérification oubliée (nouveau preset).</summary>
    public event EventHandler? HealthChanged;

    /// <summary>Le nom, la description ou l'auteur du preset courant ont changé.</summary>
    public event EventHandler? PropertiesChanged;

    /// <summary>Faux si l'utilisateur refuse d'abandonner des modifications non enregistrées.</summary>
    public bool ConfirmDiscard() =>
        !_session.IsDirty || _dialogs.Confirm("Preset non enregistré", $"Abandonner les modifications de « {_session.Preset.Name} » ?");

    /// <summary>Remplace le preset courant par un preset vide, du même système.</summary>
    public void CreateEmpty() => CreateEmpty(_session.Preset.System);

    /// <summary>Remplace le preset courant par un preset vide pour les images de ce système.</summary>
    /// <returns>Faux si l'utilisateur garde ses modifications non enregistrées.</returns>
    public bool CreateEmpty(PresetSystem system)
    {
        if (!ConfirmDiscard())
        {
            return false;
        }

        Replace(PresetTemplates.CreateEmpty(system, DateTimeOffset.Now), path: null, unknownProperties: []);
        SetHealth(null);
        _log.Info("Nouveau preset.");
        return true;
    }

    /// <summary>Propose les modèles livrés avec NTLike et ouvre une copie de celui qui est choisi.</summary>
    public void CreateFromTemplate()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        try
        {
            // Les modèles de l'image ouverte d'abord ; sans image, ceux du système du preset.
            var system = string.IsNullOrEmpty(_session.SourcePath) ? _session.Preset.System : _session.LinuxImage is null ? PresetSystem.Windows : PresetSystem.Linux;
            if (_presetDialogs.ChooseTemplate(PresetTemplates.For(system)) is not { } choice)
            {
                return;
            }

            var preset = PresetTemplates.Create(choice.TemplateId, DateTimeOffset.Now);
            preset.Name = string.IsNullOrWhiteSpace(choice.Name) ? preset.Name : choice.Name.Trim();

            // L'auteur du modèle n'est pas celui du nouveau preset.
            preset.Author = null;
            Replace(preset, path: null, unknownProperties: []);
            _log.Success($"Nouveau preset « {preset.Name} » créé à partir du modèle « {choice.TemplateId} ».");
            CheckHealth();
        }
        catch (Exception ex) when (ex is PresetFormatException or KeyNotFoundException)
        {
            _log.Error(ex.Message);
            _dialogs.ShowError("Nouveau preset", ex.Message);
        }
    }

    /// <summary>Demande un fichier puis l'ouvre.</summary>
    public void Open()
    {
        if (!ConfirmDiscard())
        {
            return;
        }

        if (_dialogs.OpenFile("Ouvrir un preset", FileFilter, _session.Settings.LastPresetDirectory) is { } path)
        {
            Open(path);
        }
    }

    /// <summary>Ouvre un fichier de preset, sans demander de confirmation.</summary>
    /// <returns>Faux si le fichier est illisible : le preset courant est alors conservé.</returns>
    public bool Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        LoadedPreset loaded;
        try
        {
            loaded = _files.Load(path);
        }
        catch (Exception ex) when (ex is PresetFormatException or IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            _dialogs.ShowError("Ouvrir un preset", $"{path}\n{ex.Message}");
            return false;
        }

        var unknown = loaded.Issues
            .Where(i => i.Code == PresetIssueCodes.UnknownProperty)
            .Select(i => i.Path is { Length: > 0 } property ? property : i.Message)
            .ToList();
        Replace(loaded.Preset, path, unknown);
        _fingerprint = _files.Fingerprint(path);
        Remember(path);
        _log.Success($"Preset ouvert : {path}");
        ReportLoad(loaded);
        CheckHealth();
        return true;
    }

    /// <summary>Enregistre dans le fichier courant, ou demande où enregistrer un nouveau preset.</summary>
    /// <returns>Vrai si le preset a été écrit.</returns>
    public bool Save() => _session.PresetPath is { } path ? Write(path) : SaveAs();

    /// <summary>Demande un fichier puis enregistre.</summary>
    /// <returns>Vrai si le preset a été écrit.</returns>
    public bool SaveAs()
    {
        var fileName = MakeFileName(_session.Preset.Name) + PresetSerializer.FileExtension;
        return _dialogs.SaveFile("Enregistrer le preset", FileFilter, fileName, _session.Settings.LastPresetDirectory) is { } path && Write(path);
    }

    /// <summary>Modifie le nom, la description et l'auteur du preset courant.</summary>
    public void EditProperties()
    {
        var preset = _session.Preset;
        var current = new PresetProperties(preset.Name, preset.Description, preset.Author);
        if (_presetDialogs.EditProperties(current with { Details = DescribeFile(preset, _session.PresetPath) }) is not { } edited || string.IsNullOrWhiteSpace(edited.Name))
        {
            return;
        }

        var cleaned = new PresetProperties(edited.Name.Trim(), NullIfBlank(edited.Description), NullIfBlank(edited.Author));
        if (cleaned == current)
        {
            return;
        }

        preset.Name = cleaned.Name;
        preset.Description = cleaned.Description;
        preset.Author = cleaned.Author;
        _session.MarkDirty();
        PropertiesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Vérifie le preset courant avec les catalogues de NTLike et l'édition sélectionnée, et résume le résultat.</summary>
    public PresetHealth CheckHealth()
    {
        var issues = PresetValidator.Validate(_session.Preset, PresetValidationContexts.FromCatalogs(_session.SelectedEdition));
        var problems = issues.Where(i => i.Severity >= IssueSeverity.Warning).OrderByDescending(i => i.Severity).ToList();
        var errors = problems.Count(i => i.Severity == IssueSeverity.Error);
        var health = new PresetHealth(errors, problems.Count - errors)
        {
            Details = problems.Count switch
            {
                0 => string.Empty,
                1 => problems[0].Message,
                _ => string.Join('\n', problems.Take(MaxHealthDetails).Select(i => $"• {i.Message}"))
                    + (problems.Count > MaxHealthDetails ? $"\n… et {problems.Count - MaxHealthDetails} autre(s)." : string.Empty),
            },
        };
        if (health.HasIssues && health != Health)
        {
            _log.Warning($"Preset : {health.Text}.");
        }

        SetHealth(health);
        return health;
    }

    private bool Write(string path)
    {
        var preset = _session.Preset;
        var reasons = new List<string>();
        var losesProperties = _unknownProperties.Count > 0 && WinPath.EqualsPath(path, _unknownPropertiesFile);
        if (losesProperties)
        {
            reasons.Add(
                "Propriétés inconnues de cette version, qui seront perdues : " + ListOf(_unknownProperties) + ".");
        }

        var hasPlainSecrets = !_plainSecretsAccepted && PresetSecrets.HasPlainSecrets(preset);
        if (hasPlainSecrets)
        {
            reasons.Add("Le fichier contiendra des mots de passe ou des jetons en clair.");
        }

        if (_fingerprint is not null && WinPath.EqualsPath(path, _session.PresetPath) && _files.Fingerprint(path) is { } current && current != _fingerprint)
        {
            reasons.Add("Le fichier a changé depuis son ouverture : ces changements seront perdus.");
        }

        if (reasons.Count > 0)
        {
            switch (_presetDialogs.ConfirmSave(new PresetSaveWarning(path, reasons, ReplacesFile: WinPath.EqualsPath(path, _session.PresetPath))))
            {
                case PresetSaveChoice.SaveAs:
                    _plainSecretsAccepted |= hasPlainSecrets;
                    return SaveAs();
                case PresetSaveChoice.Cancel:
                    return false;
            }
        }

        var previousDates = (preset.CreatedAt, preset.ModifiedAt);
        try
        {
            preset.ModifiedAt = DateTimeOffset.Now;
            preset.CreatedAt ??= preset.ModifiedAt;
            KeepPrevious(path);
            _files.Save(path, preset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            (preset.CreatedAt, preset.ModifiedAt) = previousDates;
            _log.Error(ex.Message);
            _dialogs.ShowError("Enregistrer le preset", ex.Message);
            return false;
        }

        _plainSecretsAccepted |= hasPlainSecrets;
        if (losesProperties)
        {
            _unknownProperties = [];
        }

        _fingerprint = _files.Fingerprint(path);
        _session.PresetPath = path;
        _session.IsDirty = false;
        Remember(path);
        _log.Success($"Preset enregistré : {path}");
        CheckHealth();
        return true;
    }

    /// <summary>Conversion de format et problèmes de lecture : journal, et une boîte de dialogue pour les problèmes.</summary>
    /// <summary>L'historique est un filet : son échec n'empêche pas l'enregistrement.</summary>
    private void KeepPrevious(string path)
    {
        try
        {
            _history?.Keep(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            _log.Warning($"Version précédente non gardée : {ex.Message}");
        }
    }

    /// <summary>Change les réglages du preset ouvert (import, version précédente) ; son fichier ne change qu'à l'enregistrement.</summary>
    /// <param name="preset">Nouveaux réglages.</param>
    /// <param name="name">Nom du changement dans « Annuler ».</param>
    public void ReplaceContent(Preset preset, string name)
    {
        _plainSecretsAccepted = false;
        _session.ReplaceContent(preset);
        PropertiesChanged?.Invoke(this, EventArgs.Empty);
        _session.MarkDirty(name);
        CheckHealth();
    }

    /// <summary>Reprend un preset non enregistré et le fichier auquel il était lié.</summary>
    public void Recover(Preset preset, string? path)
    {
        Replace(preset, path, unknownProperties: WinPath.EqualsPath(path, _unknownPropertiesFile) ? _unknownProperties : []);
        _session.MarkDirty();
        CheckHealth();
    }

    private void ReportLoad(LoadedPreset loaded)
    {
        var warnings = loaded.Issues.Where(i => i.Severity >= IssueSeverity.Warning).ToList();
        foreach (var issue in loaded.Issues)
        {
            var text = $"{issue.Code} : {issue.Message}";
            if (issue.Severity >= IssueSeverity.Warning)
            {
                _log.Warning(text);
            }
            else
            {
                _log.Info(text);
            }
        }

        if (loaded.WasMigrated)
        {
            // Le fichier n'est pas modifié : le preset reste « à enregistrer ».
            _session.MarkDirty();
            _log.Info($"Preset converti du format {loaded.SourceSchemaVersion} au format {Preset.CurrentSchemaVersion}, à enregistrer.");
        }

        if (warnings.Count > 0)
        {
            var listed = warnings.Take(MaxListedIssues).Select(i => "• " + i.Message);
            var more = warnings.Count > MaxListedIssues ? $"\n… et {warnings.Count - MaxListedIssues} autre(s), dans le journal." : string.Empty;
            _dialogs.ShowWarning(
                "Preset ouvert",
                (warnings.Count == 1 ? "1 problème de lecture :" : $"{warnings.Count} problèmes de lecture :") + "\n" + string.Join('\n', listed) + more);
        }
    }

    private void Replace(Preset preset, string? path, IReadOnlyList<string> unknownProperties)
    {
        _unknownProperties = unknownProperties;
        _unknownPropertiesFile = path;
        _plainSecretsAccepted = false;
        _fingerprint = null;
        Health = null;
        _session.LoadPreset(preset, path);
        PropertiesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetHealth(PresetHealth? health)
    {
        Health = health;
        HealthChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Remember(string path)
    {
        var settings = _session.Settings;
        settings.AddRecentPreset(path);
        settings.LastPresetDirectory = Path.GetDirectoryName(path);
        try
        {
            _settingsStore.Save(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"Réglages de NTLike non enregistrés : {ex.Message}");
        }
    }

    private static string ListOf(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(MaxListedIssues)) + (names.Count > MaxListedIssues ? $" et {names.Count - MaxListedIssues} autre(s)" : string.Empty);

    private static string DescribeFile(Preset preset, string? path)
    {
        var lines = new List<string> { path ?? "Non enregistré" };
        var dates = new List<string>();
        if (preset.CreatedAt is { } created)
        {
            dates.Add($"créé le {created.LocalDateTime.ToString("d MMMM yyyy", French)}");
        }

        if (preset.ModifiedAt is { } modified)
        {
            dates.Add($"enregistré le {modified.LocalDateTime.ToString("d MMMM yyyy 'à' HH:mm", French)}");
        }

        if (dates.Count > 0)
        {
            var text = string.Join(", ", dates);
            lines.Add(char.ToUpper(text[0], French) + text[1..]);
        }

        return string.Join('\n', lines);
    }

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Nom de fichier déduit du nom du preset (caractères interdits remplacés, longueur limitée).</summary>
    internal static string MakeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['\\', '/', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var cleaned = new string(name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (cleaned.Length > 100)
        {
            cleaned = cleaned[..100].TrimEnd(' ', '.');
        }

        return cleaned.Length == 0 ? "preset" : cleaned;
    }
}
