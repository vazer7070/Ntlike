using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Le script exporté importe des fichiers .reg par reg.exe ; l'exécuteur natif applique les opérations une par une. Le registre
/// obtenu doit être le même, alors que reg.exe crée toute clé citée entre crochets.
/// </summary>
public sealed class RegistryImportEquivalenceTests
{
    private const string Root = @"HKLM\NTLIKE_SOFTWARE\Test";
    private static readonly string[] Keys = [Root, Root + @"\A", Root + @"\A\B", Root + @"\C"];

    private static RegistryOperation Conditional(RegistryOperation operation)
    {
        operation.OnlyIfKeyExists = true;
        return operation;
    }

    private static string[] ScriptLines(params RegistryOperation[] operations)
    {
        var script = new PowerShellScriptExporter().Export(TestPlans.Plan(TestPlans.Step("registre", new ApplyRegistryAction(operations))));
        ScriptChecks.AssertPowerShell51(script);
        return script.Split("\r\n");
    }

    [Fact]
    public void Deleted_key_is_not_created_again_by_the_conditional_operations_that_follow()
    {
        var lines = ScriptLines(
            Conditional(RegistryOperation.SetDword(Root, "avant", 1)),
            Conditional(RegistryOperation.DeleteKey(Root)),
            Conditional(RegistryOperation.SetDword(Root, "après", 1)));

        // La seconde condition est évaluée après la suppression : la clé reste absente.
        Assert.Equal(2, lines.Count(l => l.TrimStart() == $"if (Test-NtlRegistryKey -Key '{Root}') {{"));
        Assert.Equal("\"avant\"=dword:00000001|\"après\"=dword:00000001", string.Join('|', lines.Where(l => l.StartsWith('"'))));
    }

    [Fact]
    public void Value_deletion_does_not_create_its_key()
    {
        var lines = ScriptLines(
            RegistryOperation.SetDword(Root + @"\A\B", "a", 1),
            RegistryOperation.DeleteValue(Root + @"\A", "créée par la ligne précédente"),
            RegistryOperation.DeleteValue(Root + @"\C", "absente"),
            RegistryOperation.DeleteValue(Root + @"\c", "absente aussi"),
            RegistryOperation.DeleteKey(Root + @"\A"),
            RegistryOperation.DeleteValue(Root + @"\A", "supprimée"));

        Assert.Equal(
            $"if (Test-NtlRegistryKey -Key '{Root}\\C') {{\nif (Test-NtlRegistryKey -Key '{Root}\\A') {{",
            string.Join('\n', lines.Select(l => l.Trim()).Where(l => l.StartsWith("if (Test-NtlRegistryKey", StringComparison.Ordinal))));
        Assert.Equal(4, lines.Count(l => l.TrimStart().StartsWith("Import-NtlRegistry -Description", StringComparison.Ordinal)));
    }

    [Fact]
    public void Script_and_native_writer_leave_the_same_registry()
    {
        var random = new Random(20261222);
        for (var round = 0; round < 1500; round++)
        {
            var native = new ModelRegistry();
            var exported = new ModelRegistry();
            foreach (var key in Keys.Where(_ => random.Next(3) == 0))
            {
                native.Set(key, "initiale", "1");
                exported.Set(key, "initiale", "1");
            }

            var operations = Enumerable.Range(0, random.Next(1, 8)).Select(i =>
            {
                var key = Keys[random.Next(Keys.Length)];
                var operation = random.Next(5) switch
                {
                    0 => RegistryOperation.DeleteKey(key),
                    1 => new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = key },
                    2 => RegistryOperation.DeleteValue(key, random.Next(2) == 0 ? "initiale" : "v"),
                    _ => RegistryOperation.SetDword(key, "v", (uint)i),
                };
                return random.Next(3) == 0 ? Conditional(operation) : operation;
            }).ToArray();

            native.ApplyOneByOne(operations);
            exported.RunScript(new PowerShellScriptExporter().Export(TestPlans.Plan(TestPlans.Step("registre", new ApplyRegistryAction(operations)))));

            var plan = string.Join("\n", operations.Select(o => $"{o.Kind} {o.Key}\\{o.Name} {(o.OnlyIfKeyExists ? "si la clé existe" : string.Empty)}"));
            Assert.True(native.ToString() == exported.ToString(), $"Tour {round}\n{plan}\n--- natif\n{native}\n--- script\n{exported}");
        }
    }

    [Fact]
    public void Control_set_token_is_replaced_in_keys_and_kept_in_data()
    {
        if (!Available())
        {
            return;
        }

        const string service = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Agent";
        using var directory = new TempDirectory();
        var reg = directory.Combine("reg.sh");
        File.WriteAllText(reg, "#!/bin/sh\n[ \"$1\" = import ] && cp \"$2\" \"$(dirname \"$0\")/import.reg\"\n");
        MakeExecutable(reg);
        RegistryOperation[] operations =
        [
            RegistryOperation.SetString(service, "Chemin", @"\Registry\Machine\System\{ControlSet}\Services"),
            RegistryOperation.SetString(service, null, "[{ControlSet}]"),
            RegistryOperation.DeleteKey(service + @"\Ancien"),
        ];

        var run = Export(
            TestPlans.Plan(TestPlans.Step("service", new ApplyRegistryAction(operations))),
            directory,
            new ScriptExportOptions { RequireAdministrator = false, Tools = Tools(regPath: reg) });

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal(
            RegFileWriter.Write(ControlSetResolver.Resolve(operations, _ => null)),
            File.ReadAllText(directory.Combine("import.reg"), Encoding.Unicode));
    }

    /// <summary>Registre minimal : la création d'une clé crée ses parentes, sa suppression supprime ses descendantes.</summary>
    private sealed class ModelRegistry
    {
        private readonly SortedSet<string> _keys = new(StringComparer.Ordinal);
        private readonly SortedDictionary<string, string> _values = new(StringComparer.Ordinal);

        public void Set(string key, string name, string data)
        {
            Create(key);
            _values[RegFileWriter.FullKey(key) + "|" + name] = data;
        }

        /// <summary>Contrat d'<see cref="IRegistryEditor.Apply"/> : opérations appliquées une par une.</summary>
        public void ApplyOneByOne(IEnumerable<RegistryOperation> operations)
        {
            foreach (var operation in operations.Where(o => !o.OnlyIfKeyExists || Exists(o.Key)))
            {
                switch (operation.Kind)
                {
                    case RegistryOperationKind.SetValue:
                        Set(operation.Key, operation.Name!, RegFileWriter.ParseDword(operation.Data!).ToString("x8"));
                        break;
                    case RegistryOperationKind.CreateKey:
                        Create(operation.Key);
                        break;
                    case RegistryOperationKind.DeleteValue:
                        _values.Remove(RegFileWriter.FullKey(operation.Key) + "|" + operation.Name);
                        break;
                    case RegistryOperationKind.DeleteKey:
                        Delete(operation.Key);
                        break;
                }
            }
        }

        /// <summary>Effet des imports du script, avec leur garde ; <c>[CLÉ]</c> crée la clé, comme reg.exe.</summary>
        public void RunScript(string script)
        {
            var skipped = false;
            string? imported = null;
            string? key = null;
            foreach (var line in script.Split("\r\n"))
            {
                if (imported is not null)
                {
                    if (line == "'@")
                    {
                        imported = null;
                    }
                    else if (skipped || line.Length == 0 || line == RegFileWriter.Header)
                    {
                        continue;
                    }
                    else if (line.StartsWith("[-", StringComparison.Ordinal))
                    {
                        Delete(line[2..^1]);
                    }
                    else if (line.StartsWith('['))
                    {
                        Create(key = line[1..^1]);
                    }
                    else
                    {
                        var parts = line.Split('=');
                        var name = parts[0].Trim('"');
                        if (parts[1] == "-")
                        {
                            _values.Remove(key + "|" + name);
                        }
                        else
                        {
                            Set(key!, name, parts[1]["dword:".Length..]);
                        }
                    }
                }
                else if (line.StartsWith("            if (Test-NtlRegistryKey -Key '", StringComparison.Ordinal))
                {
                    skipped = !Exists(line.Split('\'')[1]);
                }
                else if (line == "            }")
                {
                    skipped = false;
                }
                else if (line.TrimStart().StartsWith("Import-NtlRegistry -Description", StringComparison.Ordinal))
                {
                    imported = line;
                }
            }
        }

        public override string ToString() => string.Join("\n", [.. _keys, .. _values.Select(v => $"{v.Key}={v.Value}")]);

        private bool Exists(string key) => _keys.Contains(RegFileWriter.FullKey(key));

        private void Create(string key)
        {
            var full = RegFileWriter.FullKey(key);
            for (var end = full.Length; end > 0; end = full.LastIndexOf('\\', end - 1))
            {
                _keys.Add(full[..end]);
            }
        }

        private void Delete(string key)
        {
            var full = RegFileWriter.FullKey(key);
            _keys.RemoveWhere(k => k == full || k.StartsWith(full + "\\", StringComparison.Ordinal));
            foreach (var value in _values.Keys.Where(v => v.StartsWith(full + "|", StringComparison.Ordinal) || v.StartsWith(full + "\\", StringComparison.Ordinal)).ToList())
            {
                _values.Remove(value);
            }
        }
    }
}
