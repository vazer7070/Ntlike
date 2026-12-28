using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Dism.Planning;

namespace Ntlike.Core.Tests.Components.Offline;

/// <summary>
/// Image factice (dossier et registre en mémoire) sur laquelle s'exécutent, avec <c>pwsh</c>, les scripts de retrait du plan.
/// La classe <c>Ntlike.Offline.Registry</c> du script est remplacée par un registre lu dans <c>registre.txt</c>.
/// </summary>
internal sealed class OfflineImageHarness : IDisposable
{
    private const string FakeRegistry = """
        Add-Type -TypeDefinition @'
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;

        namespace Ntlike.Offline
        {
            public static class Registry
            {
                private static readonly SortedDictionary<string, SortedDictionary<string, object>> Keys =
                    new SortedDictionary<string, SortedDictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

                public static void Load(string file)
                {
                    foreach (string line in File.ReadAllLines(file))
                    {
                        string[] f = line.Split('\t');
                        CreateKey(f[0]);
                        if (f.Length == 4)
                        {
                            Keys[f[0]][f[1]] = f[2] == "d" ? (object)int.Parse(f[3]) : f[2] == "m" ? (object)f[3].Split('|') : f[3];
                        }
                    }
                }

                public static void Save(string file)
                {
                    File.WriteAllLines(file, Keys.SelectMany(k => new[] { k.Key }.Concat(k.Value.Select(v => k.Key + "\t" + v.Key + "\t" + (v.Value is string[] ? string.Join("|", (string[])v.Value) : v.Value.ToString())))));
                }

                public static bool Exists(string key) { return Keys.ContainsKey(Check(key)); }

                public static string[] SubKeys(string key)
                {
                    string prefix = Check(key) + "\\";
                    return Keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.IndexOf('\\', prefix.Length) < 0).Select(k => k.Substring(prefix.Length)).ToArray();
                }

                public static string[] ValueNames(string key) { return Exists(key) ? Keys[key].Keys.ToArray() : new string[0]; }

                public static object Read(string key, string name)
                {
                    object value;
                    return Exists(key) && Keys[key].TryGetValue(name, out value) ? value : null;
                }

                public static void CreateKey(string key)
                {
                    Check(key);
                    for (int i = key.IndexOf('\\'); ; i = key.IndexOf('\\', i + 1))
                    {
                        string part = i < 0 ? key : key.Substring(0, i);
                        if (!Keys.ContainsKey(part)) { Keys[part] = new SortedDictionary<string, object>(StringComparer.OrdinalIgnoreCase); }
                        if (i < 0) { return; }
                    }
                }

                public static void Write(string key, string name, object value) { CreateKey(key); Keys[key][name] = value; }

                public static bool DeleteValue(string key, string name) { return Exists(key) && Keys[key].Remove(name); }

                public static bool DeleteKey(string key)
                {
                    if (!Exists(key)) { return false; }
                    if (Keys[key].ContainsKey("REFUS")) { throw new InvalidOperationException("Accès refusé"); }
                    foreach (string k in Keys.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase) || k.StartsWith(key + "\\", StringComparison.OrdinalIgnoreCase)).ToArray()) { Keys.Remove(k); }
                    return true;
                }

                private static string Check(string key)
                {
                    if (!key.StartsWith("NTLIKE_", StringComparison.Ordinal) || key.EndsWith("\\")) { throw new ArgumentException(key); }
                    return key;
                }
            }
        }
        '@

        """;

    private readonly PowerShellHarness _ps = new();
    private readonly List<string> _registry = [];

    public static bool Available => PowerShellHarness.Available;

    public string Root => _ps.PathOf("image");

    /// <summary>Crée un fichier de l'image (chemin relatif, <c>\</c>).</summary>
    public string AddFile(string relativePath) => _ps.CreateFile("x", ["image", .. relativePath.Split('\\')]);

    public void AddKeys(params string[] keys) => _registry.AddRange(keys);

    public void AddText(string key, string name, string value) => _registry.Add($"{key}\t{name}\ts\t{value}");

    public void AddNumber(string key, string name, int value) => _registry.Add($"{key}\t{name}\td\t{value}");

    public void AddList(string key, string name, params string[] values) => _registry.Add($"{key}\t{name}\tm\t{string.Join('|', values)}");

    /// <summary>Exécute le script d'une étape sur l'image ; échoue si le script échoue.</summary>
    /// <param name="step">Étape dont le script est lancé.</param>
    /// <param name="wrap">Le script est enveloppé comme par l'exécuteur.</param>
    public OfflineImageResult Run(PlanStep step, bool wrap = false)
    {
        var action = Assert.Single(step.Actions.OfType<PowerShellAction>());
        var script = action.Script.Replace("$mount = 'C:\\NTLike\\Mount\\Install'", $"$mount = '{Root}'", StringComparison.Ordinal);
        Assert.NotEqual(action.Script, script);
        Directory.CreateDirectory(Root);
        var before = _ps.PathOf("registre.txt");
        var after = _ps.PathOf("registre-apres.txt");
        File.WriteAllLines(before, _registry);
        var run = _ps.RunScript(
            FakeRegistry.Replace("\r\n", "\n", StringComparison.Ordinal)
            + $"[Ntlike.Offline.Registry]::Load('{before}')\n"
            + (wrap ? ScriptWarnings.Wrap(script) : script)
            + $"\n[Ntlike.Offline.Registry]::Save('{after}')\n");
        Assert.True(run.ExitCode == 0 && File.Exists(after), run.Output + run.Error);
        return new OfflineImageResult(
            run.Output,
            File.ReadAllLines(after),
            Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(Root, p).Replace('/', '\\'))
                .Order(StringComparer.Ordinal)
                .ToList());
    }

    public void Dispose() => _ps.Dispose();
}

/// <summary>Sortie du script, lignes du registre (clés et valeurs) et entrées restantes de l'image.</summary>
internal sealed record OfflineImageResult(string Output, IReadOnlyList<string> Registry, IReadOnlyList<string> Files);
