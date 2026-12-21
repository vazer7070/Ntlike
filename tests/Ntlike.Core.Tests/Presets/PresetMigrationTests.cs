using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

public class PresetMigrationTests
{
    private static PresetMigrationContext Context(List<ValidationIssue> issues) => new(issues, sourceName: null);

    [Fact]
    public void Default_TargetsCurrentVersionWithoutSteps()
    {
        Assert.Equal(Preset.CurrentSchemaVersion, PresetMigrator.Default.TargetVersion);
        Assert.Empty(PresetMigrator.Default.Migrations);
    }

    [Fact]
    public void Default_VersionOneIsIdentity()
    {
        var node = JsonNode.Parse("""{ "schemaVersion": 1, "name": "Identité", "unattend": { "enabled": true } }""")!.AsObject();
        var before = node.DeepClone();
        var issues = new List<ValidationIssue>();

        var applied = PresetMigrator.Default.Migrate(node, 1, Context(issues));

        Assert.Empty(applied);
        Assert.Empty(issues);
        Assert.True(JsonNode.DeepEquals(before, node));
    }

    [Fact]
    public void Migrate_AppliesStepsInOrderAndWritesTargetVersion()
    {
        var order = new List<int>();
        var migrator = new PresetMigrator(
            [
                new PresetMigration(2, "ajout de la description", (p, _) => { order.Add(2); p["description"] = "migré"; }),
                new PresetMigration(1, "« nom » devient « name »", (p, _) =>
                {
                    order.Add(1);
                    var value = p["nom"]?.DeepClone();
                    p.Remove("nom");
                    p["name"] = value;
                }),
            ],
            targetVersion: 3);
        var node = JsonNode.Parse("""{ "schemaVersion": 1, "nom": "Ancien" }""")!.AsObject();
        var issues = new List<ValidationIssue>();

        var applied = migrator.Migrate(node, 1, Context(issues));

        Assert.Equal([1, 2], order);
        Assert.Equal([1, 2], applied.Select(m => m.FromVersion));
        Assert.Equal(3, (int)node["schemaVersion"]!);
        Assert.Equal("Ancien", (string?)node["name"]);
        Assert.All(issues, i => Assert.Equal(PresetIssueCodes.Migrated, i.Code));
        Assert.Contains("version de schéma 1 vers la version 2 : « nom » devient « name »", issues[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_WithCustomMigrator_ReturnsMigratedPreset()
    {
        var migrator = new PresetMigrator(
            [new PresetMigration(1, "renommage", (p, ctx) =>
            {
                p["name"] = p["titre"]?.DeepClone();
                p.Remove("titre");
                ctx.Warn("Le champ « titre » a été renommé.", "name");
            })],
            targetVersion: 2);

        var result = PresetSerializer.Load("""{ "schemaVersion": 1, "titre": "Migré" }""", "ancien.ntlike.json", migrator);

        Assert.Equal("Migré", result.Preset.Name);
        Assert.True(result.WasMigrated);
        Assert.Equal(1, result.SourceSchemaVersion);
        Assert.Equal(2, result.Preset.SchemaVersion);
        Assert.Contains(result.Issues, i => i.Severity == IssueSeverity.Warning && i.Code == PresetIssueCodes.Migrated && i.Path == "name");
        Assert.Contains(result.Issues, i => i.Severity == IssueSeverity.Info && i.Code == PresetIssueCodes.Migrated);
        Assert.DoesNotContain(result.Issues, i => i.Code == PresetIssueCodes.UnknownProperty);
    }

    [Fact]
    public void Load_WithCustomMigrator_AcceptsCurrentVersionWithoutMigrating()
    {
        var migrator = new PresetMigrator([new PresetMigration(1, "inutile ici", (_, _) => throw new InvalidOperationException())], targetVersion: 2);

        var result = PresetSerializer.Load("""{ "schemaVersion": 2, "name": "Déjà à jour" }""", null, migrator);

        Assert.False(result.WasMigrated);
        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Migrate_MissingStep_Fails()
    {
        var migrator = new PresetMigrator([new PresetMigration(2, "étape 2", (_, _) => { })], targetVersion: 3);
        var node = new JsonObject { ["schemaVersion"] = 1 };

        var ex = Assert.Throws<PresetFormatException>(() => migrator.Migrate(node, 1, Context([])));

        Assert.Equal(PresetIssueCodes.MissingMigration, ex.Code);
        Assert.Contains("de la version de schéma 1 vers la version 2", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, PresetIssueCodes.InvalidSchemaVersion)]
    [InlineData(4, PresetIssueCodes.UnsupportedSchemaVersion)]
    public void Migrate_VersionOutOfRange_Fails(int version, string code)
    {
        var migrator = new PresetMigrator([new PresetMigration(1, "a", (_, _) => { }), new PresetMigration(2, "b", (_, _) => { })], targetVersion: 3);

        var ex = Assert.Throws<PresetFormatException>(() => migrator.Migrate(new JsonObject(), version, Context([])));

        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Constructor_RejectsDuplicateOrOutOfRangeSteps()
    {
        var step = new PresetMigration(1, "a", (_, _) => { });

        Assert.Throws<ArgumentException>(() => new PresetMigrator([step, new PresetMigration(1, "b", (_, _) => { })], targetVersion: 2));
        Assert.Throws<ArgumentException>(() => new PresetMigrator([new PresetMigration(2, "c", (_, _) => { })], targetVersion: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PresetMigration(0, "d", (_, _) => { }));
    }
}
