using System.Text;
using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Exécute réellement PostSetup.ps1 avec <c>pwsh</c> dans un dossier temporaire (charge utile, journaux, variables
/// d'environnement redirigés ; redémarrage remplacé par une simulation). Seuls des extraits PowerShell sont exécutés :
/// aucun programme Windows n'est lancé.
/// </summary>
public class PostSetupRuntimeTests
{
    [Fact]
    public void PostSetupScript_RunsHooksInOrderAndKeepsSecretsOutOfLogs()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string presetName = "Démo « Atelier » l’été";
        var context = Context(NewPreset(p =>
        {
            p.Name = presetName;
            Quiet(p.PostSetup);
        }));
        var hooks = context.Contributions.SetupCompleteHooks;
        hooks.Add(Hook("Fin", "Write-NtlikeLog -Message ('racine : ' + $NtlikeRoot)", PostSetupHookStage.Final, order: 3));
        hooks.Add(Hook("Début", "Write-NtlikeLog -Message 'marqueur-debut'", PostSetupHookStage.Early));
        hooks.Add(Hook("Avant", "Write-Output 'marqueur-avant'", PostSetupHookStage.BeforeSoftware));
        hooks.Add(Hook(
            "Jonction",
            "$valeur = '" + Secret + "'\nWrite-Output $valeur\nWrite-Host $valeur\nWrite-Warning $valeur\nWrite-Error $valeur -ErrorAction Continue\nRequest-NtlikeReboot -Reason 'jonction-test'",
            PostSetupHookStage.AfterSoftware,
            secret: true));
        hooks.Add(Hook("Refus", "$valeur = '" + Secret + "'\nthrow ('Mot de passe refusé : ' + $valeur)", PostSetupHookStage.AfterSoftware, secret: true, order: 1));
        hooks.Add(Hook("Échec toléré", "throw 'echec-volontaire'", PostSetupHookStage.Final, order: 1));
        hooks.Add(Hook("Syntaxe", "if ($a {", PostSetupHookStage.Final, order: 2));

        using var sandbox = new Sandbox(context);
        Assert.True(File.Exists(sandbox.Payload("Scripts", "Secrets", "Hook-03-jonction.ps1")));
        var run = sandbox.Run();

        Assert.True(run.ExitCode == 1, run.StandardOutput + run.StandardError);
        var result = sandbox.Result();
        Assert.Equal(1, result.GetProperty("exitCode").GetInt32());
        Assert.False(result.GetProperty("aborted").GetBoolean());
        Assert.True(result.GetProperty("rebootRequested").GetBoolean());
        Assert.Equal(["jonction-test"], result.GetProperty("rebootReasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(presetName, result.GetProperty("preset").GetString());
        Assert.Equal("System", result.GetProperty("context").GetString());
        Assert.Equal(
            [
                ("Extrait (début) : Début", "Succeeded"),
                ("Extrait (avant les logiciels) : Avant", "Succeeded"),
                ("Extrait (après les logiciels) : Jonction", "Succeeded"),
                ("Extrait (après les logiciels) : Refus", "Failed"),
                ("Extrait (fin) : Échec toléré", "Failed"),
                ("Extrait (fin) : Syntaxe", "Failed"),
                ("Extrait (fin) : Fin", "Succeeded"),
                ("Suppression de la charge utile", "Succeeded"),
                ("Redémarrage", "Succeeded"),
            ],
            Steps(result));
        var messages = result.GetProperty("steps").EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!, s => s.GetProperty("message").GetString() ?? string.Empty);
        Assert.StartsWith("détails masqués (étape sensible)", messages["Extrait (après les logiciels) : Refus"], StringComparison.Ordinal);
        Assert.Contains("echec-volontaire", messages["Extrait (fin) : Échec toléré"]);
        Assert.Contains("Erreur de syntaxe dans l'extrait", messages["Extrait (fin) : Syntaxe"]);

        var log = sandbox.Log();
        Assert.True(IndexOf(log, "marqueur-debut") < IndexOf(log, "    marqueur-avant"));
        Assert.True(IndexOf(log, "    marqueur-avant") < IndexOf(log, "Redémarrage demandé : jonction-test"));
        Assert.True(IndexOf(log, "Redémarrage demandé : jonction-test") < IndexOf(log, "racine : " + sandbox.PayloadRoot));
        Assert.Contains("Redémarrage simulé (demandé : True)", log);

        foreach (var text in sandbox.AllLogs().Append(run.StandardOutput).Append(run.StandardError))
        {
            Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Mot de passe refusé", text, StringComparison.Ordinal);
        }

        Assert.NotEmpty(Directory.GetFiles(sandbox.Logs, "PostSetup.transcript-*.log"));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
        Assert.False(File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")));
    }

    [Fact]
    public void PostSetupScript_BlockingFailureSkipsLaterStepsButStillCleansUp()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var context = Context(NewPreset(p => Quiet(p.PostSetup)));
        var hooks = context.Contributions.SetupCompleteHooks;
        hooks.Add(Hook("Bloquant", "throw 'arret-volontaire'", PostSetupHookStage.Early, continueOnError: false));
        hooks.Add(Hook("Ignoré", "Write-NtlikeLog -Message 'jamais-execute'", PostSetupHookStage.BeforeSoftware));
        hooks.Add(Hook("Ignoré aussi", "Write-NtlikeLog -Message 'jamais-execute'", PostSetupHookStage.Final));

        using var sandbox = new Sandbox(context);
        var run = sandbox.Run();

        Assert.True(run.ExitCode == 2, run.StandardOutput + run.StandardError);
        var result = sandbox.Result();
        Assert.True(result.GetProperty("aborted").GetBoolean());
        Assert.False(result.GetProperty("rebootRequested").GetBoolean());
        Assert.Equal(
            [
                ("Extrait (début) : Bloquant", "Failed"),
                ("Extrait (avant les logiciels) : Ignoré", "Skipped"),
                ("Extrait (fin) : Ignoré aussi", "Skipped"),
                ("Suppression de la charge utile", "Succeeded"),
                ("Redémarrage", "Succeeded"),
            ],
            Steps(result));
        var log = sandbox.Log();
        Assert.DoesNotContain("jamais-execute", log);
        Assert.Contains("arret-volontaire", log);
        Assert.Contains("Étape bloquante : les étapes suivantes sont ignorées", log);
        Assert.Contains("Redémarrage simulé (demandé : False)", run.StandardOutput);
        Assert.False(File.Exists(sandbox.Payload("Scripts", "PostSetup.ps1")));
    }

    /// <summary>Options sans attente du réseau, sans suppression des fichiers de réponses ni redémarrage.</summary>
    private static void Quiet(PostSetupOptions options)
    {
        options.WaitForNetwork = false;
        options.CleanupAnswerFiles = false;
        options.RebootWhenDone = false;
        options.DeletePayloadWhenDone = true;
    }

    private static List<(string Name, string Status)> Steps(JsonElement result) =>
        result.GetProperty("steps").EnumerateArray()
            .Select(s => (s.GetProperty("name").GetString()!, s.GetProperty("status").GetString()!))
            .ToList();

    /// <summary>Charge utile, journaux et variables d'environnement d'un poste simulé dans un dossier temporaire.</summary>
    private sealed class Sandbox : IDisposable
    {
        private const string PayloadPrefix = PayloadConventions.RootInImage + @"\";

        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-postsetup-");

        public Sandbox(PlanContext context)
        {
            PayloadRoot = Create("payload");
            Logs = Create("logs");
            var preview = PostSetupPlanner.Preview(context, includeSensitiveContent: true);
            foreach (var file in preview.Files.Where(f => f.PathInImage.StartsWith(PayloadPrefix, StringComparison.OrdinalIgnoreCase)))
            {
                var parts = file.PathInImage[PayloadPrefix.Length..].Split('\\');
                var path = Payload(parts);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var content = file.FileName == PostSetupPaths.PostSetupScriptName ? Patch(file.Content) : file.Content;
                File.WriteAllText(path, content, EncodingFor(file.Encoding));
            }
        }

        public string PayloadRoot { get; }

        public string Logs { get; }

        public string Payload(params string[] parts) => Path.Combine([PayloadRoot, .. parts]);

        public PowerShellRun Run()
        {
            var temp = Create("temp");
            var environment = new Dictionary<string, string>
            {
                ["TEMP"] = temp,
                ["TMP"] = temp,
                ["ProgramData"] = Create("programdata"),
                ["LOCALAPPDATA"] = Create("localappdata"),
            };
            if (!OperatingSystem.IsWindows())
            {
                environment["SystemRoot"] = Create("windows");
            }

            return PowerShellRunner.RunFile(Payload("Scripts", PostSetupPaths.PostSetupScriptName), environment);
        }

        public string Log() => File.ReadAllText(Path.Combine(Logs, "PostSetup.log"));

        public JsonElement Result()
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Logs, "PostSetup.result.json")));
            return document.RootElement.Clone();
        }

        public IEnumerable<string> AllLogs() =>
            Directory.EnumerateFiles(Logs, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();

        public void Dispose()
        {
            try
            {
                _root.Delete(recursive: true);
            }
            catch (IOException)
            {
                // Dossier temporaire : un fichier encore ouvert n'empêche pas le test d'aboutir.
            }
        }

        private static Encoding EncodingFor(TextFileEncoding encoding) => encoding switch
        {
            TextFileEncoding.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
            TextFileEncoding.Ascii => Encoding.ASCII,
            TextFileEncoding.Utf16LeBom => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
            _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        private string Create(string name) => Directory.CreateDirectory(Path.Combine(_root.FullName, name)).FullName;

        /// <summary>Redirige la racine et les journaux vers le bac à sable et simule le redémarrage.</summary>
        private string Patch(string script)
        {
            var lines = script.Split("\r\n").ToList();
            Replace(lines, "$NtlikeRoot = ", "$NtlikeRoot = " + PowerShellLiteral.Quote(PayloadRoot));
            Replace(lines, "$NtlikeLogDir = ", "$NtlikeLogDir = " + PowerShellLiteral.Quote(Logs));
            var execution = lines.IndexOf("# ----- Exécution -----");
            Assert.True(execution > 0);
            lines.Insert(execution, "function Invoke-NtlikeRestart { Write-NtlikeLog -Message ('Redémarrage simulé (demandé : {0})' -f $script:NtlikeRebootRequested) }");
            return string.Join("\r\n", lines);
        }

        private static void Replace(List<string> lines, string prefix, string replacement)
        {
            var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            lines[index] = replacement;
        }
    }
}
