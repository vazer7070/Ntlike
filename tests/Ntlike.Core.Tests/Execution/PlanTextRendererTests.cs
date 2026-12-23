using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Execution;

public sealed class PlanTextRendererTests
{
    private const string ExpectedWithCommands = """
        Plan : Aperçu
        Preset : (aucun)
        Créé le : 2026-12-01 10:00:00 +00:00
        Espace de travail : C:\NTLike
        Étapes : 4 (dont 1 longue)

        Problèmes de planification : 1 erreur, 1 avertissement, 1 information — le plan ne peut pas être exécuté en l'état.
          [Erreur] NTL-E : Erreur bloquante sur deux lignes (a.b)
          [Avertissement] NTL-W : token=********
          [Info] NTL-I : Info

        1. Monter l'image [mount]
           Phase : Montage — cible : install.wim #6 — opération longue
           >> Ouvre la portée « image »
              Retour arrière si le plan s'arrête avant sa fermeture :
              - Exécuter dism.exe
                > dism.exe /Unmount-Image /MountDir:"C:\M" /Discard
                (codes de succès : 0, 3010)
           - Monter
             > dism.exe /Mount-Image /ImageFile:"C:\install.wim" /Index:6 /MountDir:"C:\M"
             (1 nouvelle tentative (pause 10 s) ; délai maximal : 600 s)

        2. Réglages [settings]
           Phase : Registre
           - Appliquer 3 opérations de registre
             HKLM\NTLIKE_SOFTWARE\Test\A = 1 (DWord)
             HKLM\NTLIKE_SOFTWARE\Winlogon\DefaultPassword = ******** (String)
             HKLM\NTLIKE_SOFTWARE\Test\B = x (DWord) — INVALIDE : donnée DWORD invalide : entier décimal (de -2147483648 à 4294967295) ou hexadécimal 0x… attendu
             (sans vérification)
           - Écrire C:\M\unattend.xml (UTF-8, contenu sensible)
             (contenu sensible masqué : 27 caractères)
           - Exécuter un script PowerShell (2 lignes)
             > powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File <script temporaire>
             (délai maximal : 30 s)
             | Write-Output 'a'
             | $p = ConvertTo-SecureString '********' -AsPlainText -Force
           - Exécuter outil.exe
             > C:\Outils\outil.exe /password:******** /x
             (échec toléré ; dossier : C:\Temp)
           - Attention multiligne
           Toujours exécuté (finally) :
           - Supprimer C:\Temp\x
             (récursif ; prise de possession (takeown, icacls) ; erreur si absent)

        3. Composants [components]
           Phase : Suppression de composants
           - Supprimer les capacités correspondant à : Browser.*
             Image : C:\M
             Motifs : Browser.*
             Résolution à l'exécution : une commande DISM par élément trouvé (un échec n'arrête pas les suivants).
           - Désactiver les fonctionnalités correspondant à : (aucun motif) (avec suppression de la charge utile)
             Image : C:\M
             Motifs : (aucun motif)
             Aucun motif : l'action sera ignorée (avertissement).
           - Copier D:\a vers C:\b
             (sans les sous-dossiers ; conserve les fichiers existants)
           - Créer le dossier C:\c
           Étape facultative : un échec n'arrête pas le plan.

        4. Démonter [unmount]
           Phase : Démontage
           (aucune action)
           << Ferme la portée « image »

        """;

    private const string ExpectedWithoutCommands = """
        1. Monter l'image [mount]
           Phase : Montage — cible : install.wim #6 — opération longue
           >> Ouvre la portée « image »
              Retour arrière si le plan s'arrête avant sa fermeture :
              - Exécuter dism.exe
           - Monter

        2. Réglages [settings]
           Phase : Registre
           - Appliquer 3 opérations de registre
           - Écrire C:\M\unattend.xml (UTF-8, contenu sensible)
           - Exécuter un script PowerShell (2 lignes)
           - Exécuter outil.exe
           - Attention multiligne
           Toujours exécuté (finally) :
           - Supprimer C:\Temp\x

        """;

    [Fact]
    public void Code_of_an_issue_is_not_taken_for_the_name_of_a_secret()
    {
        var plan = TestPlans.Plan(TestPlans.Step("a", TestPlans.Run("x")));
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, "NTL-SECRET-001", "Mot de passe du compte « U » : token=abc"));

        Assert.Contains("  [Erreur] NTL-SECRET-001 : Mot de passe du compte « U » : token=********", PlanTextRenderer.Render(plan), StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_the_numbered_steps_scopes_and_details()
    {
        var text = Normalize(PlanTextRenderer.Render(PreviewPlan()));

        Assert.Equal(ExpectedWithCommands, text);
    }

    [Fact]
    public void Without_commands_only_titles_are_listed()
    {
        var text = Normalize(PlanTextRenderer.Render(PreviewPlan(), includeCommands: false));

        Assert.Contains(ExpectedWithoutCommands, text);
        Assert.DoesNotContain("> ", text.Replace(">> ", string.Empty, StringComparison.Ordinal));
        Assert.DoesNotContain("| ", text);
        Assert.DoesNotContain("Motifs :", text);
    }

    [Fact]
    public void Uses_the_platform_line_endings()
    {
        var text = PlanTextRenderer.Render(PreviewPlan());

        Assert.Equal(text.Split('\n').Length, text.Split(Environment.NewLine).Length);
        Assert.EndsWith(Environment.NewLine, text);
    }

    [Fact]
    public void Secrets_and_sensitive_contents_never_appear()
    {
        var plan = ExportTestPlans.Rich();

        foreach (var includeCommands in new[] { true, false })
        {
            var text = PlanTextRenderer.Render(plan, includeCommands);

            Assert.DoesNotContain(ExportTestPlans.Secret, text);
            Assert.DoesNotContain("Secr3t", text);
        }

        Assert.DoesNotContain("Secr3t", Normalize(PlanTextRenderer.Render(PreviewPlan())));
    }

    [Fact]
    public void Plans_without_issues_or_steps_are_rendered()
    {
        var text = Normalize(PlanTextRenderer.Render(TestPlans.Plan()));

        Assert.Equal(
            """
            Plan : Plan de test
            Preset : Test
            Créé le : 2026-12-01 10:00:00 +00:00
            Espace de travail : C:\NTLike
            Étapes : 0

            Aucun problème de planification.

            """,
            text);
    }

    [Fact]
    public void Warnings_alone_do_not_block_the_plan()
    {
        var plan = TestPlans.Plan();
        plan.Issues.Add(new ValidationIssue(IssueSeverity.Warning, "NTL-W", "Attention"));

        var text = Normalize(PlanTextRenderer.Render(plan));

        Assert.Contains("Problèmes de planification : 1 avertissement.\n", text);
    }

    [Fact]
    public void Describes_single_actions_with_secrets_masked()
    {
        var process = new RunProcessAction(@"C:\Outils\outil.exe", "/password:Secr3t /x");
        var file = new WriteTextFileAction(@"C:\M\unattend.xml", "<Password>Secr3t</Password>") { Sensitive = true };
        var described = new MessageAction("Jeton -Token Secr3t") { Description = "Message avec token=Secr3t" };

        Assert.Equal("Exécuter outil.exe", PlanTextRenderer.DescribeAction(process));
        Assert.Equal(["> C:\\Outils\\outil.exe /password:******** /x"], PlanTextRenderer.DescribeActionDetails(process));
        Assert.Equal(@"Écrire C:\M\unattend.xml (UTF-8, contenu sensible)", PlanTextRenderer.DescribeAction(file));
        Assert.Equal(["(contenu sensible masqué : 27 caractères)"], PlanTextRenderer.DescribeActionDetails(file));
        Assert.Equal("Message avec token=********", PlanTextRenderer.DescribeAction(described));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.DescribeAction(null!));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.DescribeActionDetails(null!));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.Render(null!));
    }

    [Fact]
    public void Sensitive_copies_are_flagged()
    {
        var copy = new CopyAction(@"D:\Secrets\unattend.xml", @"C:\NTLike\Media\unattend.xml") { Sensitive = true };

        Assert.Equal(@"Copier D:\Secrets\unattend.xml vers C:\NTLike\Media\unattend.xml (contenu sensible)", PlanTextRenderer.DescribeAction(copy));
        Assert.Equal(["(récursif ; remplace les fichiers existants ; contenu sensible, jamais journalisé)"], PlanTextRenderer.DescribeActionDetails(copy));
        Assert.Equal(["(récursif ; remplace les fichiers existants)"], PlanTextRenderer.DescribeActionDetails(copy with { Sensitive = false }));
    }

    [Fact]
    public void Dism_output_of_a_script_does_not_change_its_preview()
    {
        var script = new PowerShellAction("& dism.exe /Add-Package\nexit $LASTEXITCODE") { TimeoutSeconds = 60 };

        Assert.Equal(PlanTextRenderer.DescribeAction(script), PlanTextRenderer.DescribeAction(script with { OutputKind = ProcessOutputKind.Dism }));
        Assert.Equal(PlanTextRenderer.DescribeActionDetails(script), PlanTextRenderer.DescribeActionDetails(script with { OutputKind = ProcessOutputKind.Dism }));
    }

    [Fact]
    public void Unhiding_packages_shows_the_key_and_an_invalid_mount()
    {
        var action = new UnhidePackagesAction(@"HKLM\NTLIKE_SOFTWARE");

        Assert.Equal(@"Rendre supprimables les paquets CBS de la ruche HKLM\NTLIKE_SOFTWARE", PlanTextRenderer.DescribeAction(action));
        Assert.Equal(
            [
                @"Clé : HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages",
                "Pour chaque paquet, énuméré à l'exécution : Visibility = 1 (DWord), sous-clé Owners supprimée.",
            ],
            PlanTextRenderer.DescribeActionDetails(action));
        Assert.StartsWith(
            @"INVALIDE : clé de montage « HKLM\SOFTWARE » refusée",
            Assert.Single(PlanTextRenderer.DescribeActionDetails(new UnhidePackagesAction(@"HKLM\SOFTWARE"))));
    }

    [Fact]
    public void Known_secret_values_are_masked_with_a_custom_masker()
    {
        const string secret = "Secr3t-Positionnel";
        var process = new RunProcessAction("net.exe", $@"use \\srv\deploy {secret}");
        var message = new MessageAction($"Connecté avec {secret}");
        var plan = TestPlans.Plan(TestPlans.Step("share", process, message));
        var masker = new SecretMasker([secret]);

        Assert.Contains(secret, PlanTextRenderer.Render(plan));
        var text = PlanTextRenderer.Render(plan, includeCommands: true, masker);
        Assert.DoesNotContain(secret, text);
        Assert.Contains(@"> net.exe use \\srv\deploy ********", text);
        Assert.Equal("Connecté avec ********", PlanTextRenderer.DescribeAction(message, masker));
        Assert.Equal([@"> net.exe use \\srv\deploy ********"], PlanTextRenderer.DescribeActionDetails(process, masker));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.Render(plan, true, null!));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.DescribeAction(message, null!));
        Assert.Throws<ArgumentNullException>(() => PlanTextRenderer.DescribeActionDetails(process, null!));
    }

    [Fact]
    public void Every_phase_and_severity_has_a_french_label()
    {
        var phases = Enum.GetValues<PlanPhase>();
        Assert.Equal(phases.Length, phases.Select(PlanTextRenderer.PhaseLabel).Distinct(StringComparer.Ordinal).Count());
        Assert.All(phases.Where(p => p != PlanPhase.Export), phase => Assert.NotEqual(phase.ToString(), PlanTextRenderer.PhaseLabel(phase)));
        Assert.Equal("Suppression de composants", PlanTextRenderer.PhaseLabel(PlanPhase.RemoveComponents));
        Assert.Equal("Erreur", PlanTextRenderer.SeverityLabel(IssueSeverity.Error));
        Assert.Equal("Avertissement", PlanTextRenderer.SeverityLabel(IssueSeverity.Warning));
        Assert.Equal("Info", PlanTextRenderer.SeverityLabel(IssueSeverity.Info));
    }

    internal static BuildPlan PreviewPlan() => new()
    {
        Title = "Aperçu",
        PresetName = string.Empty,
        CreatedAt = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero),
        Layout = TestPlans.Layout,
        Steps =
        [
            new PlanStep
            {
                Id = "mount",
                Title = "Monter l'image",
                Phase = PlanPhase.Mount,
                TargetLabel = "install.wim #6",
                IsLongRunning = true,
                OpensScope = new ScopeOpen("image", [new RunProcessAction("dism.exe", "/Unmount-Image /MountDir:\"C:\\M\" /Discard") { SuccessExitCodes = [0, 3010] }]),
                Actions =
                [
                    new RunProcessAction("dism.exe", "/Mount-Image /ImageFile:\"C:\\install.wim\" /Index:6 /MountDir:\"C:\\M\"")
                    {
                        Description = "Monter",
                        Retries = 1,
                        RetryDelaySeconds = 10,
                        TimeoutSeconds = 600,
                    },
                ],
            },
            new PlanStep
            {
                Id = "settings",
                Title = "Réglages",
                Phase = PlanPhase.Registry,
                Actions =
                [
                    new ApplyRegistryAction(
                    [
                        RegistryOperation.SetDword(@"HKLM\NTLIKE_SOFTWARE\Test", "A", 1),
                        RegistryOperation.SetString(@"HKLM\NTLIKE_SOFTWARE\Winlogon", "DefaultPassword", "Secr3t"),
                        new RegistryOperation { Key = @"HKLM\NTLIKE_SOFTWARE\Test", Name = "B", Data = "x" },
                    ]) { Verify = false },
                    new WriteTextFileAction(@"C:\M\unattend.xml", "<Password>Secr3t</Password>") { Sensitive = true },
                    new PowerShellAction("Write-Output 'a'\n$p = ConvertTo-SecureString 'Secr3t' -AsPlainText -Force") { TimeoutSeconds = 30 },
                    new RunProcessAction(@"C:\Outils\outil.exe", "/password:Secr3t /x") { AllowFailure = true, WorkingDirectory = @"C:\Temp" },
                    new MessageAction("Attention\nmultiligne") { Level = MessageLevel.Warning },
                ],
                Finally = [new DeletePathAction(@"C:\Temp\x") { TakeOwnership = true, IgnoreMissing = false }],
            },
            new PlanStep
            {
                Id = "components",
                Title = "Composants",
                Phase = PlanPhase.RemoveComponents,
                OnFailure = FailurePolicy.Continue,
                Actions =
                [
                    new RemoveCapabilitiesAction(@"C:\M", ["Browser.*", " "]),
                    new DisableFeaturesAction(@"C:\M", []) { RemovePayload = true },
                    new CopyAction(@"D:\a", @"C:\b") { Recurse = false, Overwrite = false },
                    new CreateDirectoryAction(@"C:\c"),
                ],
            },
            new PlanStep { Id = "unmount", Title = "Démonter", Phase = PlanPhase.Unmount, ClosesScope = new ScopeClose("image") },
        ],
        Issues =
        [
            new ValidationIssue(IssueSeverity.Info, "NTL-I", "Info"),
            new ValidationIssue(IssueSeverity.Error, "NTL-E", "Erreur bloquante\nsur deux lignes") { Path = "a.b" },
            new ValidationIssue(IssueSeverity.Warning, "NTL-W", "token=abc123"),
        ],
    };

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
