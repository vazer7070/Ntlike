using System.Text;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Execution;

public sealed class PowerShellScriptExporterTests
{
    private static readonly PowerShellScriptExporter Exporter = new();

    public static TheoryData<string> OptionSets => ["défaut", "sans commentaires", "secrets inclus", "sans administrateur"];

    [Theory]
    [MemberData(nameof(OptionSets))]
    public void Rich_plan_exports_valid_windows_powershell_51(string optionSet)
    {
        var script = Exporter.Export(ExportTestPlans.Rich(), Options(optionSet));

        ScriptChecks.AssertPowerShell51(script);
        AssertCrLfOnly(script);
    }

    [Fact]
    public void Small_and_degenerate_plans_export_valid_scripts()
    {
        var empty = TestPlans.Plan();
        var withErrors = TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x")));
        withErrors.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-TEST-001", "Preset invalide : « x » #> fin"));
        var tricky = TrickyPlan();

        foreach (var plan in new[] { empty, withErrors, tricky })
        {
            var script = Exporter.Export(plan);
            ScriptChecks.AssertPowerShell51(script);
            AssertCrLfOnly(script);
        }
    }

    [Fact]
    public void Export_is_deterministic()
    {
        var first = Exporter.Export(ExportTestPlans.Rich());
        var second = new PowerShellScriptExporter().Export(ExportTestPlans.Rich());

        Assert.Equal(first, second);
    }

    [Fact]
    public void Header_describes_the_plan_and_the_runtime_requirements()
    {
        var script = Exporter.Export(ExportTestPlans.Rich());
        var lines = Lines(script);

        Assert.Equal("<#", lines[0]);
        Assert.Contains("    Script NTLike : Windows 11 « allégé » de l'équipe", lines);
        Assert.Contains("    Preset : Démo", lines);
        Assert.Contains("    Plan créé le : 2026-12-01 10:00:00 +01:00", lines);
        Assert.Contains("    Espace de travail : C:\\NTLike", lines);
        Assert.Contains("    Étapes : 11", lines);
        Assert.Contains("    - [Avertissement] NTL-TEST-010 : Avertissement de démonstration (registry.tweaks[0])", lines);
        Assert.Contains("    - [Info] NTL-TEST-011 : Information # > piège", lines);
        Assert.Contains("#Requires -Version 5.1", lines);
        Assert.Contains("#Requires -RunAsAdministrator", lines);
        Assert.Contains("Set-StrictMode -Version Latest", lines);
        Assert.Contains("$ErrorActionPreference = 'Stop'", lines);
        Assert.Contains("    [string]$StartAtStep,", lines);
        Assert.Contains("    [switch]$ResumeInOpenScopes,", lines);
        Assert.Contains("    [switch]$ContinueOnError,", lines);
        Assert.Contains("    [string]$LogPath = 'C:\\NTLike\\Logs\\ntlike-script.log',", lines);
        Assert.Contains("    [string]$TempDirectory = 'C:\\NTLike\\Temp\\Scripts',", lines);
        Assert.Equal("exit $script:NtlExitCode", lines[^1]);
        Assert.DoesNotContain("    [switch]$AllowPlanErrors", lines);
        Assert.Contains("    Initialize-NtlRun", lines);
    }

    [Fact]
    public void Administrator_requirement_and_comments_are_optional()
    {
        var script = Exporter.Export(ExportTestPlans.Rich(), new ScriptExportOptions { RequireAdministrator = false, IncludeComments = false });
        var lines = Lines(script);

        Assert.DoesNotContain("#Requires -RunAsAdministrator", lines);
        Assert.Contains("#Requires -Version 5.1", lines);
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("# Étape 1/11", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith("# Monter l'image", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("Problèmes de planification", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.TrimStart().StartsWith("Invoke-NtlStep -Number 1 -Id 'prepare'", StringComparison.Ordinal));
    }

    [Fact]
    public void Stale_hives_are_cleared_at_the_start_and_before_each_load()
    {
        var lines = Lines(Exporter.Export(ExportTestPlans.Rich())).Select(l => l.Trim()).ToArray();

        var start = Array.IndexOf(lines, "Initialize-NtlRun");
        Assert.Equal("if (-not $script:NtlRefused) {", lines[start + 1]);
        Assert.Equal("Clear-NtlInterruptedHives", lines[start + 2]);
        Assert.Contains("$script:NtlMountDirectory = 'C:\\NTLike\\Mount'", lines);
        var mounts = Assert.Single(lines, l => l.StartsWith("$script:NtlHiveMounts = @('HKLM\\NTLIKE_SOFTWARE', ", StringComparison.Ordinal));
        Assert.All(OfflineHives.AllMountedRoots, root => Assert.Contains($"'{root}'", mounts));

        var loads = Enumerable.Range(0, lines.Length)
            .Where(i => lines[i].StartsWith("Invoke-NtlProcess ", StringComparison.Ordinal) && lines[i].Contains("-Arguments 'load ", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(loads);
        Assert.All(loads, i => Assert.StartsWith("Clear-NtlStaleHive -MountKey 'HKLM\\NTLIKE_", lines[i - 1]));
        Assert.Equal(loads.Count, lines.Count(l => l.StartsWith("Clear-NtlStaleHive -MountKey ", StringComparison.Ordinal)));

        // Plan sans image montée ni ruche : rien à chercher.
        var plain = Lines(Exporter.Export(TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x"))))).Select(l => l.Trim()).ToArray();
        Assert.DoesNotContain("Clear-NtlInterruptedHives", plain);

        // Ruche chargée hors des noms de NTLike : aucun déchargement.
        var foreign = Lines(Exporter.Export(TestPlans.Plan(TestPlans.Step("a", new RunProcessAction("reg.exe", "load HKLM\\AUTRE \"C:\\x\"")))));
        Assert.DoesNotContain(foreign, l => l.Trim().StartsWith("Clear-NtlStaleHive -MountKey ", StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_with_errors_is_refused_unless_explicitly_allowed()
    {
        var plan = TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x")));
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-TEST-001", "Preset invalide"));

        var lines = Lines(Exporter.Export(plan));

        Assert.Contains("    [switch]$AllowPlanErrors", lines);
        Assert.Contains("    Initialize-NtlRun -AllowPlanErrors:$AllowPlanErrors", lines);
        Assert.Contains("$script:NtlPlanErrors = @('[Erreur] NTL-TEST-001 : Preset invalide')", lines);
    }

    [Fact]
    public void Code_of_an_issue_is_not_taken_for_the_name_of_a_secret()
    {
        var plan = TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x")));
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-SECRET-001", "Mot de passe du compte « U » : token=abc"));

        var script = Exporter.Export(plan);

        Assert.Contains("$script:NtlPlanErrors = @('[Erreur] NTL-SECRET-001 : Mot de passe du compte « U » : token=********')", Lines(script));
        Assert.Contains("- [Erreur] NTL-SECRET-001 : Mot de passe", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Sensitive_contents_are_absent_from_the_script_by_default()
    {
        var plan = ExportTestPlans.Rich();
        var script = Exporter.Export(plan);
        var lines = Lines(script);
        var compact = script.Replace("\r\n", string.Empty, StringComparison.Ordinal);

        Assert.DoesNotContain(ExportTestPlans.Secret, script);
        foreach (var file in AllActions(plan).OfType<WriteTextFileAction>().Where(f => f.Sensitive))
        {
            foreach (var encoding in Enum.GetValues<TextFileEncoding>().Where(e => e != TextFileEncoding.Ascii))
            {
                Assert.DoesNotContain(Convert.ToBase64String(TextFileEncodings.GetBytes(file.Content, encoding)), compact);
            }
        }

        Assert.Contains("    [System.Security.SecureString]$Sensitive1,", lines);
        Assert.Contains("    [System.Security.SecureString]$Sensitive2", lines);
        Assert.Contains("            Write-NtlSensitiveFile -Path 'C:\\NTLike\\Media\\autounattend.xml' -Name 'Sensitive1' -Encoding Utf8", lines);
        Assert.Contains("            Write-NtlSensitiveFile -Path 'C:\\NTLike\\Media\\$OEM$\\autounattend.xml' -Name 'Sensitive2' -Encoding Utf8 -NoOverwrite", lines);
        Assert.Contains(
            "    @{ Name = 'Sensitive1'; Step = 7; Always = $false; Path = 'C:\\NTLike\\Media\\autounattend.xml'; FileName = 'autounattend.xml'; Value = $Sensitive1 }",
            lines);
    }

    [Fact]
    public void Sensitive_contents_are_embedded_only_on_request()
    {
        var script = Exporter.Export(ExportTestPlans.Rich(), new ScriptExportOptions { IncludeSensitiveContent = true });
        var lines = Lines(script);

        Assert.DoesNotContain(ExportTestPlans.Secret, script);
        Assert.DoesNotContain(lines, l => l.Contains("SecureString]$Sensitive", StringComparison.Ordinal));
        Assert.Contains("$script:NtlSensitiveItems = @()", lines);
        var head = "            Write-NtlBase64File -Path 'C:\\NTLike\\Media\\autounattend.xml' -Sensitive -Base64 @'";
        var bytes = Convert.FromBase64String(string.Concat(HereString(lines, head)));
        Assert.Equal($"<Password><Value>{ExportTestPlans.Secret}</Value></Password>", Encoding.UTF8.GetString(bytes));
        Assert.Contains("            Write-NtlBase64File -Path 'C:\\NTLike\\Media\\$OEM$\\autounattend.xml' -NoOverwrite -Sensitive -Base64 @'", lines);
    }

    [Fact]
    public void Comments_and_messages_never_reveal_secrets()
    {
        foreach (var options in new[] { new ScriptExportOptions(), new ScriptExportOptions { IncludeSensitiveContent = true } })
        {
            var lines = Lines(Exporter.Export(ExportTestPlans.Rich(), options));
            var comments = lines.Where(l => l.TrimStart().StartsWith('#')).ToList();

            Assert.NotEmpty(comments);
            Assert.DoesNotContain(comments, l => l.Contains("Secr3t", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("-Display '\"C:\\Program Files\\Outil NTLike\\outil.exe\" /password:******** /x'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Clear_text_secrets_are_flagged_in_the_help_and_next_to_the_registry_import()
    {
        const string winlogon = @"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
        var plan = TestPlans.Plan(TestPlans.Step(
            "autologon",
            new ApplyRegistryAction(
            [
                RegistryOperation.SetString(winlogon, "DefaultUserName", "admin"),
                RegistryOperation.SetString(winlogon, "DefaultPassword", "Secr3t-Reg"),
                RegistryOperation.DeleteValue(@"HKLM\NTLIKE_SOFTWARE\Policies\Test", "OldPassword"),
            ])));

        var script = Exporter.Export(plan);
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains("    Attention : ce script contient des données sensibles non chiffrées (en clair ou en Base64) ;", lines);
        var listed = lines.Where(l => l.StartsWith("    - ", StringComparison.Ordinal)).ToList();
        Assert.Equal([@"    - valeur de registre HKLM\NTLIKE_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\DefaultPassword"], listed);
        Assert.Contains(@"            # Attention : donnée sensible en clair dans ce script (HKLM\NTLIKE_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\DefaultPassword).", lines);
        Assert.Contains("\"DefaultPassword\"=\"Secr3t-Reg\"", lines);
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith('#') && l.Contains("Secr3t-Reg", StringComparison.Ordinal));
    }

    [Fact]
    public void Help_lists_secret_command_lines_and_embedded_sensitive_files()
    {
        var plain = Lines(Exporter.Export(TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("/x")))));
        var byDefault = Lines(Exporter.Export(ExportTestPlans.Rich()));
        var embedded = Lines(Exporter.Export(ExportTestPlans.Rich(), new ScriptExportOptions { IncludeSensitiveContent = true }));

        Assert.DoesNotContain(plain, l => l.Contains("données sensibles non chiffrées", StringComparison.Ordinal));
        Assert.Contains("    - ligne de commande de outil.exe (étape cleanup)", byDefault);
        Assert.DoesNotContain(byDefault, l => l.StartsWith("    - contenu du fichier", StringComparison.Ordinal));
        Assert.Contains(@"    - contenu du fichier C:\NTLike\Media\autounattend.xml", embedded);
        Assert.Contains(@"    - contenu du fichier C:\NTLike\Media\$OEM$\autounattend.xml", embedded);
        Assert.Contains("    - ligne de commande de outil.exe (étape cleanup)", embedded);
    }

    [Fact]
    public void Sensitive_copies_are_flagged_in_the_help_and_the_body()
    {
        var plan = TestPlans.Plan(
            new PlanStep
            {
                Id = "unattend",
                Title = "Copier le fichier de réponses",
                Actions =
                [
                    new CopyAction(@"D:\Secrets\unattend.xml", @"C:\NTLike\Media\unattend.xml") { Sensitive = true },
                    new CopyAction(@"D:\Sources\readme.txt", @"C:\NTLike\Media\readme.txt"),
                ],
            });

        var script = Exporter.Export(plan);
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains("    Contenus sensibles copiés par ce script (absents du script, mais lisibles dans la source et dans la", lines);
        Assert.Equal(
            [@"    - D:\Secrets\unattend.xml vers C:\NTLike\Media\unattend.xml (étape unattend)"],
            lines.Where(l => l.StartsWith("    - ", StringComparison.Ordinal)));
        Assert.Contains("            # Contenu sensible : copié depuis la source, absent de ce script et jamais journalisé.", lines);
        Assert.Contains("            Copy-NtlItem -Source 'D:\\Secrets\\unattend.xml' -Destination 'C:\\NTLike\\Media\\unattend.xml' -Recurse $true -Overwrite $true -Sensitive", lines);
        Assert.Contains("            Copy-NtlItem -Source 'D:\\Sources\\readme.txt' -Destination 'C:\\NTLike\\Media\\readme.txt' -Recurse $true -Overwrite $true", lines);
        Assert.DoesNotContain("données sensibles non chiffrées", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Known_secret_values_are_masked_everywhere_but_in_the_transmitted_arguments()
    {
        const string secret = "Secr3t-Positionnel";
        var plan = TestPlans.Plan(
            new PlanStep
            {
                Id = "share",
                Title = $"Connexion au partage ({secret})",
                Actions =
                [
                    new RunProcessAction("net.exe", $@"use \\srv\deploy {secret} /user:DOM\svc"),
                    new MessageAction($"Connecté avec {secret}"),
                    new WriteTextFileAction(@"C:\NTLike\Temp\notes.txt", $"compte svc : {secret}"),
                ],
            });

        var unaware = Exporter.Export(plan);
        var script = Exporter.Export(plan, new ScriptExportOptions { SensitiveValues = [secret] });
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.DoesNotContain(Lines(unaware), l => l.StartsWith("    - ", StringComparison.Ordinal));
        Assert.Contains("    - ligne de commande de net.exe (étape share)", lines);
        Assert.Contains(@"    - contenu du fichier C:\NTLike\Temp\notes.txt (non marqué sensible)", lines);
        Assert.Contains(lines, l => l.Contains($@"-Arguments 'use \\srv\deploy {secret} /user:DOM\svc' -Display 'net.exe use \\srv\deploy ******** /user:DOM\svc'", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.TrimStart().StartsWith("Invoke-NtlStep -Number 1 -Id 'share' -Title 'Connexion au partage (********)'", StringComparison.Ordinal));
        Assert.Contains("            Write-NtlLog -Message 'Connecté avec ********'", lines);
        Assert.DoesNotContain(lines, l => l.TrimStart().StartsWith('#') && l.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(lines.TakeWhile(l => l != "#>"), l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public void Sensitive_parameters_follow_the_plan_order_and_have_unique_file_names()
    {
        var plan = ExportTestPlans.Rich();
        var rollbackSecret = new WriteTextFileAction(@"C:\NTLike\Media\autounattend.xml", "secret de retour arrière") { Sensitive = true };
        plan.Steps.Insert(0, TestPlans.Open("restore", "media", [TestPlans.Run("x")], rollbackSecret));

        var parameters = PowerShellScriptExporter.GetSensitiveParameters(plan);

        Assert.Collection(
            parameters,
            p => Assert.Equal(new SensitiveContentParameter("Sensitive1", "restore", 1, @"C:\NTLike\Media\autounattend.xml", "autounattend.xml", true), p),
            p => Assert.Equal(new SensitiveContentParameter("Sensitive2", "media:unattend", 8, @"C:\NTLike\Media\autounattend.xml", "Sensitive2-autounattend.xml", false), p),
            p => Assert.Equal(new SensitiveContentParameter("Sensitive3", "media:unattend", 8, @"C:\NTLike\Media\$OEM$\autounattend.xml", "Sensitive3-autounattend.xml", false), p));
        Assert.Contains(
            "    @{ Name = 'Sensitive1'; Step = 1; Always = $true; Path = 'C:\\NTLike\\Media\\autounattend.xml'; FileName = 'autounattend.xml'; Value = $Sensitive1 }",
            Lines(Exporter.Export(plan)));
        Assert.Empty(PowerShellScriptExporter.GetSensitiveParameters(TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x")))));
    }

    [Fact]
    public void Sensitive_contents_can_be_written_to_a_content_directory()
    {
        using var directory = new TempDirectory();
        var target = directory.Combine("secrets", "sous-dossier");

        var written = PowerShellScriptExporter.WriteSensitiveContentFiles(ExportTestPlans.Rich(), target);

        Assert.Equal([Path.Combine(target, "autounattend.xml"), Path.Combine(target, "Sensitive2-autounattend.xml")], written);
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes($"<Password><Value>{ExportTestPlans.Secret}</Value></Password>")],
            File.ReadAllBytes(written[0]));
        Assert.Equal($"<AdministratorPassword>{ExportTestPlans.Secret}</AdministratorPassword>\r\n", File.ReadAllText(written[1]));

        var none = directory.Combine("aucun");
        Assert.Empty(PowerShellScriptExporter.WriteSensitiveContentFiles(TestPlans.Plan(), none));
        Assert.False(Directory.Exists(none));
    }

    [Fact]
    public void Processes_keep_their_exact_arguments_and_options()
    {
        var plan = ExportTestPlans.Rich();
        var lines = Lines(Exporter.Export(plan));
        var mount = (RunProcessAction)plan.Steps[1].Actions[0];

        Assert.Contains(
            $"            Invoke-NtlProcess -FileName {PowerShellCode.Literal(mount.FileName)} -Arguments {PowerShellCode.Literal(mount.Arguments)} "
            + $"-Description 'Monter l''image' -SuccessExitCodes {PowerShellCode.IntArray(mount.SuccessExitCodes)} -Retries 2 -RetryDelaySeconds 5 -TimeoutSeconds 3600 -OutputKind Dism",
            lines);
        Assert.Contains(
            "            Invoke-NtlProcess -FileName 'C:\\Program Files\\Outil NTLike\\outil.exe' -Arguments '/password:Secr3t /x' -Display '\"C:\\Program Files\\Outil NTLike\\outil.exe\" /password:******** /x' -Description 'Exécuter outil.exe' -SuccessExitCodes @(0, 1) -WorkingDirectory 'C:\\NTLike\\Temp'",
            lines);
        Assert.Contains("                Invoke-NtlProcess -FileName 'reg.exe' -Arguments 'unload HKLM\\NTLIKE_SOFTWARE' -Description 'Exécuter reg.exe' -AllowFailure", lines);
        Assert.Contains("            Remove-NtlPath -Path 'C:\\NTLike\\Temp' -Recurse $true -IgnoreMissing $true -TakeOwnership", lines);
        Assert.Contains("            Copy-NtlItem -Source 'D:\\Sources\\readme.txt' -Destination 'C:\\NTLike\\Output\\readme.txt' -Recurse $false -Overwrite $false", lines);
        Assert.Contains("            Add-NtlWarning -Message 'Le support contient des fichiers inattendus'", lines);
    }

    [Fact]
    public void Steps_carry_their_scopes_rollbacks_and_finally_blocks()
    {
        var lines = Lines(Exporter.Export(ExportTestPlans.Rich()));

        Assert.Contains(
            "        Invoke-NtlStep -Number 2 -Id 'install#1:mount' -Title 'Monter install.wim #1' -Target 'install.wim #1 — Windows 11 Pro' -OpensScope 'install#1' -Rollback @(",
            lines);
        Assert.Contains("        ) -Body {", lines);
        Assert.Contains("        } -Finally @(", lines);
        Assert.Contains("        Invoke-NtlStep -Number 9 -Id 'install#1:unmount' -Title 'Démonter et enregistrer' -ClosesScope 'install#1' -Body {", lines);
        Assert.Contains("        Invoke-NtlStep -Number 10 -Id 'cleanup' -Title 'Nettoyage facultatif' -OnFailure Continue -Body {", lines);
        Assert.Contains(
            "    @{ Number = 2; Id = 'install#1:mount'; Title = 'Monter install.wim #1'; Opens = 'install#1'; Closes = '' }",
            lines);
    }

    [Fact]
    public void Text_files_use_here_strings_when_exact_and_base64_otherwise()
    {
        var plan = ExportTestPlans.Rich();
        var lines = Lines(Exporter.Export(plan));
        var prepare = plan.Steps[0].Actions.OfType<WriteTextFileAction>().ToDictionary(f => f.Path);

        Assert.Equal(
            ["Première ligne", "Deuxième ligne : « guillemets »", string.Empty],
            HereString(lines, "            Write-NtlTextFile -Path 'C:\\NTLike\\Media\\notes.txt' -Encoding Utf8 -NewLine LF -Text @'"));
        Assert.Equal(
            ["@echo off", "exit /b 0", string.Empty],
            HereString(lines, "            Write-NtlTextFile -Path 'C:\\NTLike\\Media\\$OEM$\\$$\\Setup\\Scripts\\SetupComplete.cmd' -Encoding Ascii -NewLine CRLF -Text @'"));
        foreach (var (path, head) in new[]
                 {
                     (@"C:\NTLike\Media\mixte.txt", "            Write-NtlBase64File -Path 'C:\\NTLike\\Media\\mixte.txt' -NoOverwrite -Base64 @'"),
                     (@"C:\NTLike\Media\terminateur.txt", "            Write-NtlBase64File -Path 'C:\\NTLike\\Media\\terminateur.txt' -Base64 @'"),
                 })
        {
            var file = prepare[path];
            Assert.Equal(TextFileEncodings.GetBytes(file.Content, file.Encoding), Convert.FromBase64String(string.Concat(HereString(lines, head))));
        }

        Assert.Contains(
            "            throw 'Le contenu destiné à « C:\\NTLike\\Media\\invalide.cmd » contient le caractère non ASCII « é » (index 5) : l''encodage ASCII est impossible.'",
            lines);
    }

    [Fact]
    public void PowerShell_actions_are_embedded_verbatim()
    {
        var plan = ExportTestPlans.Rich();
        var lines = Lines(Exporter.Export(plan));
        var scripts = plan.Steps.Single(s => s.Id == "install#1:post").Actions.Cast<PowerShellAction>().ToList();

        Assert.Equal(
            ["$ErrorActionPreference = 'Stop'", "Write-Output \"Bonjour l'équipe\"", "exit 0"],
            HereString(lines, "            Invoke-NtlPowerShellScript -StepId 'install#1:post' -Description 'Exécuter un script PowerShell (3 lignes)' -TimeoutSeconds 600 -Text @'"));
        var encoded = HereString(lines, "            Invoke-NtlPowerShellScript -StepId 'install#1:post' -Description 'Script avec ici-chaîne' -AllowFailure -Base64 @'");
        Assert.Equal(scripts[1].Script, Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(encoded))));

        var styles = Lines(Exporter.Export(TestPlans.Plan(TestPlans.Step(
            "styles",
            new PowerShellAction("& dism.exe /?") { Description = "DISM", TimeoutSeconds = 5, AllowFailure = true, OutputKind = ProcessOutputKind.Dism },
            new PowerShellAction("Write-Output 'LF'\nexit 0") { Description = "LF" },
            new PowerShellAction("Write-Output 'mixte'\r\nexit 0\n") { Description = "Mixte" }))));
        Assert.Equal(
            ["& dism.exe /?"],
            HereString(styles, "            Invoke-NtlPowerShellScript -StepId 'styles' -Description 'DISM' -TimeoutSeconds 5 -OutputKind Dism -AllowFailure -Text @'"));
        Assert.Equal(
            ["Write-Output 'LF'", "exit 0"],
            HereString(styles, "            Invoke-NtlPowerShellScript -StepId 'styles' -Description 'LF' -NewLine LF -Text @'"));
        var mixed = HereString(styles, "            Invoke-NtlPowerShellScript -StepId 'styles' -Description 'Mixte' -Base64 @'");
        Assert.Equal("Write-Output 'mixte'\r\nexit 0\n", Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(mixed))));
    }

    [Fact]
    public void Registry_operations_are_imported_with_control_set_resolution_and_key_guards()
    {
        var plan = TestPlans.Plan(TestPlans.Step(
            "registry",
            new ApplyRegistryAction(
            [
                RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Policies\Test", "A", 1),
                new RegistryOperation { Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", Name = "Start", Data = "4", OnlyIfKeyExists = true },
                new RegistryOperation { Kind = RegistryOperationKind.DeleteValue, Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", Name = "Delayed", OnlyIfKeyExists = true },
                new RegistryOperation { Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\dmwappushservice", Name = "Start", Data = "4", OnlyIfKeyExists = true },
                RegistryOperation.SetString(@"HKLM\NTLIKE_SOFTWARE\Policies\Test", "B", "après"),
            ])));

        var script = Exporter.Export(plan);
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains("            $controlSets = @{ '{ControlSet}' = (Get-NtlControlSet -SelectKey 'HKLM\\NTLIKE_SYSTEM\\Select') }", lines);
        Assert.Equal(
            ["Windows Registry Editor Version 5.00", string.Empty, "[HKEY_LOCAL_MACHINE\\NTLIKE_SOFTWARE\\Policies\\Test]", "\"A\"=dword:00000001", string.Empty, string.Empty],
            HereString(lines, "            Import-NtlRegistry -Description 'Appliquer 5 opérations de registre' -ControlSets $controlSets -Content @'"));
        Assert.Equal(
            [
                "Windows Registry Editor Version 5.00", string.Empty, "[HKEY_LOCAL_MACHINE\\NTLIKE_SYSTEM\\{ControlSet}\\Services\\DiagTrack]",
                "\"Start\"=dword:00000004", "\"Delayed\"=-", string.Empty, string.Empty,
            ],
            HereString(lines, "            if (Test-NtlRegistryKey -Key 'HKLM\\NTLIKE_SYSTEM\\{ControlSet}\\Services\\DiagTrack' -ControlSets $controlSets) {", skip: 1));
        Assert.Contains("            if (Test-NtlRegistryKey -Key 'HKLM\\NTLIKE_SYSTEM\\{ControlSet}\\Services\\dmwappushservice' -ControlSets $controlSets) {", lines);
        Assert.Contains("                Import-NtlRegistry -Description 'Appliquer 5 opérations de registre (si la clé existe)' -ControlSets $controlSets -Content @'", lines);
        Assert.Contains("\"B\"=\"après\"", lines);
        var order = new[] { "\"A\"=dword:00000001", "\"Start\"=dword:00000004", "\"Delayed\"=-", "\"B\"=\"après\"" }.Select(l => lines.IndexOf(l)).ToList();
        Assert.Equal(order.Order(), order);
        Assert.Contains(lines, l => l.Contains("UCPD", StringComparison.Ordinal));
    }

    [Fact]
    public void Forward_slashes_of_key_names_are_kept_and_the_registry_provider_is_not_used()
    {
        const string key = @"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml";
        var script = Exporter.Export(TestPlans.Plan(TestPlans.Step(
            "registry",
            new ApplyRegistryAction([new RegistryOperation { Key = key, Name = "Extension", Type = RegistryValueType.String, Data = ".xml", OnlyIfKeyExists = true }]))));
        var lines = Lines(script);

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains($"            if (Test-NtlRegistryKey -Key '{key}') {{", lines);
        Assert.Contains(@"[HKEY_LOCAL_MACHINE\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml]", lines);
        // Le fournisseur Registry:: de PowerShell remplacerait « / » par « \ » : les clés sont testées par l'API .NET.
        Assert.DoesNotContain(lines, l => l.Contains("Test-Path", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("OpenSubKey($rest)", StringComparison.Ordinal));
    }

    [Fact]
    public void Several_system_hives_get_distinct_control_set_tokens()
    {
        var lines = Lines(Exporter.Export(ExportTestPlans.Rich()));

        Assert.Contains(
            "            $controlSets = @{ '{ControlSet#1}' = (Get-NtlControlSet -SelectKey 'HKLM\\NTLIKE_PE_SYSTEM\\Select'); '{ControlSet#2}' = (Get-NtlControlSet -SelectKey 'HKLM\\NTLIKE_SYSTEM\\Select') }",
            lines);
        Assert.Contains("[HKEY_LOCAL_MACHINE\\NTLIKE_PE_SYSTEM\\{ControlSet#1}\\Control\\Test]", lines);
        Assert.Contains("[HKEY_LOCAL_MACHINE\\NTLIKE_SYSTEM\\{ControlSet#2}\\Control\\Test]", lines);
    }

    [Fact]
    public void Unhiding_packages_runs_the_standalone_script_with_a_timeout()
    {
        const string head = "    Invoke-NtlPowerShellScript -StepId 'cbs' -Description 'Démasquer les paquets' -TimeoutSeconds 1800 -Base64 @'";
        var script = Exporter.Export(TestPlans.Plan(TestPlans.Step("cbs", new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE") { Description = "Démasquer les paquets" })));
        var lines = Lines(script).ToList();

        ScriptChecks.AssertPowerShell51(script);
        var start = lines.IndexOf("        " + head);
        Assert.True(start > 0, "Appel attendu absent.");
        var base64 = string.Concat(lines.Skip(start + 1).TakeWhile(l => l != "'@"));
        Assert.Equal(
            RegistryPlanner.BuildUnhidePackagesScript(@"NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages"),
            Encoding.UTF8.GetString(Convert.FromBase64String(base64)));

        var refused = Exporter.Export(TestPlans.Plan(TestPlans.Step("cbs", new UnhidePackagesAction(@"HKLM\SOFTWARE"))));
        ScriptChecks.AssertPowerShell51(refused);
        Assert.Contains(Lines(refused), l => l.Contains("throw 'Rendre supprimables les paquets CBS de la ruche HKLM\\SOFTWARE : clé de montage « HKLM\\SOFTWARE » refusée", StringComparison.Ordinal));
        Assert.DoesNotContain(Lines(refused), l => l.TrimStart().StartsWith("Invoke-NtlPowerShellScript ", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_registry_operation_fails_the_whole_action()
    {
        var lines = Lines(Exporter.Export(ExportTestPlans.Rich()));

        Assert.Contains(
            "            throw 'Appliquer 9 opérations de registre : opération de registre n° 9 invalide (HKLM\\NTLIKE_SOFTWARE\\Invalide\\Mauvais = pas un nombre (DWord)) : donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu.'",
            lines);
        Assert.DoesNotContain(lines, l => l.Contains("Import-NtlRegistry -Description 'Appliquer 9 opérations", StringComparison.Ordinal));
        Assert.DoesNotContain("AllowTelemetry", string.Join("\n", lines));
    }

    [Fact]
    public void Dynamic_dism_actions_are_resolved_when_the_script_runs()
    {
        var lines = Lines(Exporter.Export(ExportTestPlans.Rich()));
        var calls = lines.Where(l => l.TrimStart().StartsWith("Invoke-NtlDismPatternRemoval", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();

        Assert.Equal(6, calls.Count);
        Assert.StartsWith(
            "Invoke-NtlDismPatternRemoval -Kind Appx -Label 'applications provisionnées' -Image 'C:\\NTLike\\Mount\\Install' -Patterns @('Microsoft.Bing*', '*Xbox*', 'Nom[1]') "
            + "-ListArguments '/Image:\"C:\\NTLike\\Mount\\Install\" /Get-ProvisionedAppxPackages /English /LogPath:\"C:\\NTLike\\Logs\\dism.log\"' "
            + "-RemoveTemplate '/Image:\"C:\\NTLike\\Mount\\Install\" /Remove-ProvisionedAppxPackage /PackageName:\"__NTLIKE_ITEM__\" /English /LogPath:\"C:\\NTLike\\Logs\\dism.log\" /ScratchDir:\"C:\\NTLike\\Scratch\"'",
            calls[0]);
        Assert.Contains("-ListArguments '/Image:\"C:\\NTLike\\Mount\\Install\" /Get-Capabilities /English /Format:List /LogPath:\"C:\\NTLike\\Logs\\dism.log\"'", calls[1]);
        Assert.Contains("/Disable-Feature /FeatureName:\"__NTLIKE_ITEM__\" /Remove /English", calls[2]);
        Assert.EndsWith("-IncludeDisabled -ContinueOnItemError", calls[2]);
        Assert.DoesNotContain("-ContinueOnItemError", calls[3]);
        Assert.Contains("/Remove-Driver /Driver:\"__NTLIKE_ITEM__\"", calls[4]);
        Assert.Contains("-Patterns @()", calls[5]);
        Assert.DoesNotContain("-Unlisted", string.Join('\n', calls));
    }

    [Theory]
    [InlineData("*RemoteDesktop*", true)]
    [InlineData("TelnetClient", false)]
    public void Feature_dism_never_lists_is_read_only_when_a_pattern_names_it(string pattern, bool isRead)
    {
        var script = Exporter.Export(TestPlans.Plan(TestPlans.Step("features", new DisableFeaturesAction(@"C:\NTLike\Mount\Install", [pattern, "!*Gateway*"]))));

        ScriptChecks.AssertPowerShell51(script);
        Assert.Equal(
            isRead,
            script.Contains("-Unlisted @('/Image:\"C:\\NTLike\\Mount\\Install\" /Get-FeatureInfo /FeatureName:\"Microsoft-RemoteDesktopConnection\" /English /LogPath:\"C:\\NTLike\\Logs\\dism.log\"')", StringComparison.Ordinal));
    }

    [Fact]
    public void Configured_tools_are_used_by_the_script()
    {
        var tools = new TestTools { DismPath = @"D:\ADK\dism.exe", RegPath = @"C:\Windows\System32\reg.exe", PowerShellPath = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe" };

        var lines = Lines(Exporter.Export(ExportTestPlans.Rich(), new ScriptExportOptions { Tools = tools }));

        Assert.Contains("$script:NtlDism = 'D:\\ADK\\dism.exe'", lines);
        Assert.Contains("$script:NtlReg = 'C:\\Windows\\System32\\reg.exe'", lines);
        Assert.Contains("$script:NtlPowerShell = 'C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe'", lines);
    }

    [Fact]
    public void ExportToFile_writes_utf8_with_bom_and_creates_the_folder()
    {
        using var directory = new TempDirectory();
        var path = directory.Combine("sous", "dossier", "plan" + PowerShellScriptExporter.FileExtension);
        var plan = ExportTestPlans.Rich();

        Exporter.ExportToFile(plan, path);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(Exporter.Export(plan), Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public void Prelude_template_is_embedded()
    {
        var prelude = Ntlike.Core.Catalog.EmbeddedTemplates.ReadText(PowerShellScriptExporter.PreludeTemplate);

        Assert.Contains("function Invoke-NtlStep", prelude, StringComparison.Ordinal);
        Assert.Contains("function Invoke-NtlRollback", prelude, StringComparison.Ordinal);
    }

    [Fact]
    public void Literals_round_trip_tricky_values_through_powershell()
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        using var directory = new TempDirectory();
        var script = new StringBuilder();
        script.Append("$values = ").Append(PowerShellCode.StringArray(ExportTestPlans.TrickyValues)).Append("\r\n");
        script.Append("$single = ").Append(PowerShellCode.Literal(ExportTestPlans.TrickyValues[3])).Append("\r\n");
        script.Append("foreach ($value in @($values) + @($single)) { 'v:' + [System.Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes($value)) }\r\n");
        script.Append("if ('' -ceq ").Append(PowerShellCode.Literal(null)).Append(") { 'vide' }\r\n");

        var run = ScriptRuntime.Run(script.ToString(), directory, []);

        Assert.True(run.ExitCode == 0, run.ToString());
        var output = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        Assert.Equal("vide", output[^1]);
        var decoded = output.SkipLast(1).Select(l => Encoding.UTF8.GetString(Convert.FromBase64String(l["v:".Length..]))).ToList();
        Assert.Equal([.. ExportTestPlans.TrickyValues, ExportTestPlans.TrickyValues[3]], decoded);
    }

    /// <summary>Plan dont les chemins, titres, messages et arguments utilisent les valeurs délicates.</summary>
    internal static BuildPlan TrickyPlan()
    {
        var steps = ExportTestPlans.TrickyValues.Select((value, i) => new PlanStep
        {
            Id = "étape " + i + " " + value,
            Title = value,
            TargetLabel = value,
            OpensScope = i % 3 == 0 ? new ScopeOpen("portée " + value, [new MessageAction(value)]) : null,
            Actions =
            [
                new RunProcessAction(@"C:\Outils\" + value + ".exe", Ntlike.Core.Utilities.CommandLine.QuoteAlways(value)) { Description = value },
                new MessageAction(value) { Level = MessageLevel.Warning },
                new CopyAction(@"C:\Source\" + value, @"C:\Cible\" + value),
                new DeletePathAction(@"C:\Cible\" + value),
                new WriteTextFileAction(@"C:\Fichiers\" + i + ".txt", value),
                new PowerShellAction("Write-Output " + PowerShellCode.Literal(value)) { Description = value },
                new RemoveCapabilitiesAction(@"C:\Montage\" + value, [value]),
                new ApplyRegistryAction([RegistryOperation.SetString(@"HKLM\NTLIKE_SOFTWARE\" + value, value, value)]),
            ],
        }).ToList();
        return new BuildPlan
        {
            Title = string.Join(" | ", ExportTestPlans.TrickyValues),
            PresetName = ExportTestPlans.TrickyValues[^3],
            CreatedAt = TestContexts.FixedTime,
            Layout = TestPlans.Layout,
            Steps = steps,
        };
    }

    private static ScriptExportOptions Options(string optionSet) => optionSet switch
    {
        "sans commentaires" => new ScriptExportOptions { IncludeComments = false },
        "secrets inclus" => new ScriptExportOptions { IncludeSensitiveContent = true },
        "sans administrateur" => new ScriptExportOptions { RequireAdministrator = false },
        _ => new ScriptExportOptions(),
    };

    private static IEnumerable<PlanAction> AllActions(BuildPlan plan) =>
        plan.Steps.SelectMany(s => s.Actions.Concat(s.Finally).Concat(s.OpensScope?.Rollback ?? []));

    private static List<string> Lines(string script)
    {
        var lines = script.Split("\r\n").ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    /// <summary>Lignes de l'ici-chaîne ouverte par la ligne <paramref name="head"/> (après <paramref name="skip"/> lignes).</summary>
    private static List<string> HereString(List<string> lines, string head, int skip = 0)
    {
        var start = lines.IndexOf(head);
        Assert.True(start >= 0, "Ligne introuvable : " + head);
        start += skip;
        Assert.EndsWith("@'", lines[start]);
        var end = lines.FindIndex(start + 1, l => l == "'@");
        return lines.GetRange(start + 1, end - start - 1);
    }

    private static void AssertCrLfOnly(string script)
    {
        for (var i = 0; i < script.Length; i++)
        {
            if (script[i] == '\n')
            {
                Assert.True(i > 0 && script[i - 1] == '\r', $"LF sans CR à la position {i}.");
            }
            else if (script[i] == '\r')
            {
                Assert.True(i + 1 < script.Length && script[i + 1] == '\n', $"CR isolé à la position {i}.");
            }
        }
    }
}
