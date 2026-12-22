using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Valeurs de registre sensibles (<see cref="RegistryOperation.Sensitive"/>) : masquées partout, écrites telles quelles par
/// l'exécuteur, demandées au lancement par le script exporté.
/// </summary>
public class SensitiveRegistryValueTests
{
    private const string Secret = "Secr3t-Reg";
    private const string Software = @"HKLM\NTLIKE_SOFTWARE\Editeur";
    private const string Service = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Agent";

    private static readonly PowerShellScriptExporter Exporter = new();

    private static RegistryOperation Sensitive(string? name, string? data = Secret, RegistryValueType type = RegistryValueType.String, string key = Software) =>
        new() { Key = key, Name = name, Type = type, Data = data, Sensitive = true };

    private static string[] Lines(string script) => script.Split("\r\n");

    [Fact]
    public async Task Executor_writes_the_data_without_logging_it()
    {
        var registry = new InMemoryRegistryEditor();
        var observer = new RecordingObserver();
        using var directory = new TempDirectory();
        var plan = TestPlans.Plan(TestPlans.Step("licence", new ApplyRegistryAction([Sensitive("Licence")])));

        var result = await new PlanExecutor(new FakeProcessRunner(), new InMemoryFileSystem(), new FakeDismService(), registry: registry)
            .ExecuteAsync(plan, new ExecutionOptions { LogFile = directory.Combine("journal.log") }, observer);
        var simulated = new RecordingObserver();
        await new PlanExecutor(new FakeProcessRunner(), new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(plan, new ExecutionOptions { WhatIf = true }, simulated);

        Assert.True(result.Success);
        Assert.Equal(Secret, Assert.Single(registry.Applied).Data);
        var journal = File.ReadAllText(directory.Combine("journal.log"));
        Assert.Contains($@"{Software}\Licence = ******** (String)", journal);
        Assert.Contains(simulated.Outputs, l => l.Contains($@"{Software}\Licence = ********", StringComparison.Ordinal));
        var texts = observer.Outputs.Concat(simulated.Outputs).Append(journal).Append(PlanTextRenderer.Render(plan));
        Assert.All(texts, text => Assert.DoesNotContain(Secret, text));
    }

    [Fact]
    public void Exported_script_asks_for_the_data_when_it_starts()
    {
        var plan = TestPlans.Plan(TestPlans.Step(
            "licence",
            new ApplyRegistryAction(
            [
                RegistryOperation.SetDword(Software, "Avant", 1),
                Sensitive("Licence"),
                RegistryOperation.SetString(Software, "Après", "{Sensitive1}"),
                Sensitive(null, "0x10", RegistryValueType.DWord, Service),
            ])));

        var script = Exporter.Export(plan);
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.DoesNotContain(Secret, script);
        Assert.DoesNotContain("données sensibles non chiffrées", script);
        Assert.Equal(
            [
                new SensitiveContentParameter("Sensitive1", "licence", 1, $@"{Software}\Licence", "Licence.txt", InRollback: false),
                new SensitiveContentParameter("Sensitive2", "licence", 1, $@"{Service}\(par défaut)", "Sensitive2.txt", InRollback: false),
            ],
            PowerShellScriptExporter.GetSensitiveParameters(plan));
        Assert.Contains("    [System.Security.SecureString]$Sensitive1,", lines);
        Assert.Contains($"    Donnée sensible (REG_SZ) de la valeur de registre {Software}\\Licence (étape 1, licence), en SecureString.", lines);
        Assert.Contains($"    @{{ Name = 'Sensitive1'; Step = 1; Always = $false; Path = '{Software}\\Licence'; FileName = 'Licence.txt'; Value = $Sensitive1 }}", lines);
        Assert.Contains($"            # Donnée sensible absente du script ({Software}\\Licence) : paramètre -Sensitive1, fichier « Licence.txt » de -SensitiveContentDirectory ou saisie au démarrage.", lines);

        // Un seul import, dans l'ordre du plan ; une donnée ordinaire qui ressemble à un repère reste entre guillemets.
        var start = Array.IndexOf(
            lines, "            Import-NtlRegistry -Description 'Appliquer 4 opérations de registre' -ControlSets $controlSets -Sensitive @{ Sensitive1 = 'String'; Sensitive2 = 'DWord' } -Content @'");
        Assert.True(start > 0, "Import attendu absent.");
        Assert.Equal(
            [
                "[HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Editeur]", "\"Avant\"=dword:00000001", "\"Licence\"={Sensitive1}", "\"Après\"=\"{Sensitive1}\"", string.Empty,
                "[HKEY_LOCAL_MACHINE\\NTLIKE_SYSTEM\\{ControlSet}\\Services\\Agent]", "@={Sensitive2}", string.Empty,
            ],
            lines[(start + 3)..(start + 11)]);
    }

    [Fact]
    public void Identical_values_share_a_parameter_requested_until_their_last_step()
    {
        var plan = TestPlans.Plan(
            TestPlans.Step("edition-1", new ApplyRegistryAction([Sensitive("Licence")])),
            TestPlans.Step("edition-2", new ApplyRegistryAction([Sensitive("LICENCE", key: Software.ToUpperInvariant())])),
            TestPlans.Step("edition-3", new ApplyRegistryAction([Sensitive("Licence", "Autre"), Sensitive("CON"), Sensitive("a/b:c", key: Service)])));

        var parameters = PowerShellScriptExporter.GetSensitiveParameters(plan);
        var lines = Lines(Exporter.Export(plan));

        Assert.Equal(
            [("Sensitive1", 1, "Licence.txt"), ("Sensitive2", 3, "Sensitive2-Licence.txt"), ("Sensitive3", 3, "_CON.txt"), ("Sensitive4", 3, "a_b_c.txt")],
            parameters.Select(p => (p.Name, p.StepNumber, p.FileName)));
        Assert.Contains(lines, l => l.StartsWith("    @{ Name = 'Sensitive1'; Step = 2;", StringComparison.Ordinal));
        Assert.Equal(2, lines.Count(l => l.EndsWith("={Sensitive1}", StringComparison.Ordinal)));
    }

    [Fact]
    public void Data_included_on_request_is_encoded_and_listed_in_the_help()
    {
        var plan = TestPlans.Plan(TestPlans.Step(
            "licence",
            new ApplyRegistryAction([Sensitive("Licence"), new RegistryOperation { Key = Service, Name = "Start", Data = "4", OnlyIfKeyExists = true }])));

        var script = Exporter.Export(plan, new ScriptExportOptions { IncludeSensitiveContent = true });
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.DoesNotContain(Secret, script);
        Assert.DoesNotContain("$Sensitive1", script);
        Assert.Contains($"    - valeur de registre {Software}\\Licence", lines);
        Assert.Contains("            # Donnée sensible incluse à la demande (Base64, non chiffrée) : protéger ce script.", lines);
        Assert.Contains("\"Start\"=dword:00000004", lines);
        var start = Array.IndexOf(lines, "            Import-NtlRegistry -Description 'Appliquer 2 opérations de registre' -ControlSets $controlSets -Base64 @'");
        Assert.True(start > 0, "Import attendu absent.");
        var base64 = string.Concat(lines.Skip(start + 1).TakeWhile(l => l != "'@"));
        Assert.Contains($"\"Licence\"=\"{Secret}\"", Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
    }

    [Fact]
    public void Names_that_a_reg_file_cannot_represent_are_refused_by_the_script()
    {
        var script = Exporter.Export(TestPlans.Plan(TestPlans.Step("noms", new ApplyRegistryAction([Sensitive("a\r\nb"), Sensitive("c")]))));

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains(Lines(script), l => l.TrimStart().StartsWith("throw 'Appliquer 2 opérations de registre : un nom de clé ou de valeur contient un saut de ligne", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines(script), l => l.TrimStart().StartsWith("Import-NtlRegistry", StringComparison.Ordinal));
    }

    [Fact]
    public void Script_imports_the_same_bytes_as_the_native_writer()
    {
        if (!Available())
        {
            return;
        }

        RegistryOperation[] operations =
        [
            Sensitive("Texte", "l'été \"cité\" \\ {ControlSet} € \U0001F511"),
            Sensitive("Texte long", string.Concat(Enumerable.Repeat("0123456789", 12))),
            Sensitive("Texte multiligne", "a\r\nb\n"),
            Sensitive("Texte vide", string.Empty),
            Sensitive("Extensible", "%SystemRoot%\\x", RegistryValueType.ExpandString),
            Sensitive("Liste", "un\ndeux\r\n\r\nquatre", RegistryValueType.MultiString),
            Sensitive("Liste vide", string.Empty, RegistryValueType.MultiString),
            Sensitive("Décimal", " 42 ", RegistryValueType.DWord),
            Sensitive("Négatif", "-2147483648", RegistryValueType.DWord),
            Sensitive("Hexa", "0XdeadBEEF", RegistryValueType.DWord),
            Sensitive("Grand", "18446744073709551615", RegistryValueType.QWord),
            Sensitive("Grand négatif", "-2", RegistryValueType.QWord),
            Sensitive("Grand hexa", "0x0102030405060708", RegistryValueType.QWord),
            Sensitive("Octets", "01, ff 0a", RegistryValueType.Binary),
            Sensitive("Octets vides", string.Empty, RegistryValueType.Binary),
            Sensitive("Sans type", "0Aff", RegistryValueType.None),
            Sensitive("Nom \"cité\" \\ {Sensitive2}", "fin", key: Service),
        ];
        using var directory = new TempDirectory();
        var secrets = directory.Combine("secrets");
        var plan = TestPlans.Plan(TestPlans.Step("licence", new ApplyRegistryAction(operations)));
        PowerShellScriptExporter.WriteSensitiveContentFiles(plan, secrets);

        var run = Export(plan, directory, Options(directory), "-SensitiveContentDirectory", secrets);

        Assert.True(run.ExitCode == 0, run.ToString());
        var imported = RegFileParser.Parse(File.ReadAllText(directory.Combine("import.reg"), Encoding.Unicode));
        Assert.Empty(imported.Diagnostics);
        Assert.Equal(operations.Select(o => (o.Name, Convert.ToHexString(RegistryValueEncoder.Encode(o.Type, o.Data)), RegistryValueEncoder.NativeType(o.Type))),
            imported.Operations.Select(o => (o.Name, Convert.ToHexString(RegistryValueEncoder.Encode(o.Type, o.Data)), RegistryValueEncoder.NativeType(o.Type))));
        Assert.Equal(@"HKEY_LOCAL_MACHINE\NTLIKE_SYSTEM\ControlSet001\Services\Agent", RegFileWriter.FullKey(imported.Operations[^1].Key));
        Assert.Empty(Directory.GetFiles(directory.Combine("temp")));
        var journal = File.ReadAllText(directory.Combine("journal.log"));
        Assert.All(["0123456789", "deadBEEF", "SystemRoot"], text => Assert.DoesNotContain(text, run.Output + run.Errors + journal));
    }

    [Fact]
    public void Missing_or_invalid_data_stops_the_script_without_being_displayed()
    {
        if (!Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var secrets = directory.Combine("secrets");
        var plan = TestPlans.Plan(TestPlans.Step("licence", new ApplyRegistryAction([Sensitive("Code", "42", RegistryValueType.DWord)])));
        PowerShellScriptExporter.WriteSensitiveContentFiles(plan, secrets);
        File.WriteAllText(Path.Combine(secrets, "Code.txt"), "4294967296\r\n");

        var invalid = Export(plan, directory, Options(directory), "-SensitiveContentDirectory", secrets);
        var missing = Export(plan, directory, Options(directory));

        Assert.True(invalid.ExitCode == 1, invalid.ToString());
        Assert.Contains("Donnée sensible invalide (-Sensitive1) : nombre entier de 32 bits attendu, décimal ou hexadécimal (0x...).", invalid.Output);
        Assert.DoesNotContain("4294967296", invalid.Output + invalid.Errors + File.ReadAllText(directory.Combine("journal.log")));
        Assert.True(missing.ExitCode == 3, missing.ToString());
        Assert.Contains($"Contenu sensible requis pour {Software}\\Code : indiquer -Sensitive1 ou -SensitiveContentDirectory", missing.Output);
        Assert.False(File.Exists(directory.Combine("import.reg")));
    }

    /// <summary>reg.exe factice : conserve le fichier importé.</summary>
    private static ScriptExportOptions Options(TempDirectory directory)
    {
        var reg = directory.Combine("reg.sh");
        File.WriteAllText(reg, "#!/bin/sh\n[ \"$1\" = import ] && cp \"$2\" \"$(dirname \"$0\")/import.reg\"\n");
        MakeExecutable(reg);
        return new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(regPath: reg) };
    }
}
