using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using Ntlike.Platform.Windows.Registry;
using static Ntlike.Core.Tests.Registry.RegistryTestSupport;

namespace Ntlike.Core.Tests.Registry;

/// <summary>Donnée de registre sensible (<see cref="RegistryOperation.Sensitive"/>) : jamais dans un message, jamais perdue.</summary>
public class SensitiveRegistryOperationTests
{
    private const string Secret = "Secr3t-Reg";

    private static RegistryOperation Value(string name, bool sensitive, RegistryValueType type = RegistryValueType.String, string key = @"HKLM\SOFTWARE\Ntlike") =>
        new() { Key = key, Name = name, Type = type, Data = Secret, Sensitive = sensitive };

    [Fact]
    public void Every_property_is_kept_when_the_key_changes()
    {
        var operation = new RegistryOperation();
        var properties = typeof(RegistryOperation).GetProperties().Where(p => p.CanWrite).ToList();
        foreach (var property in properties)
        {
            property.SetValue(operation, property.PropertyType switch
            {
                var t when t == typeof(string) => property.Name == nameof(RegistryOperation.Key) ? @"HKLM\NTLIKE_SYSTEM\{ControlSet}\X" : property.Name,
                var t when t == typeof(bool) => true,
                var t when t.IsEnum => Enum.GetValues(t).GetValue(1),
                var t => throw new NotSupportedException($"Type de propriété sans exemple : {t.Name} ({property.Name})."),
            });
        }

        RegistryOperation[] copies =
        [
            OfflineRegistryTranslator.WithKey(operation, @"HKLM\Autre"),
            Assert.Single(ControlSetResolver.Resolve([operation], _ => 2)),
        ];

        Assert.Equal([@"HKLM\Autre", @"HKLM\NTLIKE_SYSTEM\ControlSet002\X"], copies.Select(c => c.Key));
        foreach (var property in properties.Where(p => p.Name != nameof(RegistryOperation.Key)))
        {
            Assert.All(copies, copy => Assert.Equal(property.GetValue(operation), property.GetValue(copy)));
        }
    }

    [Theory]
    [InlineData("Valeur", true)]
    [InlineData("DefaultPassword", false)]
    public void Data_is_masked_in_every_text(string name, bool sensitive)
    {
        var operation = Value(name, sensitive, RegistryValueType.DWord);
        string?[] texts =
        [
            operation.ToString(),
            RegistryValueEncoder.Validate(operation),
            ActionText.Describe(operation, SecretMasker.Default),
            RegistryOperationCheck.FirstProblem([operation], SecretMasker.Default),
            NativeRegistryOperation.TryPrepare(operation, out _, out var error) ? null : error,
        ];

        Assert.All(texts, Assert.NotNull);
        Assert.All(texts, text => Assert.DoesNotContain(Secret, text));
        Assert.Equal($@"HKLM\SOFTWARE\Ntlike\{name} = ******** (DWord)", operation.ToString());
        Assert.Contains("invalide pour le type REG_DWORD", RegistryValueEncoder.Validate(operation));
    }

    [Fact]
    public void Ordinary_data_stays_readable()
    {
        var operation = Value("Valeur", sensitive: false, RegistryValueType.DWord);

        Assert.Contains(Secret, operation.ToString());
        Assert.Contains($"donnée « {Secret} » invalide", RegistryValueEncoder.Validate(operation));
    }

    [Fact]
    public void Preset_accepts_the_flag_and_the_plan_keeps_it()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "name": "Test",
              "registry": {
                "operations": [
                  { "key": "HKLM\\SOFTWARE\\Editeur", "name": "Licence", "type": "string", "data": "Secr3t-Reg", "sensitive": true },
                  { "key": "HKLM\\SYSTEM\\CurrentControlSet\\Control\\Editeur", "name": "Code", "type": "dWord", "data": "Secr3t-Reg", "sensitive": true },
                  { "key": "HKLM\\SOFTWARE\\Editeur", "name": "Serveur", "type": "string", "data": "srv" }
                ]
              }
            }
            """;

        var loaded = PresetSerializer.Load(json);
        var preset = loaded.Preset;
        var context = Install(preset);
        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context));

        Assert.Empty(loaded.Issues);
        Assert.Contains("\"sensitive\": true", PresetSerializer.Save(preset));
        PlanAssert.WellFormed([step], context.Issues);
        Assert.Equal(
            [(@"HKLM\NTLIKE_SOFTWARE\Editeur", "Licence", true), (@"HKLM\NTLIKE_SOFTWARE\Editeur", "Serveur", false)],
            step.Actions.OfType<ApplyRegistryAction>().Single().Operations.Select(o => (o.Key, o.Name!, o.Sensitive)));

        // La donnée DWORD invalide est refusée sans être citée.
        var issue = Assert.Single(context.WithCode(RegistryIssueCodes.InvalidOperation));
        Assert.Equal("registry.operations[1]", issue.Path);
        Assert.DoesNotContain(Secret, string.Join('\n', context.Issues.Concat(PresetValidator.Validate(preset, new PresetValidationContext())).Select(i => i.Message)));
    }

    [Fact]
    public void First_logon_script_containing_the_data_is_marked_as_secret()
    {
        const string key = @"HKCU\Software\Classes\.ntlike";

        Assert.True(UserClassesHookBuilder.CreateHook([Value("Autre", false, key: key), Value("Valeur", true, key: key)]).ContainsSecret);
        Assert.False(UserClassesHookBuilder.CreateHook([Value("Autre", false, key: key)]).ContainsSecret);
        Assert.False(UserClassesHookBuilder.CreateHook([new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = key, Name = "Valeur", Sensitive = true }]).ContainsSecret);
    }
}
