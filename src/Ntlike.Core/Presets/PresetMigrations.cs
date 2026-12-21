using System.Text.Json.Nodes;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Presets;

/// <summary>
/// Étape de migration du texte d'un preset de la version de schéma <see cref="FromVersion"/> vers la suivante.
/// Une migration travaille sur l'arbre JSON brut (avant désérialisation) : renommage ou déplacement de propriétés,
/// conversion de valeurs… Elle ne doit pas lire de fichier ni dépendre de l'hôte.
/// </summary>
public interface IPresetMigration
{
    /// <summary>Version de départ ; la migration produit la version <c>FromVersion + 1</c>.</summary>
    int FromVersion { get; }

    /// <summary>Description française de la transformation (affichée dans les informations de chargement).</summary>
    string Description { get; }

    /// <summary>Transforme <paramref name="preset"/> en place.</summary>
    void Apply(JsonObject preset, PresetMigrationContext context);
}

/// <summary>Migration définie par un délégué.</summary>
public sealed class PresetMigration : IPresetMigration
{
    private readonly Action<JsonObject, PresetMigrationContext> _apply;

    public PresetMigration(int fromVersion, string description, Action<JsonObject, PresetMigrationContext> apply)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fromVersion, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(apply);
        FromVersion = fromVersion;
        Description = description;
        _apply = apply;
    }

    public int FromVersion { get; }

    public string Description { get; }

    public void Apply(JsonObject preset, PresetMigrationContext context) => _apply(preset, context);
}

/// <summary>Contexte d'une migration : permet de signaler une perte d'information ou un choix fait à la place de l'utilisateur.</summary>
public sealed class PresetMigrationContext
{
    private readonly List<ValidationIssue> _issues;

    internal PresetMigrationContext(List<ValidationIssue> issues, string? sourceName)
    {
        _issues = issues;
        SourceName = sourceName;
    }

    /// <summary>Nom de la source (chemin du fichier) si connu.</summary>
    public string? SourceName { get; }

    /// <summary>Version de départ de l'étape en cours.</summary>
    public int FromVersion { get; internal set; }

    /// <summary>Signale un avertissement (code <c>NTL-PRESET-012</c>).</summary>
    public void Warn(string message, string? path = null) => Report(IssueSeverity.Warning, message, path);

    /// <summary>Signale une information (code <c>NTL-PRESET-012</c>).</summary>
    public void Info(string message, string? path = null) => Report(IssueSeverity.Info, message, path);

    private void Report(IssueSeverity severity, string message, string? path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        _issues.Add(new ValidationIssue(severity, PresetIssueCodes.Migrated, message) { Path = path });
    }
}

/// <summary>
/// Chaîne de migrations appliquée au chargement : un preset de version N est porté, étape par étape, jusqu'à
/// <see cref="TargetVersion"/>. Version 1 (actuelle) : aucune étape, la migration est l'identité.
/// </summary>
public sealed class PresetMigrator
{
    private readonly Dictionary<int, IPresetMigration> _steps;

    /// <param name="migrations">Étapes (au plus une par version de départ, comprises entre 1 et <paramref name="targetVersion"/> − 1).</param>
    /// <param name="targetVersion">Version produite (par défaut <see cref="Preset.CurrentSchemaVersion"/>).</param>
    public PresetMigrator(IEnumerable<IPresetMigration> migrations, int targetVersion = Preset.CurrentSchemaVersion)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetVersion, 1);
        TargetVersion = targetVersion;
        _steps = new Dictionary<int, IPresetMigration>();
        foreach (var migration in migrations)
        {
            ArgumentNullException.ThrowIfNull(migration);
            if (migration.FromVersion < 1 || migration.FromVersion >= targetVersion)
            {
                throw new ArgumentException(
                    $"Migration « {migration.Description} » : la version de départ {migration.FromVersion} doit être comprise entre 1 et {targetVersion - 1}.",
                    nameof(migrations));
            }

            if (!_steps.TryAdd(migration.FromVersion, migration))
            {
                throw new ArgumentException($"Plusieurs migrations partent de la version {migration.FromVersion}.", nameof(migrations));
            }
        }

        Migrations = _steps.Values.OrderBy(m => m.FromVersion).ToList();
    }

    /// <summary>Migrations du schéma actuel (version 1 : aucune).</summary>
    public static PresetMigrator Default { get; } = new([]);

    public int TargetVersion { get; }

    public IReadOnlyList<IPresetMigration> Migrations { get; }

    /// <summary>
    /// Porte <paramref name="preset"/> de <paramref name="fromVersion"/> à <see cref="TargetVersion"/> et y écrit la nouvelle
    /// version (<c>schemaVersion</c>). Retourne les étapes appliquées.
    /// </summary>
    /// <exception cref="PresetFormatException">Version hors limites ou étape manquante.</exception>
    public IReadOnlyList<IPresetMigration> Migrate(JsonObject preset, int fromVersion, PresetMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(context);
        if (fromVersion < 1)
        {
            throw PresetSerializer.Fail(
                PresetIssueCodes.InvalidSchemaVersion,
                $"Version de schéma invalide : {fromVersion} (nombre entier supérieur ou égal à 1 attendu).",
                "schemaVersion",
                null,
                context.SourceName);
        }

        if (fromVersion > TargetVersion)
        {
            throw PresetSerializer.Fail(
                PresetIssueCodes.UnsupportedSchemaVersion,
                $"Ce preset utilise la version de schéma {fromVersion}, plus récente que celle prise en charge par cette version de NTLike "
                + $"({TargetVersion}). Mettez NTLike à jour pour l'ouvrir.",
                "schemaVersion",
                null,
                context.SourceName);
        }

        var applied = new List<IPresetMigration>();
        for (var version = fromVersion; version < TargetVersion; version++)
        {
            if (!_steps.TryGetValue(version, out var step))
            {
                throw PresetSerializer.Fail(
                    PresetIssueCodes.MissingMigration,
                    $"Aucune migration n'est disponible de la version de schéma {version} vers la version {version + 1}.",
                    "schemaVersion",
                    null,
                    context.SourceName);
            }

            context.FromVersion = version;
            step.Apply(preset, context);
            context.Info($"Preset migré de la version de schéma {version} vers la version {version + 1} : {step.Description}", "schemaVersion");
            applied.Add(step);
        }

        preset["schemaVersion"] = TargetVersion;
        return applied;
    }
}
