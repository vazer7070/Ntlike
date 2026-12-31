using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

public class PostSetupScriptTests
{
    [Fact]
    public void PostSetupScript_RunsStagesInOrder()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip"));
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "Write-Output 'ok'" });
            p.PostSetup.RebootWhenDone = true;
        }));
        context.Contributions.SetupCompleteHooks.Add(Hook("Fin", "Write-Output 'fin'", PostSetupHookStage.Final));
        context.Contributions.SetupCompleteHooks.Add(Hook("Avant", "Write-Output 'avant'", PostSetupHookStage.BeforeSoftware));
        context.Contributions.SetupCompleteHooks.Add(Hook("Après", "Write-Output 'apres'", PostSetupHookStage.AfterSoftware));
        context.Contributions.SetupCompleteHooks.Add(Hook("Début", "Write-Output 'debut'", PostSetupHookStage.Early));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        var order = new[]
        {
            "'Extrait (début) : Début'",
            "'Attente du réseau'",
            "'Extrait (avant les logiciels) : Avant'",
            "'Logiciel 01 : Paquet'",
            "'Script 01 : Réglages'",
            "'Extrait (après les logiciels) : Après'",
            "'Extrait (fin) : Fin'",
            "'Suppression des copies du fichier de réponses'",
            "'Suppression de la charge utile'",
            "'Redémarrage'",
            "$script:NtlikeExitCode = Complete-NtlikeSession",
            "catch {",
            "finally {",
            "exit $script:NtlikeExitCode",
        };
        var positions = order.Select(f => IndexOf(body, f)).ToList();
        Assert.Equal(positions.Order().ToList(), positions);
        Assert.Contains("$script:NtlikeRebootWhenDone = $true", PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));
    }

    [Fact]
    public void Hooks_AreSortedByOrderThenContributionOrderWithinAStage()
    {
        var context = Context(NewPreset());
        context.Contributions.SetupCompleteHooks.Add(Hook("Troisième", "Write-Output 3", order: 5));
        context.Contributions.SetupCompleteHooks.Add(Hook("Premier", "Write-Output 1", order: 1));
        context.Contributions.SetupCompleteHooks.Add(Hook("Second", "Write-Output 2", order: 1));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        Assert.True(IndexOf(body, "'Extrait (fin) : Premier'") < IndexOf(body, "'Extrait (fin) : Second'"));
        Assert.True(IndexOf(body, "'Extrait (fin) : Second'") < IndexOf(body, "'Extrait (fin) : Troisième'"));
    }

    [Fact]
    public void BlockingItems_AreWrappedWithContinueOnErrorFalse()
    {
        var item = Winget("Paquet", "7zip.7zip");
        item.ContinueOnError = false;
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.Software.Add(item);
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Bloquant", Content = "exit 1", ContinueOnError = false });
        }));
        context.Contributions.SetupCompleteHooks.Add(Hook("Critique", "throw 'x'", PostSetupHookStage.Early, continueOnError: false));
        context.Contributions.SetupCompleteHooks.Add(Hook("Toléré", "throw 'y'", PostSetupHookStage.Early));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        Assert.Contains("Invoke-NtlikeStep -Name 'Logiciel 01 : Paquet' -ContinueOnError $false -ScriptBlock { Install-NtlikeSoftware -Item $script:NtlikeSoftware['01-paquet'] }", body);
        Assert.Contains("Invoke-NtlikeStep -Name 'Script 01 : Bloquant' -ContinueOnError $false -ScriptBlock { Invoke-NtlikeScriptItem -Item $script:NtlikeScripts['01-bloquant'] }", body);
        Assert.Contains("Invoke-NtlikeStep -Name 'Extrait (début) : Critique' -ContinueOnError $false -Replay -ScriptText @'\r\nthrow 'x'\r\n'@", body);
        Assert.Contains("Invoke-NtlikeStep -Name 'Extrait (début) : Toléré' -ContinueOnError $true -Replay -ScriptText @'\r\nthrow 'y'\r\n'@", body);
    }

    [Fact]
    public void CleanupAndRestart_AlwaysRun()
    {
        var context = Context(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z.exe"))));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        Assert.Contains("Invoke-NtlikeStep -Name 'Suppression des copies du fichier de réponses' -ContinueOnError $true -Always -ScriptBlock { $null = Remove-NtlikeAnswerFiles }", body);
        Assert.Contains("Invoke-NtlikeStep -Name 'Suppression de la charge utile' -ContinueOnError $true -Always -ScriptBlock {", body);
        Assert.Contains("Remove-NtlikeSoftwarePayload -Keys @('01-7-zip')", body);
        Assert.Contains("Remove-NtlikePayloadFiles -Paths @('Scripts\\PostSetup.ps1')", body);
        Assert.Contains("if ($script:NtlikeAborted) {", body);
        Assert.Contains("Invoke-NtlikeStep -Name 'Redémarrage' -ContinueOnError $true -Always -ScriptBlock { Invoke-NtlikeRestart }", body);
    }

    [Fact]
    public void DeletePayloadDisabled_KeepsTheFiles()
    {
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.DeletePayloadWhenDone = false;
            p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z.exe"));
        }));

        var preview = PostSetupPlanner.Preview(context);

        Assert.DoesNotContain("'Suppression de la charge utile'", preview.FileContent("PostSetup.ps1"));
        Assert.Contains("$script:NtlikeDeletePayload = $false", preview.FileContent("PostSetup.ps1"));
    }

    [Fact]
    public void HookCode_IsVerbatimHereStringWhenPossible()
    {
        var context = Context(NewPreset());
        context.Contributions.SetupCompleteHooks.Add(Hook("Texte", "$a = 'l''été'\nWrite-NtlikeLog -Message \"$a $env:COMPUTERNAME\"\n\n"));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        Assert.Contains("-ScriptText @'\r\n$a = 'l''été'\r\nWrite-NtlikeLog -Message \"$a $env:COMPUTERNAME\"\r\n'@\r\n", body);
    }

    [Theory]
    [InlineData("$x = @'\ntexte\n'@\nWrite-Output $x")]
    [InlineData("$x = @'\ntexte\n   '@")]
    [InlineData("$x = @'\ntexte\n\u2019@")]
    public void HookCode_ThatWouldCloseTheHereString_IsBase64Encoded(string code)
    {
        var context = Context(NewPreset());
        context.Contributions.SetupCompleteHooks.Add(Hook("Imbriqué", code));

        var body = Body(PostSetupPlanner.Preview(context).FileContent("PostSetup.ps1"));

        const string prefix = "-ScriptText ([System.Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('";
        var start = IndexOf(body, prefix) + prefix.Length;
        var base64 = body[start..body.IndexOf('\'', start)];
        Assert.Equal(code.Replace("\n", "\r\n", StringComparison.Ordinal), Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
    }

    [Fact]
    public void PostSetupScript_DefinesTheHookContract()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Software.Add(Exe("7-Zip")))).FileContent("PostSetup.ps1");

        Assert.StartsWith("#Requires -Version 4.0\r\n# " + "Fichier généré par NTLike.", script, StringComparison.Ordinal);
        Assert.Contains(PayloadConventions.RootVariable + " = " + PayloadConventions.RootPowerShellExpression + "\r\n", script);
        Assert.Contains(PayloadConventions.LogDirectoryVariable + " = [Environment]::ExpandEnvironmentVariables('%SystemRoot%\\Logs\\NTLike')", script);
        foreach (var function in new[] { PayloadConventions.LogFunction, PayloadConventions.WaitNetworkFunction, PayloadConventions.InvokeProcessFunction, PayloadConventions.RequestRebootFunction })
        {
            Assert.Contains("function " + function + " {", script);
        }

        Assert.Contains("$ErrorActionPreference = 'Stop'", script);
        Assert.Contains("$script:NtlikeContext = 'System'", script);
        Assert.Contains("$script:NtlikeDeferredMaxAttempts = 12", script);
        Assert.True(IndexOf(script, "# ----- Bibliothèque NTLike -----") < IndexOf(script, "# ----- Exécution -----"));
    }

    [Fact]
    public void UserFirstLogonScript_UsesTheUserContext()
    {
        var context = Context(NewPreset());
        context.Contributions.UserFirstLogonHooks.Add(Hook("Associations", "Write-NtlikeLog -Message 'x'"));

        var script = PostSetupPlanner.Preview(context).FileContent("UserFirstLogon.ps1");

        Assert.Contains("$NtlikeLogDir = (Join-Path $env:LOCALAPPDATA 'NTLike')", script);
        Assert.Contains("$script:NtlikeContext = 'User'", script);
        Assert.Contains("$script:NtlikeRunMarker = [Environment]::ExpandEnvironmentVariables('%LOCALAPPDATA%\\NTLike\\UserFirstLogon-20261201-100000.done')", script);
        Assert.Contains("$mutex = Enter-NtlikeMutex -Name ('NTLike-UserFirstLogon-' + $env:USERNAME)", script);
        Assert.Contains("function Write-NtlikeLog {", script);
        Assert.DoesNotContain("Attente du réseau", Body(script));
    }

    [Fact]
    public void FirstLogonScript_UsesMarkerMutexAndElevationCheck()
    {
        var preset = NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip", PostSetupPhase.FirstLogon)));

        var body = Body(Preview(preset).FileContent("FirstLogon.ps1"));

        Assert.Contains("$mutex = Enter-NtlikeMutex -Name 'NTLike-FirstLogon'", body);
        Assert.Contains("if (Test-Path -LiteralPath $script:NtlikeRunMarker -PathType Leaf) {", body);
        Assert.Contains("if (-not (Test-NtlikeElevated)) {", body);
        Assert.Contains("Wait-NtlikeNetwork -TimeoutSeconds 120 -HostName @('cdn.winget.microsoft.com')", body);
        Assert.Contains("Complete-NtlikeFirstLogon -RetryMessage ", body);
        Assert.Contains("Exit-NtlikeMutex -Mutex $mutex", body);
        Assert.Contains("$script:NtlikeRunMarker = [Environment]::ExpandEnvironmentVariables('%ProgramData%\\NTLike\\State\\FirstLogon.done')", Preview(preset).FileContent("FirstLogon.ps1"));
    }

    [Fact]
    public void Library_UsesTheMachineScopeWingetInvocation()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip")))).FileContent("PostSetup.ps1");

        Assert.Contains("install --id {0} --exact --source winget{1} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity", script);
        Assert.Contains("$scope = ' --scope machine'", script);
        Assert.Contains("Microsoft.DesktopAppInstaller_*_{0}__8wekyb3d8bbwe", script);
        Assert.Contains("/l*v \"{0}\"", script);
        Assert.Contains("PackageId = '7zip.7zip'", script);
    }

    /// <summary>Sans écriture sur le disque avant le renommage, une coupure de courant laisse un fichier vide et toute la phase recommence.</summary>
    [Fact]
    public void Progress_IsOnTheDiskBeforeItReplacesThePreviousOne()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip")))).FileContent("PostSetup.ps1");
        var start = script.IndexOf("function Save-NtlikeProgress", StringComparison.Ordinal);
        var body = script[start..script.IndexOf("\nfunction ", start, StringComparison.Ordinal)];

        var flush = body.IndexOf("$stream.Flush($true)", StringComparison.Ordinal);
        Assert.InRange(flush, 1, body.IndexOf("Move-Item -LiteralPath $temporary -Destination $path -Force", StringComparison.Ordinal));
        Assert.DoesNotContain("WriteAllText", body);
    }

    [Fact]
    public void NetworkWait_ListsTheHostsOfNetworkSoftware()
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.NetworkTimeoutSeconds = 90;
            p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip"));
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Git", Kind = SoftwareKind.Chocolatey, PackageId = "git" });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Téléchargé", Kind = SoftwareKind.Msi, Source = "https://Download.Example.org/app.msi" });
            p.PostSetup.Software.Add(Exe("Local", @"D:\Installers\local.exe"));
        });

        var preview = Preview(preset);

        Assert.Contains(
            "Invoke-NtlikeStep -Name 'Attente du réseau' -ContinueOnError $true -Repeat -ScriptBlock { $script:NtlikeNetworkAvailable = Wait-NtlikeNetwork -TimeoutSeconds 90 -HostName @('cdn.winget.microsoft.com', 'community.chocolatey.org', 'download.example.org') }",
            preview.FileContent("PostSetup.ps1"));
        var deferred = preview.FileContent("Deferred.ps1");
        Assert.Contains("$script:NtlikeDeferredOrder = @('01-paquet', '02-git', '03-telecharge')", deferred);
        Assert.DoesNotContain("$script:NtlikeSoftware['04-local']", deferred);
        Assert.Contains("Wait-NtlikeNetwork -TimeoutSeconds 90 -HostName", deferred);
    }

    [Fact]
    public void NetworkWait_IsSkippedWhenNotNeededOrDisabled()
    {
        var local = NewPreset(p => p.PostSetup.Software.Add(Exe("Local", @"D:\Installers\local.exe")));
        var disabled = NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip"));
        });
        var earlyHookOnly = Context(NewPreset());
        earlyHookOnly.Contributions.SetupCompleteHooks.Add(Hook("Début", "Write-Output 1", PostSetupHookStage.Early));
        var lateHook = Context(NewPreset());
        lateHook.Contributions.SetupCompleteHooks.Add(Hook("Fin", "Write-Output 1"));

        Assert.DoesNotContain("'Attente du réseau'", Body(Preview(local).FileContent("PostSetup.ps1")));
        Assert.DoesNotContain("'Attente du réseau'", Body(Preview(disabled).FileContent("PostSetup.ps1")));
        Assert.DoesNotContain("'Attente du réseau'", Body(PostSetupPlanner.Preview(earlyHookOnly).FileContent("PostSetup.ps1")));
        Assert.Contains("Wait-NtlikeNetwork -TimeoutSeconds 300 }", Body(PostSetupPlanner.Preview(lateHook).FileContent("PostSetup.ps1")));
    }

    [Fact]
    public void DeferredScript_RetriesUntilTheLastAttemptAndKeepsTheTaskForCleanup()
    {
        var body = Body(Preview(NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip")))).FileContent("Deferred.ps1"));

        Assert.Contains("$mutex = Enter-NtlikeMutex -Name 'NTLike-Deferred'", body);
        Assert.Contains("$script:NtlikeDeferredLastAttempt = ($script:NtlikeDeferredState.Attempts -ge $script:NtlikeDeferredMaxAttempts)", body);
        Assert.Contains("if ($script:NtlikeDeferredState.Cleanup -eq 'Pending') {", body);
        Assert.Contains("if (Remove-NtlikeAnswerFiles) { $script:NtlikeDeferredState.Cleanup = 'Done' }", body);
        Assert.Contains("Unregister-NtlikeDeferredTask", body);
        Assert.True(IndexOf(body, "Tâche planifiée conservée") < IndexOf(body, "Unregister-NtlikeDeferredTask"));
    }

    [Theory]
    [InlineData("PostSetup.ps1")]
    [InlineData("Deferred.ps1")]
    [InlineData("FirstLogon.ps1")]
    public void SystemScripts_ConfigureTheFirstLogonMarkerAndTheCleanupGracePeriod(string fileName)
    {
        var preset = NewPreset(p =>
        {
            p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip"));
            p.PostSetup.Software.Add(Winget("Session", "Git.Git", PostSetupPhase.FirstLogon));
        });

        var script = Preview(preset).FileContent(fileName);
        var configuration = script[..IndexOf(script, "# ----- Bibliothèque NTLike -----")];

        Assert.Contains("$script:NtlikeFirstLogonMarker = [Environment]::ExpandEnvironmentVariables('%ProgramData%\\NTLike\\State\\FirstLogon.done')\r\n", configuration);
        Assert.Contains($"$script:NtlikeFirstLogonGraceHours = {PostSetupPlanner.AnswerFileCleanupGraceHours}\r\n", configuration);
        Assert.Equal(PostSetupPaths.FirstLogonMarkerOnTarget, @"%ProgramData%\NTLike\State\FirstLogon.done");
        Assert.DoesNotContain("$script:NtlikeFirstLogonGraceHours =", script[IndexOf(script, "# ----- Bibliothèque NTLike -----")..]);
    }

    [Fact]
    public void Library_FeatureDetectsWingetModuleSwitchesAndChecksPinnedVersions()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip")))).FileContent("PostSetup.ps1");

        Assert.Contains("$command = Get-Command -Name 'Install-WinGetPackage' -ErrorAction Stop", script);
        Assert.Contains("foreach ($name in @('AcceptPackageAgreements', 'AcceptSourceAgreements')) {", script);
        Assert.Contains("if ($command.Parameters.ContainsKey($name)) { $parameters[$name] = $true }", script);
        Assert.Contains("-VersionPinned:([bool]$Item.Version)", script);
        Assert.DoesNotContain("Install-WinGetPackage -AcceptPackageAgreements", script);
    }

    [Fact]
    public void PresetAndItemNames_AreEscapedInLiterals()
    {
        var preset = NewPreset(p =>
        {
            p.Name = "L'atelier ‘test’ ’";
            p.PostSetup.Software.Add(Winget("Outil d'O’Brien", "Outil.Test"));
        });

        var script = Preview(preset).FileContent("PostSetup.ps1");

        Assert.Contains("$script:NtlikePresetName = 'L''atelier ‘‘test’’ ’’'", script);
        Assert.Contains("Name = 'Outil d''O’’Brien'", script);
        Assert.Contains("# Preset : L'atelier ‘test’ ’ ; génération 20261201-100000 (UTC).", script);
    }

    [Fact]
    public void GeneratedFiles_UseCrlfLineEndingsWithoutInlineBom()
    {
        var context = Context(PostSetupPlannerTests.FullPreset());
        PostSetupPlannerTests.AddHooks(context);

        var files = PostSetupPlanner.Preview(context, includeSensitiveContent: true).Files;

        Assert.All(files.Where(f => f.FileName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)), f =>
        {
            Assert.Equal(TextFileEncoding.Utf8Bom, f.Encoding);
            Assert.DoesNotContain('\uFEFF', f.Content);
            for (var i = 0; i < f.Content.Length; i++)
            {
                if (f.Content[i] == '\n')
                {
                    Assert.True(i > 0 && f.Content[i - 1] == '\r', $"{f.FileName} : LF sans CR à la position {i}.");
                }
            }
        });
        Assert.All(files.Where(f => f.FileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)), f => ScriptChecks.AssertBatchFile(f.Content));
    }

    [Fact]
    public void SecretHookFile_StatesItIsSensitive()
    {
        var context = Context(NewPreset());
        context.Contributions.SetupCompleteHooks.Add(Hook("Jonction", "Join-Test -Password '" + Secret + "'", secret: true));

        var file = Assert.Single(PostSetupPlanner.Preview(context, includeSensitiveContent: true).Files, f => f.Sensitive);

        Assert.Equal(@"Windows\Setup\NTLike\Scripts\Secrets\Hook-01-jonction.ps1", file.PathInImage);
        Assert.Contains("# Extrait sensible : exécuté puis supprimé par PostSetup.ps1", file.Content);
        Assert.EndsWith("Join-Test -Password '" + Secret + "'\r\n", file.Content, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("complet")]
    [InlineData("premiere-session")]
    [InlineData("utilisateur")]
    [InlineData("redemarrage-seul")]
    public void GeneratedScripts_ArePowerShell51(string combination)
    {
        var context = combination switch
        {
            "complet" => Complete(),
            "premiere-session" => Context(NewPreset(p =>
            {
                p.Unattend.Enabled = true;
                p.Unattend.EmbedInImage = true;
                p.PostSetup.WingetUseClientModule = true;
                p.PostSetup.Software.Add(Winget("Paquet", "Microsoft.PowerShell", PostSetupPhase.FirstLogon));
                p.PostSetup.Software.Add(new SoftwareItem { Name = "MSI", Kind = SoftwareKind.Msi, Source = @"D:\Installers\app.msi", Phase = PostSetupPhase.FirstLogon });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "Write-Output 'session'", Phase = PostSetupPhase.FirstLogon, ContainsSecret = true });
            })),
            "utilisateur" => User(),
            _ => Restart(),
        };

        var files = PostSetupPlanner.Preview(context, includeSensitiveContent: true).Files;

        var scripts = files.Where(f => f.FileName.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(scripts);
        var combined = new StringBuilder();
        foreach (var file in scripts)
        {
            combined.Append("# ===== ").Append(file.FileName).Append(" =====\r\n").Append(file.Content).Append("\r\n");
        }

        ScriptChecks.AssertPowerShell51(combined.ToString());
        Assert.All(files.Where(f => f.FileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)), f => ScriptChecks.AssertBatchFile(f.Content));

        static PlanContext Complete()
        {
            var context = Context(NewPreset(p =>
            {
                p.Name = "Démo « Atelier » l’été";
                p.PostSetup.RebootWhenDone = true;
                p.PostSetup.LogDirectory = @"D:\Journaux\NTLike";
                p.PostSetup.Software.Add(Exe("7-Zip", @"D:\Installers\7z.exe"));
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Pack", Kind = SoftwareKind.Exe, Source = @"D:\Installers\Pack\setup.exe", CopyWholeFolder = true, Arguments = "/quiet", ContinueOnError = false });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Téléchargé", Kind = SoftwareKind.Msi, Source = "https://download.example.org/app.msi", Sha256 = new string('A', 64), Arguments = "ALLUSERS=1" });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Appx", Kind = SoftwareKind.Msix, Source = @"D:\Apps\app.msixbundle" });
                p.PostSetup.Software.Add(Winget("Git", "Git.Git"));
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Choco", Kind = SoftwareKind.Chocolatey, PackageId = "vlc", Version = "3.0.21" });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Script", Kind = SoftwareKind.PowerShell, Source = @"D:\Scripts\outil.ps1", Arguments = "-Mode 'auto'" });
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Commande", Kind = SoftwareKind.Command, Arguments = "echo \"ok\" & ver" });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Réglages", Content = "Write-Output 'réglages'", Arguments = "-Force" });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Batch", Kind = ScriptKind.Cmd, Content = "echo été" });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Clé", Content = "Write-Output '" + Secret + "'", ContainsSecret = true, TimeoutMinutes = 0 });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Copié", Path = @"D:\Scripts\copie.ps1" });
            }));
            context.Contributions.RebootRequired = true;
            context.Contributions.SetupCompleteHooks.Add(Hook("Nom", "Rename-Computer -NewName 'PC-01' -Force", PostSetupHookStage.Early));
            context.Contributions.SetupCompleteHooks.Add(Hook("Jonction", "Add-Computer -DomainName 'corp.example' -Credential $null\r\nRequest-NtlikeReboot -Reason 'jonction'", PostSetupHookStage.AfterSoftware, secret: true, continueOnError: false));
            context.Contributions.SetupCompleteHooks.Add(Hook("Imbriqué", "$x = @'\r\nligne\r\n'@\r\nWrite-NtlikeLog -Message $x"));
            return context;
        }

        static PlanContext User()
        {
            var context = Context(NewPreset(p =>
            {
                p.PostSetup.CleanupAnswerFiles = false;
                p.PostSetup.Software.Add(Winget("Paquet", "7zip.7zip", PostSetupPhase.EveryUserFirstLogon));
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Profil", Content = "Write-Output 'profil'", Phase = PostSetupPhase.EveryUserFirstLogon });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Batch", Kind = ScriptKind.Cmd, Content = "echo ok", Phase = PostSetupPhase.EveryUserFirstLogon });
            }));
            context.Contributions.UserFirstLogonHooks.Add(Hook("Associations", "Write-NtlikeLog -Message 'associations'", PostSetupHookStage.Early));
            context.Contributions.UserFirstLogonHooks.Add(Hook("Lecteur", "Write-Output 'lecteur'", secret: true));
            return context;
        }

        static PlanContext Restart()
        {
            var context = Context(NewPreset(p => p.PostSetup.CleanupAnswerFiles = false));
            context.Contributions.RebootRequired = true;
            return context;
        }
    }
}
