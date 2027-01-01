using System.Runtime.CompilerServices;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary><c>Templates/Trials/Find-Secrets.ps1</c> sur un faux Windows qui contient des secrets sous toutes leurs formes.</summary>
public sealed class FindSecretsTests : IDisposable
{
    private const string Secret = "Pa55 & l'été <7419>";

    private readonly DirectoryInfo _windows = Directory.CreateTempSubdirectory("ntlike-secrets-");

    public void Dispose() => _windows.Delete(recursive: true);

    [Fact]
    public void Script_RunsUnderWindowsPowerShell51() => ScriptChecks.AssertPowerShell51(File.ReadAllText(ScriptPath()));

    /// <summary>Le code C# du script est compilé sur le poste examiné, par le compilateur de Windows PowerShell 5.1.</summary>
    [Fact]
    public void Code_CompilesWithCSharp5()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var code = Regex.Match(File.ReadAllText(ScriptPath()), @"@'\r?\n(using .*?)\r?\n'@", RegexOptions.Singleline).Groups[1].Value;
        Assert.NotEmpty(code);

        // Windows PowerShell 5.1 ne compile que C# 5 ; à PowerShell 7, il faut le demander.
        var option = PowerShellEngine.Desktop is null ? "-CompilerOptions '-langversion:5' " : string.Empty;
        var run = PowerShellRunner.Run($"Add-Type {option}-TypeDefinition @'\n{code}\n'@\n[NtlikeSearch.Scanner].FullName");

        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Contains("NtlikeSearch.Scanner", run.StandardOutput);
    }

    public static TheoryData<string, string> Forms()
    {
        static string Base64(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
        return new TheoryData<string, string>
        {
            { "texte", Secret },
            { "XML", $"<Password><Value>{SecurityElement.Escape(Secret)}</Value></Password>" },
            { "JSON", JsonSerializer.Serialize(new { secret = Secret }) },
            { "URL", "https://exemple.invalid/?p=" + Uri.EscapeDataString(Secret) },
            { "URL", "https://exemple.invalid/?p=" + Uri.EscapeDataString(Secret).Replace("%27", "'", StringComparison.Ordinal) },
            { "PowerShell", $"$p = '{Secret.Replace("'", "''", StringComparison.Ordinal)}'" },
            { "Base64 d'un texte UTF-16", Base64(Secret) },
            { "Base64 d'un texte UTF-16", $"<Value>{Base64(Secret + "Password")}</Value>" },
            { "Base64 d'un texte UTF-16", $"<Value>{Base64(Secret + "AdministratorPassword")}</Value>" },
            { "Base64 d'un texte UTF-16", "powershell -EncodedCommand " + Base64("$p='" + Secret + "'") },
            { "Base64 d'un texte UTF-16", "powershell -EncodedCommand " + Base64("$pp='" + Secret + "'") },
            { "Base64 d'un texte UTF-8", "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("svc:" + Secret)) },
        };
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void EveryForm_IsFoundInEveryEncoding(string form, string content)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        Write("Panther/utf8.xml", Encoding.UTF8.GetBytes(content));
        Write("System32/Tasks/NTLike/utf16", Encoding.Unicode.GetBytes(content));
        Write("System32/winevt/Logs/journal.evtx", [1, .. Encoding.Unicode.GetBytes(content), 2]);
        Write("Logs/latin.log", Encoding.Latin1.GetBytes(content));
        Write("Logs/sain.log", Encoding.UTF8.GetBytes("Pa55 & l'été <7418>"));

        var (output, hits) = Find();

        Assert.Equal(["Logs/latin.log", "Panther/utf8.xml", "System32/Tasks/NTLike/utf16", "System32/winevt/Logs/journal.evtx"], hits.Select(h => h.Place).Distinct().Order(StringComparer.Ordinal));
        Assert.Contains(hits, h => h.Place == "Panther/utf8.xml" && h.Form == form + ", UTF-8");
        Assert.Contains(hits, h => h.Place == "System32/Tasks/NTLike/utf16" && h.Form == form + ", UTF-16");
        Assert.Contains("5 fichiers", output);
        AssertWithoutValue(output);
    }

    /// <summary>Un secret à cheval sur deux lectures est trouvé, et compté une fois.</summary>
    [Fact]
    public void Secret_AcrossTwoBlocksIsCountedOnce()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(Secret);
        var content = new byte[3 * 1024 * 1024];
        foreach (var offset in new[] { 0, (1 << 20) - 5, (1 << 20) + 40, (2 << 20) + 100, content.Length - bytes.Length })
        {
            bytes.CopyTo(content, offset);
        }

        Write("Temp/grand.bin", content);

        Assert.Equal(5, Assert.Single(Find().Hits).Count);
    }

    /// <summary>Avec une date, les fichiers d'origine sont laissés de côté, sauf là où une date ne prouve rien.</summary>
    [Fact]
    public void Since_LeavesTheOriginalFilesAside()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var secret = Encoding.UTF8.GetBytes(Secret);
        Write("Windows/System32/origine.dll", secret, 2001);
        Write("Windows/System32/ecrit.dll", secret);
        Write("Windows/System32/winevt/Logs/System.evtx", secret, 2001);
        Write("Users/Testeur/copie.txt", secret, 2001);

        var (output, hits) = Find(arguments: "-Since '2010-01-01'");

        Assert.Equal(["Users/Testeur/copie.txt", "Windows/System32/ecrit.dll", "Windows/System32/winevt/Logs/System.evtx"], hits.Select(h => h.Place).Order(StringComparer.Ordinal));
        Assert.Contains("1 antérieurs non lus", output);
    }

    [Fact]
    public void Places_AreToldWithoutTheValue()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string name = "Secret-7419";
        Write("Temp/copie-" + name + ".txt", []);
        Write("Temp/ignore/" + "a.txt", Encoding.UTF8.GetBytes(name));
        Write("pagefile.sys", Encoding.UTF8.GetBytes(name));

        var (output, hits) = Find(name, "-Exclude '*ignore*'");

        var hit = Assert.Single(hits);
        Assert.Equal(("Temp/copie-***.txt", "nom du fichier"), (hit.Place, hit.Form));
        Assert.DoesNotContain(name, output);
    }

    /// <summary>Une ruche donne la clé et la valeur ; un reste hors de toute valeur est signalé à part.</summary>
    [Fact]
    public void Hive_GivesTheKeyAndTheValue()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var large = new byte[40000];
        Encoding.Unicode.GetBytes(Secret).CopyTo(large, 16344 - 6);
        Write("System32/config/SOFTWARE", HiveBuilder.Build(
            [("DefaultPassword", Encoding.Unicode.GetBytes(Secret + "\0")), ("Autre", Encoding.Unicode.GetBytes("rien\0")), ("Gros", large)], []));
        Write("System32/config/SYSTEM", HiveBuilder.Build([("Autre", [1, 0, 0, 0])], Encoding.Unicode.GetBytes(Secret)));

        var (output, hits) = Find();

        Assert.Equal(
            [
                "System32/config/SOFTWARE : Microsoft/Winlogon!DefaultPassword",
                "System32/config/SOFTWARE : Microsoft/Winlogon!Gros",
                "System32/config/SYSTEM (valeur supprimée, nom de clé ou journal de la ruche)",
            ],
            hits.Select(h => h.Place.Replace('\\', '/')).Distinct().Order(StringComparer.Ordinal));
        AssertWithoutValue(output);
    }

    [Theory]
    [InlineData("Zq7!x", "-Variables NTL_TEST_SECRET", "moins de 8 caractères")]
    [InlineData("assez-long", "", "Aucun secret")]
    [InlineData("assez-long", "-Variables NTL_TEST_ABSENTE", "NTL_TEST_ABSENTE")]
    public void Refusals_AreExplained(string value, string arguments, string message)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var run = PowerShellRunner.Run(
            $"& '{ScriptPath()}' {arguments} -Root '{_windows.FullName}'",
            new Dictionary<string, string> { ["NTL_TEST_SECRET"] = value });

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(message, run.StandardError + run.StandardOutput);
        Assert.DoesNotContain(value, run.StandardError + run.StandardOutput);
    }

    private static void AssertWithoutValue(string output)
    {
        Assert.DoesNotContain("7419", output);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.Unicode.GetBytes(Secret))[..12], output);
    }

    private (string Output, List<Hit> Hits) Find(string secret = Secret, string arguments = "") => Find(_windows.FullName, secret, arguments);

    /// <summary>Lieux d'un dossier où le secret se trouve encore, sous n'importe quelle forme, avec des barres obliques.</summary>
    internal static IReadOnlyList<string> Search(string root, string secret) => [.. Find(root, secret, string.Empty).Hits.Select(h => h.Place).Distinct()];

    private static (string Output, List<Hit> Hits) Find(string root, string secret, string arguments)
    {
        var run = PowerShellRunner.Run(
            $"$found = @(& '{ScriptPath()}' -Variables NTL_TEST_SECRET -Root '{root}' {arguments})\nWrite-Host ('#' + (ConvertTo-Json -InputObject $found -Compress))",
            new Dictionary<string, string> { ["NTL_TEST_SECRET"] = secret });
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var json = run.StandardOutput.Split('\n').Single(l => l.StartsWith('#'))[1..];
        return (run.StandardOutput, JsonDocument.Parse(json).RootElement.EnumerateArray()
            .Select(e => new Hit(
                e.GetProperty("Lieu").GetString()!.Replace(root, string.Empty, StringComparison.Ordinal).TrimStart('/', '\\').Replace(OperatingSystem.IsWindows() ? '\\' : '/', '/'),
                e.GetProperty("Forme").GetString()!,
                e.GetProperty("Nombre").GetInt32()))
            .ToList());
    }

    private void Write(string path, byte[] content, int? year = null)
    {
        var file = Path.Combine(_windows.FullName, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, content);
        if (year is { } value)
        {
            var date = new DateTime(value, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetCreationTimeUtc(file, date);
            File.SetLastWriteTimeUtc(file, date);
        }
    }

    private static string ScriptPath([CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "..", "src", "Ntlike.Core", "Templates", "Trials", "Find-Secrets.ps1"));

    private sealed record Hit(string Place, string Form, int Count);

    /// <summary>Ruche minimale : racine, Microsoft\Winlogon et ses valeurs, puis une cellule libre.</summary>
    internal static class HiveBuilder
    {
        public static byte[] Build(IReadOnlyList<(string Name, byte[] Data)> values, byte[] free)
        {
            var bin = new List<byte>(new byte[0x20]);
            var root = Allocate(0x50 + 8);
            var microsoft = Allocate(0x50 + 12);
            var winlogon = Allocate(0x50 + 12);
            Key(root, "ROOT", 0x2C, winlogon: -1, child: microsoft);
            Key(microsoft, "Microsoft", 0x20, winlogon: -1, child: winlogon);
            Key(winlogon, "Winlogon", 0x20, winlogon: 0, child: -1);
            var list = Allocate(4 * values.Count);
            Put(winlogon + 4 + 0x24, values.Count);
            Put(winlogon + 4 + 0x28, list);
            for (var i = 0; i < values.Count; i++)
            {
                var (name, data) = values[i];
                var value = Allocate(0x14 + name.Length);
                Put(list + 4 + (4 * i), value);
                Text(value + 4, "vk");
                PutShort(value + 4 + 2, name.Length);
                Put(value + 4 + 4, data.Length <= 4 ? data.Length | int.MinValue : data.Length);
                Put(value + 4 + 0xC, data.Length <= 4 ? 4 : 1);
                PutShort(value + 4 + 0x10, 1);
                Text(value + 4 + 0x14, name);
                if (data.Length <= 4)
                {
                    Bytes(value + 4 + 8, data);
                }
                else if (data.Length <= 16344)
                {
                    var cell = Allocate(data.Length);
                    Bytes(cell + 4, data);
                    Put(value + 4 + 8, cell);
                }
                else
                {
                    var parts = data.Chunk(16344).ToList();
                    var header = Allocate(12);
                    var offsets = Allocate(4 * parts.Count);
                    Text(header + 4, "db");
                    PutShort(header + 4 + 2, parts.Count);
                    Put(header + 4 + 4, offsets);
                    Put(value + 4 + 8, header);
                    for (var p = 0; p < parts.Count; p++)
                    {
                        var cell = Allocate(16344 + 4);
                        Bytes(cell + 4, parts[p]);
                        Put(offsets + 4 + (4 * p), cell);
                    }
                }
            }

            if (free.Length > 0)
            {
                var cell = Allocate(free.Length);
                Bytes(cell + 4, free);
                Put(cell, Math.Abs(BitConverter.ToInt32([.. bin[cell..(cell + 4)]])));
            }

            // La fin du bloc de 4 Ko est une cellule libre.
            var size = (bin.Count + 8 + 0xFFF) & ~0xFFF;
            var rest = bin.Count;
            bin.AddRange(new byte[size - rest]);
            Put(rest, size - rest);
            Text(0, "hbin");
            Put(8, size);

            var file = new byte[0x1000 + size];
            Encoding.ASCII.GetBytes("regf").CopyTo(file, 0);
            foreach (var (offset, value) in new[] { (4, 1), (8, 1), (0x14, 1), (0x18, 5), (0x20, 1), (0x24, root), (0x28, size), (0x2C, 1) })
            {
                BitConverter.GetBytes(value).CopyTo(file, offset);
            }

            var checksum = 0u;
            for (var i = 0; i < 0x1FC; i += 4)
            {
                checksum ^= BitConverter.ToUInt32(file, i);
            }

            BitConverter.GetBytes(checksum).CopyTo(file, 0x1FC);
            bin.CopyTo(file, 0x1000);
            return file;

            int Allocate(int length)
            {
                var offset = bin.Count;
                var total = (length + 4 + 7) & ~7;
                bin.AddRange(new byte[total]);
                Put(offset, -total);
                return offset;
            }

            void Key(int cell, string name, int flags, int winlogon, int child)
            {
                Text(cell + 4, "nk");
                PutShort(cell + 4 + 2, flags);
                foreach (var unused in new[] { 0x10, 0x1C, 0x20, 0x28, 0x2C, 0x30 })
                {
                    Put(cell + 4 + unused, winlogon < 0 || unused != 0x28 ? -1 : 0);
                }

                PutShort(cell + 4 + 0x48, name.Length);
                Text(cell + 4 + 0x4C, name);
                if (child >= 0)
                {
                    var subkeys = Allocate(12);
                    Text(subkeys + 4, "lf");
                    PutShort(subkeys + 4 + 2, 1);
                    Put(subkeys + 4 + 4, child);
                    Put(cell + 4 + 0x14, 1);
                    Put(cell + 4 + 0x1C, subkeys);
                }
            }

            void Put(int at, int value) => Bytes(at, BitConverter.GetBytes(value));

            void PutShort(int at, int value) => Bytes(at, BitConverter.GetBytes((ushort)value));

            void Text(int at, string value) => Bytes(at, Encoding.ASCII.GetBytes(value));

            void Bytes(int at, byte[] value)
            {
                for (var i = 0; i < value.Length; i++)
                {
                    bin[at + i] = value[i];
                }
            }
        }
    }
}
