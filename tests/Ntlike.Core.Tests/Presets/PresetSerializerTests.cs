using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Presets;

public class PresetSerializerTests
{
    private static PresetFormatException LoadFails(string json) =>
        Assert.Throws<PresetFormatException>(() => PresetSerializer.Load(json));

    [Fact]
    public void Load_MinimalPreset_KeepsDefaultsWithoutIssues()
    {
        var result = PresetSerializer.Load("""{ "schemaVersion": 1, "name": "Mon preset" }""");

        Assert.Equal("Mon preset", result.Preset.Name);
        Assert.NotNull(result.Preset.Components);
        Assert.Equal("fr-FR", result.Preset.Unattend.UILanguage);
        Assert.Empty(result.Issues);
        Assert.False(result.HasWarnings);
        Assert.Equal(1, result.SourceSchemaVersion);
        Assert.False(result.WasMigrated);
    }

    [Fact]
    public void Load_MissingSchemaVersion_AssumesVersionOneWithInfo()
    {
        var result = PresetSerializer.Load("""{ "name": "Sans version" }""");

        var issue = Assert.Single(result.Issues);
        Assert.Equal(PresetIssueCodes.SchemaVersionMissing, issue.Code);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(1, result.SourceSchemaVersion);
        Assert.Equal(Preset.CurrentSchemaVersion, result.Preset.SchemaVersion);
        Assert.False(result.HasWarnings);
    }

    [Fact]
    public void Load_SchemaVersionAsText_IsAccepted()
    {
        var result = PresetSerializer.Load("""{ "schemaVersion": "1" }""");

        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Load_NewerSchemaVersion_FailsWithClearFrenchMessage()
    {
        var ex = LoadFails("{\n  \"schemaVersion\": 2,\n  \"name\": \"Futur\"\n}");

        Assert.Equal(PresetIssueCodes.UnsupportedSchemaVersion, ex.Code);
        Assert.Contains("version de schéma 2", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Mettez NTLike à jour", ex.Message, StringComparison.Ordinal);
        Assert.Equal("schemaVersion", ex.PropertyPath);
        Assert.Equal("$.schemaVersion", ex.Path);
        Assert.Equal(2, ex.Line);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"un\"")]
    [InlineData("true")]
    [InlineData("{}")]
    public void Load_InvalidSchemaVersion_Fails(string version)
    {
        var ex = LoadFails($$"""{ "schemaVersion": {{version}} }""");

        Assert.Equal(PresetIssueCodes.InvalidSchemaVersion, ex.Code);
        Assert.Contains("Version de schéma invalide", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_UnknownProperties_AreReportedWithLocationAndSuggestion()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "couleur": "bleu",
              "unattend": {
                "computer_name": "PC-01"
              }
            }
            """;

        var result = PresetSerializer.Load(json);

        Assert.True(result.HasWarnings);
        Assert.Collection(
            result.Issues,
            issue =>
            {
                Assert.Equal(PresetIssueCodes.UnknownProperty, issue.Code);
                Assert.Equal(IssueSeverity.Warning, issue.Severity);
                Assert.Equal("couleur", issue.Path);
                Assert.Contains("« couleur »", issue.Message, StringComparison.Ordinal);
                Assert.Contains("ligne 3, colonne 3", issue.Message, StringComparison.Ordinal);
                Assert.Contains("pas conservée", issue.Detail, StringComparison.Ordinal);
            },
            issue =>
            {
                Assert.Equal(PresetIssueCodes.UnknownProperty, issue.Code);
                Assert.Equal("unattend.computer_name", issue.Path);
                Assert.Contains("ligne 5", issue.Message, StringComparison.Ordinal);
                Assert.Contains("Vouliez-vous écrire « computerName » ?", issue.Detail, StringComparison.Ordinal);
            });
        Assert.Null(result.Preset.Unattend.ComputerName);
    }

    [Fact]
    public void Load_UnknownPropertyInListElement_UsesIndexedPath()
    {
        var result = PresetSerializer.Load("""{ "schemaVersion": 1, "services": { "changes": [ { "name": "DiagTrack", "mode": "disabled" } ] } }""");

        var issue = Assert.Single(result.Issues);
        Assert.Equal("services.changes[0].mode", issue.Path);
    }

    [Fact]
    public void Load_NullValues_KeepDefaultsWithWarnings()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "description": null,
              "components": null,
              "unattend": { "enabled": null },
              "registry": { "tweaks": [ "privacy.disable-telemetry", null ] }
            }
            """;

        var result = PresetSerializer.Load(json);

        Assert.NotNull(result.Preset.Components);
        Assert.False(result.Preset.Unattend.Enabled);
        Assert.Equal(["privacy.disable-telemetry"], result.Preset.Registry.Tweaks);
        Assert.Null(result.Preset.Description);
        Assert.Equal(
            ["components", "unattend.enabled", "registry.tweaks[1]"],
            result.Issues.Select(i => i.Path));
        Assert.All(result.Issues, i => Assert.Equal(PresetIssueCodes.NullValueIgnored, i.Code));
    }

    [Fact]
    public void Load_CommentsTrailingCommasAndCaseInsensitiveNames_AreAccepted()
    {
        const string json = """
            // Preset écrit à la main
            {
              "SchemaVersion": 1,
              "Name": "Écrit à la main", /* commentaire */
              "UNATTEND": { "Enabled": true, "computerNameMode": "Fixed", "computerName": "PC-01", },
            }
            """;

        var result = PresetSerializer.Load(json);

        Assert.Empty(result.Issues);
        Assert.Equal("Écrit à la main", result.Preset.Name);
        Assert.True(result.Preset.Unattend.Enabled);
        Assert.Equal(ComputerNameMode.Fixed, result.Preset.Unattend.ComputerNameMode);
    }

    [Fact]
    public void Load_SchemaReferenceAtRoot_IsIgnoredSilently()
    {
        var result = PresetSerializer.Load("""{ "$schema": "https://exemple.invalid/presets.schema.json", "schemaVersion": 1 }""");

        Assert.Empty(result.Issues);
    }

    [Fact]
    public void Load_FlagsEnum_AcceptsCommaSeparatedNamesAndNumbers()
    {
        const string json = """
            { "schemaVersion": 1, "updates": { "packages": [
              { "path": "{preset}\\MAJ\\a.msu", "targets": "install, winRE" },
              { "path": "{preset}\\MAJ\\b.msu", "targets": 12 } ] } }
            """;

        var packages = PresetSerializer.Load(json).Preset.Updates.Packages;

        Assert.Equal(ImageTargets.Install | ImageTargets.WinRE, packages[0].Targets);
        Assert.Equal(ImageTargets.Boot, packages[1].Targets);
    }

    public static TheoryData<string, string> SyntaxErrors => new()
    {
        { "{ \"name\": \"C:\\Pilotes\" }", "antislash doit être doublé" },
        { "{\n  \"name\": \"a\"\n  \"description\": \"b\"\n}", "virgule manque" },
        { "{ \"name\": \"a\"", "fin du document inattendue" },
        { "{ \"name\": \"a }", "chaîne non terminée" },
        { "{ 'name': 'a' }", "guillemets doubles" },
        { "{ \"name\": \"a\" } { }", "après la fin de l'objet principal" },
        { "{ \"output\": { \"createIso\": vrai } }", "mot « vrai » inattendu" },
        { "{ \"name\": \"a\",, \"description\": \"b\" }", "virgule inattendue" },
        { "{ \"name\": \"ligne\ncoupée\" }", "caractère de contrôle" },
    };

    [Theory]
    [MemberData(nameof(SyntaxErrors))]
    public void Load_SyntaxError_ExplainsTheProblemInFrench(string json, string expected)
    {
        var ex = LoadFails(json);

        Assert.Equal(PresetIssueCodes.InvalidJson, ex.Code);
        Assert.StartsWith("JSON invalide (ligne ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.Line);
        Assert.NotNull(ex.Column);
        Assert.Equal(ex.Line - 1, ex.LineNumber);
    }

    [Fact]
    public void Load_SyntaxError_ReportsLineAndColumnInCharacters()
    {
        var ex = LoadFails("{\n  \"name\": \"Préréglage\"\n  \"description\": \"b\"\n}");

        Assert.Equal(3, ex.Line);
        Assert.Equal(3, ex.Column);
    }

    /// <summary>Un autre outil peut écrire tout un preset sur une ligne : chaque position se compte depuis la précédente, pas depuis le début.</summary>
    [Fact]
    public void Load_LongPresetOnOneLine_LocatesItsElementsAtOnce()
    {
        static string Document(int count) =>
            "{\"name\":\"Préréglage\",\"registry\":{\"operations\":["
            + string.Join(',', Enumerable.Range(0, count).Select(i => $$"""{"key":"HKLM\\SOFTWARE\\Été\\{{i}}","name":"Valeur","type":"string","data":"é"}""")) + "]}}";

        static TimeSpan Measure(int count)
        {
            var text = Document(count);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Assert.Equal(count, PresetSerializer.Load(text).Preset.Registry.Operations.Count);
            return watch.Elapsed;
        }

        // Une liste huit fois plus courte dit ce que cette machine met maintenant : elle peut être très occupée.
        Measure(20);
        var (brief, whole) = (Measure(1000), Measure(8000));
        Assert.True(whole < (brief * 24) + TimeSpan.FromSeconds(5), $"{whole} pour 8000 opérations, {brief} pour 1000");

        var wrong = Document(3)[..^3] + ",{\"key\":\"a\",\"KEY\":\"b\"}]}}";
        var ex = LoadFails(wrong);
        Assert.Equal((1, wrong.IndexOf("\"KEY\"", StringComparison.Ordinal) + 1), (ex.Line, ex.Column));
    }

    [Fact]
    public void Load_DuplicateProperty_FailsWithBothLines()
    {
        var ex = LoadFails("{\n  \"name\": \"a\",\n  \"unattend\": { \"enabled\": true },\n  \"Name\": \"b\"\n}");

        Assert.Equal(PresetIssueCodes.DuplicateProperty, ex.Code);
        Assert.Contains("« Name »", ex.Message, StringComparison.Ordinal);
        Assert.Contains("lignes 2 et 4", ex.Message, StringComparison.Ordinal);
        Assert.Equal("Name", ex.PropertyPath);
        Assert.Equal(4, ex.Line);
    }

    [Fact]
    public void Load_DuplicatePropertyInNestedObject_NamesTheObject()
    {
        var ex = LoadFails("""{ "unattend": { "enabled": true, "ENABLED": false } }""");

        Assert.Equal(PresetIssueCodes.DuplicateProperty, ex.Code);
        Assert.Contains("dans « unattend »", ex.Message, StringComparison.Ordinal);
        Assert.Equal("unattend.ENABLED", ex.PropertyPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    [InlineData("[]")]
    [InlineData("\"preset\"")]
    [InlineData("42")]
    [InlineData("null")]
    public void Load_EmptyOrNonObjectDocument_Fails(string json)
    {
        var ex = LoadFails(json);

        Assert.Equal(PresetIssueCodes.NotAnObject, ex.Code);
        Assert.Contains("objet JSON", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_WrongValueType_ReportsPathLineAndExpectedType()
    {
        var ex = LoadFails("{\n  \"unattend\": {\n    \"diskId\": \"premier\"\n  }\n}");

        Assert.Equal(PresetIssueCodes.InvalidValue, ex.Code);
        Assert.Equal("unattend.diskId", ex.PropertyPath);
        Assert.Equal("$.unattend.diskId", ex.Path);
        Assert.Equal(3, ex.Line);
        Assert.Contains("« unattend.diskId » (ligne 3, colonne 5)", ex.Message, StringComparison.Ordinal);
        Assert.Contains("attendu un nombre entier, trouvé un texte", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_UnknownEnumValue_ListsAllowedValues()
    {
        var ex = LoadFails("""{ "unattend": { "computerNameMode": "aleatoire" } }""");

        Assert.Equal(PresetIssueCodes.InvalidValue, ex.Code);
        Assert.Contains("« aleatoire » n'est pas reconnue", ex.Message, StringComparison.Ordinal);
        Assert.Contains("random, fixed, prompt, pattern", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_InvalidFlagsValue_MentionsCombinations()
    {
        var ex = LoadFails("""{ "drivers": { "sources": [ { "path": "D:\\Pilotes", "targets": "partout" } ] } }""");

        Assert.Equal("drivers.sources[0].targets", ex.PropertyPath);
        Assert.Contains("plusieurs séparées par des virgules", ex.Message, StringComparison.Ordinal);
        Assert.Contains("install, winRE, bootWinPE", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "output": { "createIso": "oui" } }""", "true ou false")]
    [InlineData("""{ "components": { "removeAppx": "Microsoft.BingWeather*" } }""", "un tableau")]
    [InlineData("""{ "unattend": "activé" }""", "un objet")]
    [InlineData("""{ "name": 12 }""", "un texte entre guillemets")]
    [InlineData("""{ "createdAt": "hier" }""", "ISO 8601")]
    public void Load_WrongValueType_DescribesExpectedType(string json, string expected)
    {
        var ex = LoadFails(json);

        Assert.Equal(PresetIssueCodes.InvalidValue, ex.Code);
        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_SecretWrittenAsText_NeverEchoesTheValue()
    {
        var ex = LoadFails("""{ "domain": { "password": "Tr3sS3cret!" } }""");

        Assert.Equal(PresetIssueCodes.InvalidValue, ex.Code);
        Assert.Equal("domain.password", ex.PropertyPath);
        Assert.Contains("objet secret", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Tr3sS3cret!", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_WithSourceName_PrefixesMessages()
    {
        var ex = Assert.Throws<PresetFormatException>(() => PresetSerializer.Load("{", "C:\\Presets\\poste.ntlike.json"));

        Assert.StartsWith("C:\\Presets\\poste.ntlike.json : JSON invalide", ex.Message, StringComparison.Ordinal);
        Assert.Equal("C:\\Presets\\poste.ntlike.json", ex.SourceName);
    }

    [Fact]
    public void Load_Bytes_DetectsByteOrderMarks()
    {
        const string json = """{ "schemaVersion": 1, "name": "Préréglage élevé" }""";
        var encodings = new Encoding[]
        {
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
            new UTF32Encoding(bigEndian: false, byteOrderMark: true),
            new UTF32Encoding(bigEndian: true, byteOrderMark: true),
        };

        foreach (var encoding in encodings)
        {
            byte[] data = [.. encoding.GetPreamble(), .. encoding.GetBytes(json)];
            Assert.Equal("Préréglage élevé", PresetSerializer.Load(data).Preset.Name);
        }

        Assert.Equal("Préréglage élevé", PresetSerializer.Load(Encoding.UTF8.GetBytes(json)).Preset.Name);
    }

    [Fact]
    public void Load_Bytes_RejectsInvalidUtf8()
    {
        byte[] data = [.. "{ \"name\": \"a"u8, 0xC3, 0x28, .. "\" }"u8];

        var ex = Assert.Throws<PresetFormatException>(() => PresetSerializer.Load(data));

        Assert.Equal(PresetIssueCodes.InvalidFile, ex.Code);
        Assert.Contains("Encodage invalide (octet 12)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_Bytes_RejectsUtf16WithoutByteOrderMark()
    {
        var data = Encoding.Unicode.GetBytes("""{ "name": "a" }""");

        var ex = Assert.Throws<PresetFormatException>(() => PresetSerializer.Load(data));

        Assert.Equal(PresetIssueCodes.InvalidFile, ex.Code);
        Assert.Contains("octets nuls", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Load_StringWithByteOrderMarkCharacter_IsAccepted()
    {
        Assert.Equal("a", PresetSerializer.Load("\uFEFF{ \"name\": \"a\" }").Preset.Name);
    }

    [Fact]
    public void Save_IsDeterministicUtf8WithoutBomAndLf()
    {
        var preset = SampleRichPreset();

        var first = PresetSerializer.Save(preset);
        var second = PresetSerializer.Save(preset);
        var bytes = PresetSerializer.SaveToUtf8Bytes(preset);

        Assert.Equal(first, second);
        Assert.StartsWith("{\n  \"schemaVersion\": 1,\n  \"name\": \"Poste élève\",", first, StringComparison.Ordinal);
        Assert.EndsWith("}\n", first, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', first);
        Assert.False(bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]));
        Assert.Equal(first, Encoding.UTF8.GetString(bytes));
        Assert.Contains("\"computerNameMode\": \"pattern\"", first, StringComparison.Ordinal);
        Assert.Contains("\"targets\": \"install, winRE\"", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsWithoutIssues()
    {
        var text = PresetSerializer.Save(SampleRichPreset());

        var result = PresetSerializer.Load(text);

        Assert.Empty(result.Issues);
        Assert.Equal(text, PresetSerializer.Save(result.Preset));
        Assert.Equal(SecretStorage.Plain, result.Preset.Unattend.AdministratorPassword?.Storage);
        Assert.Equal("NTLIKE_JOIN_PASSWORD", result.Preset.Domain.Password?.Data);
    }

    [Fact]
    public void Save_DefaultPreset_RoundTripsWithoutIssues()
    {
        var text = PresetSerializer.Save(new Preset());

        Assert.Empty(PresetSerializer.Load(text).Issues);
    }

    [Fact]
    public void Save_WritesCurrentSchemaVersionWithoutChangingThePreset()
    {
        var preset = new Preset { SchemaVersion = 0 };

        var text = PresetSerializer.Save(preset);

        Assert.Contains("\"schemaVersion\": 1,", text, StringComparison.Ordinal);
        Assert.Equal(0, preset.SchemaVersion);
    }

    [Fact]
    public void Save_KeepsPlainSecretsAsWritten()
    {
        var preset = new Preset();
        preset.Unattend.AdministratorPassword = SecretValue.FromPlain("Motdepasse");

        var text = PresetSerializer.Save(preset);

        Assert.Contains("\"storage\": \"plain\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("isEmpty", text, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveFile_ThenLoadFile_RoundTripsAndLeavesNoTemporaryFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ntlike-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "sous-dossier", "poste.ntlike.json");
            var preset = SampleRichPreset();

            PresetSerializer.SaveFile(path, new Preset { Name = "Ancien" });
            PresetSerializer.SaveFile(path, preset);

            Assert.Equal(PresetSerializer.SaveToUtf8Bytes(preset), File.ReadAllBytes(path));
            Assert.Equal(["poste.ntlike.json"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
            var loaded = PresetSerializer.LoadFile(path);
            Assert.Equal("Poste élève", loaded.Preset.Name);
            Assert.Equal(path, loaded.SourceName);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void LoadFile_MissingFile_ThrowsFrenchFileNotFound()
    {
        var path = Path.Combine(Path.GetTempPath(), "ntlike-absent-" + Guid.NewGuid().ToString("N"), "absent.ntlike.json");

        var ex = Assert.Throws<FileNotFoundException>(() => PresetSerializer.LoadFile(path));

        Assert.Contains("Fichier preset introuvable", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadFile_TooLarge_FailsBeforeReading()
    {
        var path = Path.Combine(Path.GetTempPath(), "ntlike-gros-" + Guid.NewGuid().ToString("N") + ".ntlike.json");
        try
        {
            using (var stream = File.Create(path))
            {
                stream.SetLength(PresetSerializer.MaxFileSizeBytes + 1L);
            }

            var ex = Assert.Throws<PresetFormatException>(() => PresetSerializer.LoadFile(path));

            Assert.Equal(PresetIssueCodes.InvalidFile, ex.Code);
            Assert.Contains("trop volumineux", ex.Message, StringComparison.Ordinal);
            Assert.Equal(path, ex.SourceName);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadFile_InvalidJson_PrefixesThePath()
    {
        var path = Path.Combine(Path.GetTempPath(), "ntlike-invalide-" + Guid.NewGuid().ToString("N") + ".ntlike.json");
        try
        {
            File.WriteAllText(path, "{ \"name\": ");

            var ex = Assert.Throws<PresetFormatException>(() => PresetSerializer.LoadFile(path));

            Assert.StartsWith(path + " : JSON invalide", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static Preset SampleRichPreset()
    {
        var preset = new Preset
        {
            Name = "Poste élève",
            Description = "Salle « informatique » — accents, guillemets et antislash \\",
            Author = "Équipe système",
            CreatedAt = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(1)),
        };
        preset.Components.RemoveAppx.Add("Microsoft.BingWeather*");
        preset.Updates.Packages.Add(new UpdatePackage { Path = @"{preset}\MAJ\kb.msu", Targets = ImageTargets.Install | ImageTargets.WinRE });
        preset.Registry.Tweaks.Add("privacy.disable-telemetry");
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "PC-{SERIAL:8}";
        preset.Unattend.AdministratorPassword = SecretValue.FromPlain("Admin!2026");
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "Support", Password = SecretValue.PromptAtBuild("Mot de passe du compte Support") });
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "corp.contoso.local";
        preset.Domain.Username = "svc-join";
        preset.Domain.Password = SecretValue.FromEnvironment("NTLIKE_JOIN_PASSWORD");
        preset.Deployment.Fog.ApiToken = SecretValue.FromProtected("dpapi-user", "AQAAANCMnd8BFdERjHoAwE");
        return preset;
    }
}
