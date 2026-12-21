using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Presets;

public class PresetSchemaTests
{
    private const string UpdateVariable = "NTLIKE_UPDATE_SCHEMA";

    private static readonly string SchemaPath = PresetTestFiles.InRepo("docs", "presets.schema.json");

    private static JsonObject Schema => PresetSchema.GenerateNode();

    private static JsonObject Property(JsonObject schema, params string[] path)
    {
        var node = schema;
        foreach (var name in path)
        {
            node = node["properties"]![name]!.AsObject();
        }

        return node;
    }

    [Fact]
    public void CommittedSchema_MatchesGeneratedSchema()
    {
        var generated = PresetSchema.Generate();
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(SchemaPath, generated, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        Assert.True(File.Exists(SchemaPath), $"Schéma publié introuvable : {SchemaPath}. Régénérez-le avec {UpdateVariable}=1 (voir ci-dessous).");
        var committed = File.ReadAllText(SchemaPath).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(
            committed == generated,
            "docs/presets.schema.json n'est plus à jour par rapport au type Preset. Régénérez-le puis validez le fichier :\n"
            + $"  {UpdateVariable}=1 dotnet test tests/Ntlike.Core.Tests/Ntlike.Core.Tests.csproj --filter FullyQualifiedName~PresetSchemaTests\n"
            + $"  (PowerShell : $env:{UpdateVariable}='1'; dotnet test …)");
    }

    [Fact]
    public void Generate_IsDeterministicWithLfLineEndings()
    {
        var first = PresetSchema.Generate();

        Assert.Equal(first, PresetSchema.Generate());
        Assert.DoesNotContain('\r', first);
        Assert.EndsWith("}\n", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Root_DeclaresDraftTitleAndClosedObject()
    {
        var schema = Schema;

        Assert.Equal(PresetSchema.MetaSchemaUri, (string?)schema["$schema"]);
        Assert.Equal("Preset NTLike", (string?)schema["title"]);
        Assert.Equal("object", (string?)schema["type"]);
        Assert.False((bool)schema["additionalProperties"]!);
        var names = schema["properties"]!.AsObject().Select(p => p.Key).ToList();
        Assert.Equal("$schema", names[0]);
        Assert.Contains("schemaVersion", names);
        Assert.Contains("deployment", names);
        Assert.Contains("postSetup", names);
    }

    [Fact]
    public void SchemaVersion_IsBoundedByCurrentVersion()
    {
        var version = Property(Schema, "schemaVersion");

        Assert.Equal("integer", (string?)version["type"]);
        Assert.Equal(1, (int)version["minimum"]!);
        Assert.Equal(Preset.CurrentSchemaVersion, (int)version["maximum"]!);
    }

    [Fact]
    public void NestedObjects_RejectUnknownProperties()
    {
        var unattend = Property(Schema, "unattend");
        var account = unattend["properties"]!["localAccounts"]!["items"]!.AsObject();
        var password = account["properties"]!["password"]!.AsObject();

        Assert.False((bool)unattend["additionalProperties"]!);
        Assert.False((bool)account["additionalProperties"]!);
        Assert.False((bool)password["additionalProperties"]!);
    }

    [Fact]
    public void Enums_AreListedInCamelCase()
    {
        var mode = Property(Schema, "unattend", "computerNameMode");
        var storage = Property(Schema, "domain", "password", "storage");

        Assert.Equal(["random", "fixed", "prompt", "pattern"], mode["enum"]!.AsArray().Select(v => (string?)v));
        Assert.Equal("random", (string?)mode["default"]);
        Assert.Equal(["plain", "protected", "environment", "prompt"], storage["enum"]!.AsArray().Select(v => (string?)v));
    }

    [Fact]
    public void Defaults_ComeFromTheModel()
    {
        var schema = Schema;

        Assert.Equal("fr-FR", (string?)Property(schema, "unattend", "uiLanguage")["default"]);
        Assert.True((bool)Property(schema, "unattend", "writeToMedia")["default"]!);
        Assert.Equal("NTLIKE_WIN", (string?)Property(schema, "output", "isoLabel")["default"]);
        Assert.Equal(3800, (int)Property(schema, "output", "splitSizeMb")["default"]!);
        Assert.Equal("Nouveau preset", (string?)Property(schema, "name")["default"]);
        var exitCodes = Property(schema, "postSetup", "software")["items"]!["properties"]!["successExitCodes"]!["default"]!.AsArray();
        Assert.Equal([0, 3010, 1641], exitCodes.Select(v => (int)v!));
        Assert.Null(Property(schema, "unattend", "localAccounts")["default"]);
    }

    [Fact]
    public void FlagsEnum_AcceptsCombinationsAndNumbers()
    {
        var targets = Property(Schema, "drivers", "sources")["items"]!["properties"]!["targets"]!.AsObject();
        var pattern = new Regex((string)targets["anyOf"]![0]!["pattern"]!);

        Assert.Equal("install", (string?)targets["default"]);
        Assert.Matches(pattern, "install");
        Assert.Matches(pattern, "install, winRE, bootWinPE");
        Assert.DoesNotMatch(pattern, "partout");
        Assert.DoesNotMatch(pattern, "install,,winRE");
        Assert.Equal(15L, (long)targets["anyOf"]![1]!["maximum"]!);
    }

    [Fact]
    public void NullableProperties_AllowNull()
    {
        var description = Property(Schema, "description");
        var productKey = Property(Schema, "unattend", "productKey");

        Assert.Equal(["string", "null"], description["type"]!.AsArray().Select(v => (string?)v));
        Assert.Equal(["string", "null"], productKey["type"]!.AsArray().Select(v => (string?)v));
        Assert.Equal("string", (string?)Property(Schema, "name")["type"]);
    }
}
