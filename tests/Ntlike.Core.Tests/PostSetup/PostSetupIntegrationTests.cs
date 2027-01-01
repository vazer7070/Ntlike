using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Deployment;
using Ntlike.Core.Domain;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Post-installation dans un plan complet : extraits des modules Registre, Domaine et Déploiement, logiciels et commandes de
/// première ouverture de session réunis par <see cref="PlanBuilder"/>.
/// </summary>
public partial class PostSetupIntegrationTests
{
    private const string JoinPassword = "J0in-Pa55-Ntlike-7419";

    private const string EnrollmentToken = "enroll-Ntlike-7419-ZX";

    private const string EmbeddedAnswerFile = Mount + @"\Windows\Panther\unattend.xml";

    private const string MediaAnswerFile = @"C:\NTLike\Media\autounattend.xml";

    private static readonly XNamespace Unattend = "urn:schemas-microsoft-com:unattend";

    /// <summary>Jonction après l'installation, agent FOG, logiciels, réglages avec partie en ligne et commandes du preset.</summary>
    private static Preset Combined(Action<Preset>? configure = null) => NewPreset(p =>
    {
        p.Registry.Tweaks.AddRange(["remote.enable-rdp", "system.disable-hibernation"]);

        p.Unattend.Enabled = true;
        p.Unattend.EmbedInImage = true;
        p.Unattend.WriteToMedia = true;
        p.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        p.Unattend.ComputerName = "PC-{SERIAL}";
        p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 5000, CommandLine = "cmd.exe /c echo commande tardive" });
        p.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 1, CommandLine = "cmd.exe /c echo première commande" });

        p.Domain.Mode = DomainJoinMode.PostSetup;
        p.Domain.Domain = "corp.contoso.local";
        p.Domain.Username = "svc-join";
        p.Domain.Password = SecretValue.FromPlain(JoinPassword);
        p.Domain.LocalAdministrators.Add(@"CORP\Techniciens");

        p.PostSetup.Software.Add(Exe("Outil local"));
        p.PostSetup.Software.Add(Winget("7-Zip", "7zip.7zip"));
        p.PostSetup.Software.Add(Exe("Outil de session", @"D:\Installers\session.exe", PostSetupPhase.FirstLogon));
        p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script maison", Content = "Write-Output 'ok'" });

        var fog = p.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.example.test/fog";
        fog.ClientMsiPath = @"D:\Sources\FOG\fog-agent-1.0.0-x64.msi";
        fog.CaFingerprint = new string('a', 64);
        fog.AgentEnrollmentToken = SecretValue.FromPlain(EnrollmentToken);
        configure?.Invoke(p);
    });

    private static BuildRequest TwoEditions()
    {
        var education = TestContexts.Windows11Pro(1);
        education.Name = "Windows 11 Éducation";
        education.EditionId = "Education";
        var request = TestContexts.IsoRequest(1, 2);
        request.KnownImages = [education, TestContexts.Windows11Pro(2)];
        return request;
    }

    [Fact]
    public void Hooks_RunInTheDocumentedOrderInEveryEdition()
    {
        var plan = new PlanBuilder().Build(Combined(), TwoEditions());

        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        Assert.False(plan.HasErrors, string.Join("; ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.ToString())));
        var scripts = plan.Steps.ActionsOf<WriteTextFileAction>().Where(a => a.Path == Scripts + @"\PostSetup.ps1").ToList();
        Assert.Equal(2, scripts.Count);
        foreach (var script in scripts)
        {
            Assert.Equal(
                [
                    "SetupComplete.cmd d'origine",
                    "Extrait (début) : Nom de l'ordinateur",
                    "Extrait (début) : Réglage remote.enable-rdp (partie en ligne)",
                    "Extrait (début) : Réglage system.disable-hibernation (partie en ligne)",
                    "Attente du réseau",
                    "Logiciel 01 : Outil local",
                    "Logiciel 02 : 7-Zip",
                    "Script 01 : Script maison",
                    "Extrait (fin) : Jonction au domaine",
                    "Extrait (fin) : Client FOG (agent FOG)",
                    "Suppression des copies du fichier de réponses",
                    "Suppression de la charge utile",
                    "Redémarrage",
                ],
                StepNames(script.Content));
        }
    }

    [Fact]
    public void FogClientBeforeSoftware_StillWaitsForTheNetwork()
    {
        var plan = new PlanBuilder().Build(Combined(p => p.Deployment.Fog.DelayClientUntilSetupComplete = false), TestContexts.IsoRequest(6));

        var names = StepNames(plan.Steps.WrittenFile(Scripts + @"\PostSetup.ps1").Content).ToList();

        var fog = names.IndexOf("Extrait (avant les logiciels) : Client FOG (agent FOG)");
        Assert.True(names.IndexOf("Attente du réseau") is >= 0 and var wait && wait < fog, string.Join("\n", names));
        Assert.True(fog < names.IndexOf("Logiciel 01 : Outil local"));
    }

    [Fact]
    public void Secrets_AppearOnlyInSensitiveFilesOfTheProtectedFolder()
    {
        var plan = new PlanBuilder().Build(Combined(), TwoEditions());

        foreach (var secret in new[] { JoinPassword, EnrollmentToken })
        {
            // Une copie par édition, chacune dans le dossier des secrets.
            Assert.DoesNotContain(plan.AllActions, a => Contains(a, secret));
            var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(secret));
            var holders = plan.AllActions.Where(a => Contains(a, encoded)).ToList();
            Assert.Equal(2, holders.Count);
            Assert.All(holders, a =>
            {
                var file = Assert.IsType<WriteTextFileAction>(a);
                Assert.True(file.Sensitive);
                Assert.StartsWith(Scripts + @"\Secrets\Hook-", file.Path, StringComparison.Ordinal);
            });

            Assert.DoesNotContain(plan.Steps, s => s.Title.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(plan.Issues, i => i.ToString().Contains(secret, StringComparison.Ordinal));
        }

        // Les scripts qui contiennent les secrets sont désignés par leur fichier et supprimés dès leur exécution.
        var script = plan.Steps.ActionsOf<WriteTextFileAction>().First(a => a.Path == Scripts + @"\PostSetup.ps1").Content;
        foreach (var name in new[] { "Extrait (fin) : Jonction au domaine", "Extrait (fin) : Client FOG (agent FOG)" })
        {
            var line = Assert.Single(script.Split("\r\n"), l => l.Contains("Invoke-NtlikeStep -Name '" + name + "'", StringComparison.Ordinal));
            Assert.Contains(" -Sensitive -RemoveScriptFile -ScriptFile (Join-Path $NtlikeRoot 'Scripts\\Secrets\\Hook-", line, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Les commandes de première session du preset sont dans l'image, pas dans ses fichiers de réponses : un redémarrage de la phase système pendant
    /// cette session ne les fait plus perdre.
    /// </summary>
    [Fact]
    public void FirstLogon_TheScriptRunsTheCommandsOfThePresetAndBothAnswerFilesRunTheScript()
    {
        var plan = new PlanBuilder().Build(Combined(), TestContexts.IsoRequest(6));

        foreach (var path in new[] { EmbeddedAnswerFile, MediaAnswerFile })
        {
            Assert.Equal([PostSetupPlanner.FirstLogonCommandLine], FirstLogonCommands(plan.Steps.WrittenFile(path).Content));
        }

        Assert.Equal("cmd.exe /c echo première commande\r\ncmd.exe /c echo commande tardive\r\n", plan.Steps.WrittenFile(Scripts + @"\FirstLogonCommands.txt").Content);
        Assert.Equal(
            ["Attente de la fin de l'installation", "Commande 01", "Commande 02"],
            StepNames(plan.Steps.WrittenFile(Scripts + @"\FirstLogon.ps1").Content).Take(3));
        Assert.DoesNotContain(plan.Issues, i => i.Code == PostSetupIssueCodes.FirstLogonCommandsCut);

        // FirstLogon.ps1 est dans l'image ; la valeur RunOnce le lance aussi.
        Assert.Contains("Logiciel 03 : Outil de session", StepNames(plan.Steps.WrittenFile(Scripts + @"\FirstLogon.ps1").Content));
        Assert.Single(
            plan.Steps.ActionsOf<ApplyRegistryAction>().SelectMany(a => a.Operations),
            o => string.Equals(o.Name, PostSetupPaths.RunOnceValueName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Chaque édition reçoit les mêmes commandes ; le fichier de réponses du support, commun à toutes, ne les contient pas.</summary>
    [Fact]
    public void FirstLogon_EveryEditionRunsTheCommandsOfThePreset()
    {
        var plan = new PlanBuilder().Build(Combined(), TwoEditions());

        var files = plan.Steps.ActionsOf<WriteTextFileAction>().ToList();
        Assert.Equal(2, files.Count(f => f.Path == Scripts + @"\FirstLogonCommands.txt"));
        var answers = files.Where(f => f.Path is EmbeddedAnswerFile or MediaAnswerFile).ToList();
        Assert.Equal(3, answers.Count);
        Assert.All(answers, f => Assert.Equal([PostSetupPlanner.FirstLogonCommandLine], FirstLogonCommands(f.Content)));
    }

    /// <summary>Le fichier de réponses demandé à part, sans l'image construite, garde les commandes : rien d'autre ne les lancerait.</summary>
    [Fact]
    public void FirstLogon_AStandaloneAnswerFileKeepsTheCommandsOfThePreset()
    {
        var request = TestContexts.IsoRequest(6);
        request.StandaloneAnswerFiles = true;
        var plan = new PlanBuilder().Build(Combined(), request);

        foreach (var path in new[] { EmbeddedAnswerFile, MediaAnswerFile })
        {
            Assert.Equal(
                ["cmd.exe /c echo première commande", "cmd.exe /c echo commande tardive", PostSetupPlanner.FirstLogonCommandLine],
                FirstLogonCommands(plan.Steps.WrittenFile(path).Content));
        }

        Assert.DoesNotContain(plan.Steps.ActionsOf<WriteTextFileAction>(), f => f.Path.EndsWith("FirstLogonCommands.txt", StringComparison.Ordinal));
        Assert.Contains(plan.Issues, i => i.Code == PostSetupIssueCodes.FirstLogonCommandsCut);
    }

    /// <summary>Une commande vide ou invalide est signalée une fois, comme avant, même si le fichier de réponses n'en contient plus aucune.</summary>
    [Fact]
    public void FirstLogon_InvalidCommandsAreStillReported()
    {
        var plan = new PlanBuilder().Build(
            Combined(p => p.Unattend.FirstLogonCommands.AddRange([new UnattendCommand { Order = 2, CommandLine = " " }, new UnattendCommand { Order = 3, CommandLine = "cmd.exe /c\u0001" }])),
            TestContexts.IsoRequest(6));

        Assert.Single(plan.PlanningIssues, i => i.Code == UnattendIssueCodes.CommandEmpty);
        Assert.Single(plan.PlanningIssues, i => i.Code == UnattendIssueCodes.CommandInvalid);
        Assert.Equal("cmd.exe /c echo première commande\r\ncmd.exe /c echo commande tardive\r\n", plan.Steps.WrittenFile(Scripts + @"\FirstLogonCommands.txt").Content);
    }

    public static TheoryData<DomainJoinMode, FogClientKind, bool> Contributors()
    {
        var data = new TheoryData<DomainJoinMode, FogClientKind, bool>();
        foreach (var mode in Enum.GetValues<DomainJoinMode>())
        {
            foreach (var kind in Enum.GetValues<FogClientKind>())
            {
                data.Add(mode, kind, false);
                data.Add(mode, kind, true);
            }
        }

        return data;
    }

    /// <summary>
    /// Contrat des extraits, pour tous les réglages du catalogue et chaque mode de jonction : un secret impose
    /// <see cref="PostSetupHook.ContainsSecret"/> ; un extrait qui utilise le réseau s'exécute après son attente.
    /// </summary>
    [Theory]
    [MemberData(nameof(Contributors))]
    public void EveryContributedHook_FollowsTheContract(DomainJoinMode mode, FogClientKind client, bool delayed)
    {
        var context = TestContexts.Create(Combined(p =>
        {
            p.Registry.Tweaks = TweakCatalog.Default.Entries.Where(t => t.HasOnlinePart || t.UserClasses).Select(t => t.Id).ToList();
            p.Domain.Mode = mode;
            p.Domain.Workgroup = "ATELIER";
            p.Domain.OfflineBlobFile = @"D:\Secrets\poste.odj";
            p.Domain.BlobMethod = OfflineBlobMethod.RequestOdj;
            p.Unattend.Enabled = mode != DomainJoinMode.Workgroup;
            p.Deployment.Fog.ClientKind = client;
            p.Deployment.Fog.ClientMsiPath = null;
            p.Deployment.Fog.ClientDownloadUrl = "https://fog.example.test/fog/client/download.php?newclient";
            p.Deployment.Fog.ClientMsiSha256 = new string('b', 64);
            p.Deployment.Fog.DelayClientUntilSetupComplete = delayed;
        }));

        _ = RegistryPlanner.ApplyRegistry(context).ToList();
        _ = DomainPlanner.ApplyOffline(context).ToList();
        _ = DeploymentPlanner.ApplyToImage(context).ToList();

        var hooks = context.Contributions.SetupCompleteHooks.Concat(context.Contributions.UserFirstLogonHooks).ToList();
        Assert.Contains(hooks, h => h.Label.Contains("FOG", StringComparison.Ordinal));
        Assert.Contains(hooks, h => h.Label.StartsWith("Réglage ", StringComparison.Ordinal));
        Assert.All(hooks, h =>
        {
            var secret = h.PowerShell.Contains(JoinPassword, StringComparison.Ordinal) || h.PowerShell.Contains(EnrollmentToken, StringComparison.Ordinal);
            Assert.True(!secret || h.ContainsSecret, $"« {h.Label} » contient un secret sans ContainsSecret.");
            var code = HookSecrets.Extract(h.PowerShell, h.Secrets).Code;
            Assert.False(code.Contains(JoinPassword, StringComparison.Ordinal) || code.Contains(EnrollmentToken, StringComparison.Ordinal), $"« {h.Label} » garde un secret dans son code (PostSetupHook.Secrets).");
            Assert.True(!UsesNetwork().IsMatch(h.PowerShell) || h.Stage != PostSetupHookStage.Early, $"« {h.Label} » utilise le réseau avant son attente.");
        });

        Assert.Equal(mode == DomainJoinMode.PostSetup, hooks.Any(h => h.Label == DomainPlanner.PostSetupJoinLabel && h.ContainsSecret));
        Assert.Equal(client == FogClientKind.Agent, hooks.Any(h => h.PowerShell.Contains(EnrollmentToken, StringComparison.Ordinal)));
        Assert.Contains(hooks, h => UsesNetwork().IsMatch(h.PowerShell));
    }

    /// <summary>
    /// Sans <c>-UseBasicParsing</c>, <c>Invoke-WebRequest</c> demande une confirmation sous Windows PowerShell 5.1 depuis les mises à
    /// jour de décembre 2025 (CVE-2025-54100) : aucun script du plan ne peut s'en passer.
    /// </summary>
    [Fact]
    public void WebRequests_AlwaysUseBasicParsing()
    {
        var plan = new PlanBuilder().Build(
            Combined(p =>
            {
                p.PostSetup.Software.Add(Exe("Outil téléchargé", "https://download.example.test/outil.exe"));
                p.Deployment.Fog.ClientMsiPath = null;
                p.Deployment.Fog.ClientDownloadUrl = "https://download.example.test/fog-agent.msi";
                p.Deployment.Fog.ClientMsiSha256 = new string('b', 64);
            }),
            TestContexts.IsoRequest(6));

        var calls = plan.Steps.ActionsOf<WriteTextFileAction>()
            .Where(a => a.Path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            .SelectMany(a => a.Content.Split('\n').Select(l => l.Trim()).Where(l => WebRequest().IsMatch(l)).Select(l => (a.Path, Line: l)))
            .ToList();

        Assert.Contains(calls, c => c.Path == Scripts + @"\PostSetup.ps1");
        Assert.Contains(calls, c => c.Path.StartsWith(Scripts + @"\Secrets\Hook-", StringComparison.Ordinal));
        Assert.All(calls, c => Assert.True(c.Line.Contains(" -UseBasicParsing", StringComparison.Ordinal), $"{c.Path} : {c.Line}"));
    }

    /// <summary>Recherche un secret en clair ou encodé en Base64 (UTF-16, avec ou sans suffixe d'un fichier de réponses).</summary>
    private static bool Contains(PlanAction action, string secret)
    {
        var text = action switch
        {
            ApplyRegistryAction registry => string.Join('\n', registry.Operations.Select(o => $"{o.Key} {o.Name} {o.Data} {o.Comment}")),
            DismPatternAction pattern => string.Join('\n', pattern.Patterns),
            _ => action.ToString()!,
        };
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(secret))[..^4];
        return text.Contains(secret, StringComparison.Ordinal) || text.Contains(encoded, StringComparison.Ordinal);
    }

    internal static List<string> StepNames(string script) =>
        StepName().Matches(Body(script)).Select(m => m.Groups[1].Value.Replace("''", "'", StringComparison.Ordinal)).ToList();

    private static List<string> FirstLogonCommands(string answerFile) =>
        XDocument.Parse(answerFile).Descendants(Unattend + "FirstLogonCommands").Elements(Unattend + "SynchronousCommand")
            .OrderBy(c => (int)c.Element(Unattend + "Order")!)
            .Select(c => c.Element(Unattend + "CommandLine")!.Value)
            .ToList();

    [GeneratedRegex(@"Invoke-NtlikeStep -Name '((?:[^']|'')*)'")]
    private static partial Regex StepName();

    [GeneratedRegex(@"Add-Computer|Resolve-DnsName|Invoke-WebRequest|Invoke-RestMethod|WebClient|TcpClient|Get-NtlikeFile|Wait-NtlikeNetwork|Test-NtlikeNetwork")]
    private static partial Regex UsesNetwork();

    /// <summary>Appel d'une cmdlet web, hors commentaire.</summary>
    [GeneratedRegex(@"^[^#]*\b(?:Invoke-WebRequest|Invoke-RestMethod|iwr|irm)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WebRequest();
}
