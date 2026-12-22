using Ntlike.Core.Planning;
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

        using var sandbox = new PostSetupSandbox(context);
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
            sandbox.Steps());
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

        using var sandbox = new PostSetupSandbox(context);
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
            sandbox.Steps());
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
}
