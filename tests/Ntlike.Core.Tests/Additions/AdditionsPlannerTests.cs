using System.Text;
using Ntlike.Core.Additions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Additions;

public class AdditionsPlannerTests
{
    private const string Mount = @"C:\NTLike\Mount\Install";
    private const string Payload = Mount + @"\Windows\Setup\NTLike\Additions\";

    private static PlanContext Context(Action<AdditionOptions>? additions = null, AppearanceOptions? appearance = null, InMemoryPlanInputs? inputs = null, ISecretResolver? secrets = null)
    {
        var preset = new Preset { Name = "Test" };
        additions?.Invoke(preset.Additions);
        preset.Settings.Appearance = appearance ?? new AppearanceOptions();
        return TestContexts.Create(preset, inputs: inputs ?? new InMemoryPlanInputs(), secrets: secrets);
    }

    /// <summary>Planifie et vérifie les invariants communs : plan bien formé, scripts valides, messages courts.</summary>
    private static (List<PlanStep> Steps, List<PlanAction> Actions) Plan(PlanContext context)
    {
        var steps = AdditionsPlanner.Apply(context).ToList();
        PlanAssert.WellFormed(steps, context.Issues);
        var actions = steps.SelectMany(s => s.Actions).ToList();
        foreach (var script in actions.OfType<PowerShellAction>())
        {
            ScriptChecks.AssertPowerShell51(script.Script);
        }

        foreach (var hook in context.Contributions.SetupCompleteHooks)
        {
            ScriptChecks.AssertPowerShell40(hook.PowerShell);
            if (hook.ContainsSecret)
            {
                ScriptChecks.AssertNoAutomaticScriptLogging(hook.PowerShell);
            }
        }

        Assert.All(context.Issues, i => Assert.InRange(i.Message.Length, 1, 120));
        return (steps, actions);
    }

    /// <summary>Le dossier est réservé à SYSTEM et aux administrateurs avant d'y écrire <paramref name="secret"/>.</summary>
    private static void AssertRestricted(List<PlanAction> actions, string folder, PlanAction secret)
    {
        var access = Assert.Single(actions.OfType<RunProcessAction>(), a => a.Arguments.Contains("/inheritance:r", StringComparison.Ordinal));
        Assert.StartsWith($"\"{Payload}{folder}\" ", access.Arguments);
        Assert.True(actions.IndexOf(access) < actions.IndexOf(secret));
    }

    private sealed class PlaceholderSecrets : ISecretResolver
    {
        public string? Resolve(SecretValue? secret, string purpose) => "******";

        public bool IsPlaceholder(string value) => value == "******";
    }

    private static List<RegistryOperation> Registry(IEnumerable<PlanAction> actions) => actions.OfType<ApplyRegistryAction>().SelectMany(a => a.Operations).ToList();

    private static string? Data(IEnumerable<PlanAction> actions, string key, string name) =>
        Registry(actions).SingleOrDefault(o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && o.Name == name)?.Data;

    [Fact]
    public void Nothing_to_add_gives_no_step()
    {
        var context = Context();
        Assert.Empty(AdditionsPlanner.Apply(context));
        Assert.Empty(context.Contributions.SetupCompleteHooks);

        var boot = TestContexts.Create(new Preset { Additions = { Hosts = { new HostsEntry { Address = "10.0.0.1", Names = { "a" } } } } }, kind: ImageTargetKind.BootSetup);
        Assert.Empty(AdditionsPlanner.Apply(boot));
    }

    [Fact]
    public void Certificates_are_offline_and_pfx_files_wait_for_the_first_start()
    {
        var der = AdditionFormatTests.Certificate();
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Certs\racine.cer", der).AddBytes(@"D:\Certs\poste.pfx", AdditionFormatTests.Certificate(password: "p'wd"));
        var context = Context(
            a =>
            {
                a.Certificates.Add(new CertificateAddition { Path = @"D:\Certs\racine.cer" });
                a.Certificates.Add(new CertificateAddition { Path = @"D:\Certs\poste.pfx", Store = CertificateStoreKind.Personal, Password = SecretValue.FromPlain("p'wd") });
                a.Certificates.Add(new CertificateAddition { Path = @"D:\Certs\absent.cer", Enabled = false });
            },
            inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.Empty(context.Issues);
        var operation = Assert.Single(Registry(actions));
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates\" + CertificateFiles.Thumbprint(der), operation.Key);
        var copy = Assert.Single(actions.OfType<CopyAction>());
        Assert.Equal((Payload + @"Certificates\01.pfx", true), (copy.Destination, copy.Sensitive));
        AssertRestricted(actions, "Certificates", copy);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.True(hook.ContainsSecret);
        Assert.Contains("Password = 'p''wd'", hook.PowerShell);
        Assert.Contains("Store = 'My'", hook.PowerShell);
    }

    [Fact]
    public void Bad_files_are_reported()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\a.cer", "bonjour").AddBytes(@"D:\b.pfx", AdditionFormatTests.Certificate(password: "x")).AddText(@"D:\wifi.xml", "<a/>").AddText(@"D:\tache.xml", "<Task/>")
            .AddText(@"D:\police.ttf", "x").AddText(@"D:\Vide\lisezmoi.txt", "x").AddText(@"D:\Registry.pol", "x");
        var context = Context(
            a =>
            {
                a.Certificates.Add(new CertificateAddition { Path = @"D:\a.cer" });
                a.Certificates.Add(new CertificateAddition { Path = @"D:\b.pfx", Password = SecretValue.FromPlain("y") });
                a.WifiProfiles.Add(new WifiProfileAddition { ProfileFile = @"D:\wifi.xml" });
                a.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Atelier", Key = SecretValue.FromPlain("court") });
                a.Tasks.Add(new ScheduledTaskAddition { Name = "A", XmlFile = @"D:\tache.xml" });
                a.Fonts.AddRange([@"D:\police.ttf", @"D:\Vide", @"D:\absente.ttf"]);
                a.Policies.Add(new GroupPolicyAddition { Path = @"D:\Registry.pol" });
                a.Policies.Add(new GroupPolicyAddition { Path = @"D:\Vide" });
            },
            inputs: inputs);

        Plan(context);

        Assert.Equal(
            [
                "NTL-ADD-002 additions.certificates[0].path", "NTL-ADD-003 additions.certificates[1].password", "NTL-ADD-002 additions.wifiProfiles[0].profileFile",
                "NTL-ADD-003 additions.wifiProfiles[1].key", "NTL-ADD-002 additions.tasks[0].xmlFile", "NTL-ADD-002 additions.fonts[0]", "NTL-ADD-005 additions.fonts[1]",
                "NTL-ADD-001 additions.fonts[2]", "NTL-ADD-002 additions.policies[0].path", "NTL-ADD-005 additions.policies[1].path",
            ],
            context.Issues.Select(i => i.Code + " " + i.Path));
        Assert.DoesNotContain(context.Issues, i => (i.Message + i.Detail).Contains("court", StringComparison.Ordinal));
    }

    [Fact]
    public void Placeholder_secrets_are_not_judged()
    {
        var context = Context(
            a =>
            {
                a.Certificates.Add(new CertificateAddition { Path = @"D:\b.pfx", Password = SecretValue.FromPlain("y") });
                a.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Atelier", Key = SecretValue.FromPlain("court") });
            },
            inputs: new InMemoryPlanInputs().AddBytes(@"D:\b.pfx", AdditionFormatTests.Certificate(password: "x")),
            secrets: new PlaceholderSecrets());

        Plan(context);

        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Wifi_key_only_exists_in_a_sensitive_file()
    {
        var context = Context(a =>
        {
            a.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Atelier", Key = SecretValue.FromPlain("motdepasse") });
            a.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Invités", Security = WifiSecurity.Open });
        });

        var (_, actions) = Plan(context);

        var files = actions.OfType<WriteTextFileAction>().ToList();
        Assert.Equal([true, false], files.Select(f => f.Sensitive));
        AssertRestricted(actions, "Wifi", files[0]);
        Assert.Contains("motdepasse", files[0].Content);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(PostSetupHookStage.Early, hook.Stage);
        Assert.DoesNotContain("motdepasse", hook.PowerShell);
    }

    /// <summary>Clé chiffrée par le poste d'origine (export sans <c>key=clear</c>) : illisible ailleurs, le profil est ajouté quand même.</summary>
    [Theory]
    [InlineData("<sharedKey><keyType>passPhrase</keyType><protected>true</protected><keyMaterial>01000000D08C9DDF</keyMaterial></sharedKey>", true)]
    [InlineData("<sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>motdepasse</keyMaterial></sharedKey>", false)]
    [InlineData("", false)]
    public void Wifi_key_that_only_the_source_computer_can_read_is_reported(string key, bool reported)
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\wifi.xml", $"<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\"><name>Atelier</name><MSM><security>{key}</security></MSM></WLANProfile>");
        var context = Context(a => a.WifiProfiles.Add(new WifiProfileAddition { ProfileFile = @"D:\wifi.xml" }), inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.Single(actions.OfType<CopyAction>());
        Assert.Equal(reported ? ["Warning NTL-ADD-006 additions.wifiProfiles[0].profileFile"] : [], context.Issues.Select(i => $"{i.Severity} {i.Code} {i.Path}"));
        Assert.All(context.Issues, i => Assert.Contains("key=clear", i.Detail));
    }

    [Fact]
    public void Firewall_variables_and_services_are_registry_operations()
    {
        var context = Context(a =>
        {
            a.FirewallRules.Add(new FirewallRuleAddition { Name = "RDP", LocalPorts = "3389" });
            a.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "SITE", Value = "Lyon" });
            a.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "OUTILS", Value = @"%SystemDrive%\Outils" });
            a.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "VIEUX", Mode = EnvironmentVariableMode.Remove });
            a.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "Path", Value = @"C:\Outils", Mode = EnvironmentVariableMode.Append });
            a.Services.Add(new ServiceAddition
            {
                Name = "Contoso",
                CommandLine = @"""C:\Program Files\Contoso\svc.exe"" --service",
                StartMode = ServiceStartMode.AutomaticDelayed,
                Account = ServiceAccount.NetworkService,
                Description = "Agent",
                DependsOn = { "Tcpip", "Dnscache" },
            });
            a.Services.Add(new ServiceAddition { Name = "Pilote", CommandLine = @"\SystemRoot\System32\drivers\contoso.sys", StartMode = ServiceStartMode.Boot });
        });

        var (steps, actions) = Plan(context);

        Assert.Empty(context.Issues);
        var step = Assert.Single(steps);
        Assert.Contains(Registry(actions), o => o.Key == @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules" && o.Data!.Contains("LPort=3389", StringComparison.Ordinal));
        const string Environment = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\Session Manager\Environment";
        Assert.Equal("Lyon", Data(actions, Environment, "SITE"));
        Assert.Contains(Registry(actions), o => o is { Name: "OUTILS", Type: RegistryValueType.ExpandString });
        Assert.Contains(Registry(actions), o => o is { Name: "VIEUX", Kind: RegistryOperationKind.DeleteValue });
        const string Service = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Contoso";
        Assert.Equal(["16", "2", "1", "1"], new[] { "Type", "Start", "ErrorControl", "DelayedAutostart" }.Select(n => Data(actions, Service, n)));
        Assert.Equal(@"NT AUTHORITY\NetworkService", Data(actions, Service, "ObjectName"));
        Assert.Equal("Tcpip\nDnscache", Data(actions, Service, "DependOnService"));
        Assert.Equal(["1", "0", null], new[] { "Type", "Start", "ObjectName" }.Select(n => Data(actions, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Pilote", n)));

        // Path est complété pendant que la ruche est chargée.
        var append = Assert.Single(actions.OfType<PowerShellAction>());
        Assert.Contains("$NtlSystemHive = 'NTLIKE_SYSTEM'", append.Script);
        Assert.Contains(@"Name = 'Path'; Value = 'C:\Outils'", append.Script);
        Assert.Single(step.Finally);
    }

    /// <summary>Le noyau lit <c>ImagePath</c> lui-même : ni lettre de lecteur seule, ni guillemets, ni variable.</summary>
    [Theory]
    [InlineData(@"C:\Windows\System32\drivers\contoso.sys", @"\SystemRoot\System32\drivers\contoso.sys")]
    [InlineData(@" ""%SystemRoot%\System32\drivers\contoso.sys"" ", @"\SystemRoot\System32\drivers\contoso.sys")]
    [InlineData(@"""C:\Program Files\Contoso\contoso.sys""", @"\??\C:\Program Files\Contoso\contoso.sys")]
    [InlineData(@"%ProgramFiles%\Contoso\contoso.sys", @"\??\C:\Program Files\Contoso\contoso.sys")]
    [InlineData(@"System32\drivers\contoso.sys", @"System32\drivers\contoso.sys")]
    [InlineData(@"\??\D:\contoso.sys", @"\??\D:\contoso.sys")]
    public void Drivers_are_written_as_the_kernel_reads_them(string typed, string expected)
    {
        var context = Context(a => a.Services.Add(new ServiceAddition { Name = "Pilote", CommandLine = typed, StartMode = ServiceStartMode.System }));

        var (_, actions) = Plan(context);

        Assert.Empty(context.Issues);
        Assert.Equal(expected, Data(actions, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Pilote", "ImagePath"));
    }

    [Fact]
    public void Tasks_printers_and_power_run_after_setup()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Pilotes\HP\hp.inf", "x").AddText(@"D:\mode.pow", "x");
        var context = Context(
            a =>
            {
                a.Tasks.Add(new ScheduledTaskAddition { Name = @"\Contoso\Inventaire", Program = "inv.exe" });
                a.Printers.Add(new PrinterAddition { Name = "Accueil", Host = "10.0.0.9", DriverName = "HP Universal", DriverInf = @"D:\Pilotes\HP\hp.inf" });
                a.Printers.Add(new PrinterAddition { Name = @"\\srv\couleur" });
                a.Power = new PowerOptions { PlanFile = @"D:\mode.pow", DisplayTimeoutAc = 10, SleepTimeoutDc = 0, Hibernate = false };
            },
            inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.Empty(context.Issues);
        Assert.Contains(actions.OfType<CopyAction>(), c => c is { Source: @"D:\Pilotes\HP", Recurse: true } && c.Destination == Payload + @"Printers\01");
        var hooks = context.Contributions.SetupCompleteHooks.ToDictionary(h => h.Label);
        Assert.Contains(@"Folder = '\Contoso\'; Name = 'Inventaire'; File = '01.xml'", hooks["Tâches planifiées"].PowerShell);
        Assert.Equal(PostSetupHookStage.BeforeSoftware, hooks["Imprimantes"].Stage);
        Assert.Contains(@"Inf = '01\hp.inf'", hooks["Imprimantes"].PowerShell);
        Assert.Contains(@"Name = '\\srv\couleur'; Shared = $true", hooks["Imprimantes"].PowerShell);
        Assert.Contains("Changes = @('monitor-timeout-ac 10', 'standby-timeout-dc 0'); Hibernate = 'off'", hooks["Alimentation"].PowerShell);
        Assert.Contains("File = 'power.pow'", hooks["Alimentation"].PowerShell);
    }

    [Fact]
    public void Shortcuts_and_fonts_are_written_in_the_image()
    {
        var font = AdditionFormatTests.Font("\0\u0001\0\0", "Contoso Sans");
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Polices\sous\contoso.ttf", font).AddText(@"D:\Polices\licence.txt", "x");
        var context = Context(
            a =>
            {
                a.Shortcuts.Add(new ShortcutAddition { Name = @"Contoso\Outil", Target = @"C:\Outils\outil.exe", Location = ShortcutLocation.StartMenu });
                a.Shortcuts.Add(new ShortcutAddition { Name = "Agent", Target = @"C:\Outils\agent.exe", Location = ShortcutLocation.Startup });
                a.Shortcuts.Add(new ShortcutAddition { Name = "Portail", Target = "https://intranet.contoso.com" });
                a.Fonts.Add(@"D:\Polices");
            },
            inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.Empty(context.Issues);
        Assert.Equal(Mount + @"\Users\Public\Desktop\Portail.url", Assert.Single(actions.OfType<WriteTextFileAction>()).Path);
        var script = actions.OfType<PowerShellAction>().Single(a => a.Description == "Écrire les raccourcis").Script;
        Assert.Contains(@"Start Menu\Programs\Contoso\Outil.lnk'", script);
        Assert.Contains(@"Start Menu\Programs\Startup\Agent.lnk'", script);
        Assert.Equal(Mount + @"\Windows\Fonts\contoso.ttf", Assert.Single(actions.OfType<CopyAction>()).Destination);
        Assert.Equal("contoso.ttf", Data(actions, @"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts", "Contoso Sans (TrueType)"));
    }

    private static byte[] Policy(string key, string value) => PolicyFile.Write([new PolicyRecord(key, value, 4, [1, 0, 0, 0])]);

    [Fact]
    public void Policies_are_read_from_a_file_and_a_gpo_backup()
    {
        const string Backup = @"D:\GPO\{11111111-2222-3333-4444-555555555555}\DomainSysvol\GPO";
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\Registry.pol", Policy(@"Software\Policies\Contoso", "Utilisateur"))
            .AddBytes(Backup + @"\Machine\Registry.pol", Policy(@"Software\Policies\Contoso", "Poste"))
            .AddText(Backup + @"\Machine\Microsoft\Windows NT\SecEdit\GptTmpl.inf", "x");
        var context = Context(
            a =>
            {
                a.Policies.Add(new GroupPolicyAddition { Path = @"D:\Registry.pol", Scope = GroupPolicyScope.User });
                a.Policies.Add(new GroupPolicyAddition { Path = @"D:\GPO" });
            },
            inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.Empty(context.Issues);
        Assert.Equal("1", Data(actions, @"HKLM\NTLIKE_SOFTWARE\Policies\Contoso", "Poste"));
        Assert.Equal("1", Data(actions, @"HKLM\NTLIKE_DEFAULTUSER\Software\Policies\Contoso", "Utilisateur"));
        Assert.Contains("secedit", Assert.Single(context.Contributions.SetupCompleteHooks).PowerShell);
        var script = Assert.Single(actions.OfType<PowerShellAction>()).Script;
        Assert.Contains("Scope = 'Machine'", script);
        Assert.Contains("Scope = 'User'", script);
    }

    [Fact]
    public void Appearance_replaces_the_pictures_and_enforce_adds_policies()
    {
        // Le contenu compte, pas l'extension : GDI+ lit un GIF nommé .bmp.
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\fond.png", [0x89, 0x50, 0x4E, 0x47]).AddBytes(@"D:\verrou.jpg", [0xFF, 0xD8, 0xFF]).AddText(@"D:\logo.bmp", "GIF89a");
        var appearance = new AppearanceOptions { Wallpaper = @"D:\fond.png", LockScreen = @"D:\verrou.jpg", UserPicture = @"D:\logo.bmp" };

        var context = Context(appearance: appearance, inputs: inputs);
        var (_, actions) = Plan(context);
        Assert.Empty(context.Issues);
        Assert.Contains(@"$NtlWallpaper = 'D:\fond.png'", Assert.Single(actions.OfType<PowerShellAction>()).Script);
        Assert.Equal(@"C:\Windows\Web\NTLike\wallpaper.jpg", Data(actions, @"HKLM\NTLIKE_DEFAULTUSER\Control Panel\Desktop", "WallPaper"));
        Assert.DoesNotContain(Registry(actions), o => o.Key.Contains("Policies", StringComparison.Ordinal) || o.Key.Contains("PersonalizationCSP", StringComparison.Ordinal));

        appearance.Enforce = true;
        (_, actions) = Plan(Context(appearance: appearance, inputs: inputs));
        Assert.Equal(@"C:\Windows\Web\NTLike\lockscreen.jpg", Data(actions, @"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP", "LockScreenImagePath"));
        Assert.Equal("1", Data(actions, @"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Windows\Personalization", "NoChangingLockScreen"));
        Assert.Equal("1", Data(actions, @"HKLM\NTLIKE_DEFAULTUSER\Software\Microsoft\Windows\CurrentVersion\Policies\ActiveDesktop", "NoChangingWallPaper"));
        Assert.Equal("1", Data(actions, @"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "UseDefaultTile"));
    }

    /// <summary>WebP d'un navigateur ou HEIC d'un téléphone sous un nom en .jpg, fichier vide : dit avant la construction, qui s'arrêterait après le montage.</summary>
    [Theory]
    [InlineData("524946462A0000005745425056503820")]
    [InlineData("000000186674797068656963")]
    [InlineData("")]
    public void A_file_that_is_no_picture_is_refused(string content)
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\photo.jpg", Convert.FromHexString(content)).AddBytes(@"D:\fond.png", [0x89, 0x50, 0x4E, 0x47]);

        var context = Context(appearance: new AppearanceOptions { Wallpaper = @"D:\fond.png", LockScreen = @"D:\photo.jpg" }, inputs: inputs);
        var (_, actions) = Plan(context);

        var issue = Assert.Single(context.Issues);
        Assert.Equal(("NTL-ADD-220", "settings.appearance.lockScreen", @"Image illisible : D:\photo.jpg"), (issue.Code, issue.Path, issue.Message));
        var script = Assert.Single(actions.OfType<PowerShellAction>()).Script;
        Assert.Contains(@"$NtlWallpaper = 'D:\fond.png'", script);
        Assert.DoesNotContain("photo.jpg", script);
    }

    [Fact]
    public void Complete_plan_changes_the_edition_first_and_adds_before_post_setup()
    {
        var preset = new Preset { Name = "Test" };
        preset.Settings.Edition = "Enterprise";
        preset.Additions.Hosts.Add(new HostsEntry { Address = "10.0.0.1", Names = { "serveur" } });
        preset.Additions.Tasks.Add(new ScheduledTaskAddition { Name = "Inventaire", Program = "inv.exe" });
        preset.Additions.EnvironmentVariables.Add(new EnvironmentVariableAddition { Name = "SITE", Value = "Lyon" });
        preset.Commands.Add(new BuildCommandItem { Name = "Ruches", Content = "Get-Date", Stage = BuildStage.RegistryLoaded });
        var request = TestContexts.IsoRequest(6);
        request.KnownImages.Add(TestContexts.Windows11Pro());

        var plan = new PlanBuilder(inputs: new InMemoryPlanInputs().AddText(@"D:\ISO\Win11_25H2_French_x64.iso", "x")).Build(preset, request);

        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error);
        PlanAssert.WellFormed(plan.Steps, plan.Issues);
        var titles = plan.Steps.Select(s => s.Title).ToList();
        int Position(string text) => titles.FindIndex(t => t.Contains(text, StringComparison.OrdinalIgnoreCase));
        int[] order = [Position("Édition et clé"), Position("commandes libres"), Position("Ajouts à Windows : fichiers"), Position("Ajouts à Windows : registre")];
        Assert.DoesNotContain(-1, order);
        Assert.Equal(order.Order(), order);
        Assert.Contains(plan.Steps.SelectMany(s => s.Actions).OfType<WriteTextFileAction>(), a => a.Content.Contains("Register-ScheduledTask", StringComparison.Ordinal));
    }

    [PowerShellFact]
    public void Hosts_and_local_policy_scripts_complete_the_existing_files()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-ajouts-");
        try
        {
            var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Registry.pol", Policy(@"Software\Policies\Contoso", "Nouveau"));
            var context = Context(
                a =>
                {
                    a.Hosts.Add(new HostsEntry { Address = "10.0.0.1", Names = { "Serveur", "serveur.contoso.com" } });
                    a.Hosts.Add(new HostsEntry { Address = "::1", Names = { "poste" } });
                    a.Policies.Add(new GroupPolicyAddition { Path = @"D:\Registry.pol" });
                    a.Shortcuts.Add(new ShortcutAddition { Name = "Outil", Target = @"C:\outil.exe" });
                },
                inputs: inputs);
            var (_, actions) = Plan(context);
            var hosts = Path.Combine(root.FullName, "Windows", "System32", "drivers", "etc", "hosts");
            Directory.CreateDirectory(Path.GetDirectoryName(hosts)!);
            File.WriteAllText(hosts, "# commentaire\r\n10.0.0.1 serveur # ancien");
            var policies = Path.Combine(root.FullName, "Windows", "System32", "GroupPolicy");
            Directory.CreateDirectory(Path.Combine(policies, "Machine"));
            var old = Policy(@"Software\Policies\Contoso", "Ancien");
            File.WriteAllBytes(Path.Combine(policies, "Machine", "Registry.pol"), old);
            File.WriteAllText(Path.Combine(policies, "gpt.ini"), "[General]\r\nVersion=65537\r\n");

            // Deux passages : le second ne change rien.
            for (var i = 0; i < 2; i++)
            {
                foreach (var action in actions.OfType<PowerShellAction>().Where(a => a.Script.Contains("$NtlMount", StringComparison.Ordinal)))
                {
                    var result = PwshRunner.Run(action.Script.Replace(Mount, root.FullName, StringComparison.Ordinal));
                    Assert.True(result.Succeeded, result.Output);
                }
            }

            Assert.Equal("# commentaire\r\n10.0.0.1 serveur # ancien\r\n10.0.0.1\tserveur.contoso.com\r\n::1\tposte\r\n", File.ReadAllText(hosts));
            Assert.Equal(["Ancien", "Nouveau"], PolicyFile.Parse(File.ReadAllBytes(Path.Combine(policies, "Machine", "Registry.pol"))).Select(r => r.Value));
            Assert.Equal(
                "[General]\r\ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-3407-48AE-BA88-E8213C6761F1}]\r\nVersion=65538\r\n",
                File.ReadAllText(Path.Combine(policies, "gpt.ini")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Policy_scripts_are_copied_and_the_ignored_elements_are_named()
    {
        const string Policies = @"\Windows\System32\GroupPolicy\";
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\A\Machine\Scripts\scripts.ini", "[Startup]\r\n0CmdLine=poste.cmd\r\n0Parameters=mot-secret\r\n")
            .AddText(@"D:\A\Machine\Scripts\Startup\poste.cmd", "x")
            .AddText(@"D:\A\User\Preferences\Drives\Drives.xml", "x")
            .AddText(@"D:\A\User\Preferences\Printers\Printers.xml", "x")
            .AddText(@"D:\A\Machine\comment.cmtx", "x")
            .AddText(@"D:\A\Machine\Applications\outil.aas", "x")
            .AddText(@"D:\B\{11111111-2222-3333-4444-555555555555}\DomainSysvol\GPO\User\Scripts\psscripts.ini", "[Logon]\r\n0CmdLine=session.ps1\r\n0Parameters=\r\n")
            .AddText(@"D:\B\{11111111-2222-3333-4444-555555555555}\DomainSysvol\GPO\User\Scripts\Logon\session.ps1", "x")
            .AddText(@"D:\C\Machine\Scripts\Startup\Poste.cmd", "y");
        var context = Context(
            a =>
            {
                foreach (var folder in new[] { "A", "B", "C" })
                {
                    a.Policies.Add(new GroupPolicyAddition { Path = @"D:\" + folder });
                }
            },
            inputs: inputs);

        var (_, actions) = Plan(context);

        Assert.All(context.Issues, i => Assert.Equal((IssueSeverity.Warning, "NTL-ADD-007"), (i.Severity, i.Code)));
        Assert.Equal(["additions.policies[0].path", "additions.policies[2].path"], context.Issues.Select(i => i.Path));
        Assert.Equal(@"Non repris de la stratégie : Machine\Applications\outil.aas, Préférences Drives, Préférences Printers", context.Issues[0].Message);
        Assert.Contains("Poste.cmd", context.Issues[1].Message, StringComparison.Ordinal);
        Assert.Equal(
            [(@"D:\B\{11111111-2222-3333-4444-555555555555}\DomainSysvol\GPO\User\Scripts\Logon\session.ps1", Mount + Policies + @"User\Scripts\Logon\session.ps1"), (@"D:\C\Machine\Scripts\Startup\Poste.cmd", Mount + Policies + @"Machine\Scripts\Startup\Poste.cmd")],
            actions.OfType<CopyAction>().Select(c => (c.Source, c.Destination)));
        Assert.DoesNotContain("mot-secret", Assert.Single(actions.OfType<PowerShellAction>()).Script, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public void Policy_scripts_are_added_to_those_of_the_image()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-scripts-");
        try
        {
            string InImage(params string[] parts) => Path.Combine([root.FullName, "Windows", "System32", "GroupPolicy", .. parts]);
            var sources = new Dictionary<string, string>
            {
                [@"D:\A\Machine\Scripts\scripts.ini"] = "\r\n[Startup]\r\n0CmdLine=été.cmd\r\n0Parameters=/a b=c\r\n1CmdLine=ancien.cmd\r\n1Parameters=\r\n[Shutdown]\r\n0CmdLine=fin.cmd\r\n0Parameters=\r\n",
                [@"D:\A\User\Scripts\psscripts.ini"] = "[ScriptsConfig]\r\nStartExecutePSFirst=true\r\n[Logon]\r\n0CmdLine=session.ps1\r\n0Parameters=\r\n",
                [@"D:\B\Machine\Scripts\scripts.ini"] = "[Startup]\r\n0CmdLine=b.cmd\r\n0Parameters=\r\n",
            };
            var inputs = new InMemoryPlanInputs().AddBytes(@"D:\A\Machine\Registry.pol", Policy(@"Software\Policies\Contoso", "Nouveau"));
            foreach (var (path, text) in sources)
            {
                inputs.AddText(path, text);
            }

            var context = Context(
                a =>
                {
                    a.Policies.Add(new GroupPolicyAddition { Path = @"D:\A" });
                    a.Policies.Add(new GroupPolicyAddition { Path = @"D:\B" });
                },
                inputs: inputs);
            var script = Assert.Single(Plan(context).Item2.OfType<PowerShellAction>()).Script;
            ScriptChecks.AssertPowerShell51(script);
            var index = 0;
            foreach (var (path, text) in sources)
            {
                var file = Path.Combine(root.FullName, $"source{index++}.ini");
                File.WriteAllText(file, text, Encoding.Unicode);
                script = script.Replace("'" + path + "'", "'" + file + "'", StringComparison.Ordinal);
            }

            Directory.CreateDirectory(InImage("Machine", "Scripts"));
            File.WriteAllText(InImage("Machine", "Scripts", "scripts.ini"), "[Startup]\r\n0CmdLine=ancien.cmd\r\n0Parameters=\r\n");
            File.WriteAllText(InImage("gpt.ini"), "[General]\r\ngPCMachineExtensionNames=[{827D319E-6EAC-11D2-A4EA-00C04F79F83A}{803E14A0-B4FB-11D0-A0D0-00A0C90F574B}]\r\nVersion=1\r\n");

            // Deux passages : le second ne change rien.
            for (var i = 0; i < 2; i++)
            {
                var result = PwshRunner.Run(script.Replace(Mount, root.FullName, StringComparison.Ordinal));
                Assert.True(result.Succeeded, result.Output);
            }

            Assert.Equal(
                "[Startup]\r\n0CmdLine=ancien.cmd\r\n0Parameters=\r\n1CmdLine=été.cmd\r\n1Parameters=/a b=c\r\n2CmdLine=b.cmd\r\n2Parameters=\r\n[Shutdown]\r\n0CmdLine=fin.cmd\r\n0Parameters=\r\n",
                File.ReadAllText(InImage("Machine", "Scripts", "scripts.ini")));
            Assert.Equal(new byte[] { 0xFF, 0xFE }, File.ReadAllBytes(InImage("Machine", "Scripts", "scripts.ini"))[..2]);
            Assert.Equal("[ScriptsConfig]\r\nStartExecutePSFirst=true\r\n[Logon]\r\n0CmdLine=session.ps1\r\n0Parameters=\r\n", File.ReadAllText(InImage("User", "Scripts", "psscripts.ini")));
            Assert.Equal(
                "[General]\r\ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-00C04FBBCFA2}{D02B1F72-3407-48AE-BA88-E8213C6761F1}][{42B5FAAE-6536-11D2-AE5A-0000F87571E3}{40B6664F-4972-11D1-A7CA-0000F87571E3}][{827D319E-6EAC-11D2-A4EA-00C04F79F83A}{803E14A0-B4FB-11D0-A0D0-00A0C90F574B}]\r\n"
                + "gPCUserExtensionNames=[{42B5FAAE-6536-11D2-AE5A-0000F87571E3}{40B66650-4972-11D1-A7CA-0000F87571E3}]\r\nVersion=65540\r\n",
                File.ReadAllText(InImage("gpt.ini")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [UnixPowerShellFact]
    public void Hooks_run_in_the_post_setup_script_and_leave_no_secret()
    {
        var context = Context(
            a =>
            {
                a.Certificates.Add(new CertificateAddition { Path = @"D:\poste.pfx", Password = SecretValue.FromPlain("mot-secret-pfx") });
                a.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Atelier", Key = SecretValue.FromPlain("mot-secret-wifi") });
                a.Tasks.Add(new ScheduledTaskAddition { Name = @"\Contoso\Inventaire", Program = "inv.exe" });
                a.Printers.Add(new PrinterAddition { Name = "Accueil", Host = "10.0.0.9", DriverName = "HP Universal" });
                a.Power = new PowerOptions { Plan = PowerPlanKind.Ultimate, Hibernate = true };
            },
            inputs: new InMemoryPlanInputs().AddBytes(@"D:\poste.pfx", AdditionFormatTests.Certificate(password: "mot-secret-pfx")));
        context.Preset.PostSetup.WaitForNetwork = false;
        var (_, actions) = Plan(context);
        const string Doubles = """
            function Import-PfxCertificate { param($FilePath, $CertStoreLocation, $Password, $ErrorAction)
                Add-Content (Join-Path $TestRoot 'appels.txt') ('pfx ' + $CertStoreLocation + ' ' + (Test-Path $FilePath) + ' ' + $Password.Length) }
            function Get-Service { param($Name, $ErrorAction) return $Name }
            function Start-Service { param($Name, $ErrorAction) }
            function Register-ScheduledTask { param($TaskPath, $TaskName, $Xml, [switch]$Force, $ErrorAction)
                Add-Content (Join-Path $TestRoot 'appels.txt') ('inscrit ' + $TaskPath + $TaskName + ' ' + ([xml]$Xml).Task.Actions.Exec.Command) }
            function Get-PrinterDriver { param($Name, $ErrorAction) }
            function Add-PrinterDriver { param($Name, $ErrorAction) }
            function Get-PrinterPort { param($Name, $ErrorAction) }
            function Add-PrinterPort { param($Name, $PrinterHostAddress, $ErrorAction) }
            function Get-Printer { param($Name, $ErrorAction) }
            function Add-Printer { param($Name, $DriverName, $PortName, $ErrorAction)
                Add-Content (Join-Path $TestRoot 'appels.txt') ('imprimante ' + $Name + ' ' + $DriverName + ' ' + $PortName) }
            function Invoke-NtlikeProcess { param($FilePath, $ArgumentList, $SuccessExitCodes, $TimeoutMinutes)
                Add-Content (Join-Path $TestRoot 'appels.txt') ($FilePath.Split('\')[-1] + ' ' + $ArgumentList)
                if ($ArgumentList -eq '/setactive e9a42b02-d5df-448d-aa00-03f14749eb61') { throw 'mode absent' }
                return 0 }
            """;
        using var sandbox = new PostSetupSandbox(context, Doubles);
        sandbox.Write(@"Additions\Certificates\01.pfx", "x");
        sandbox.Write(@"Additions\Wifi\01.xml", actions.OfType<WriteTextFileAction>().Single(a => a.Sensitive).Content);
        sandbox.Write(@"Additions\Tasks\01.xml", actions.OfType<WriteTextFileAction>().Single(a => a.Path.Contains("Tasks", StringComparison.Ordinal)).Content, new UTF8Encoding(false));

        var run = sandbox.Run();

        Assert.True(File.Exists(Path.Combine(sandbox.Root, "appels.txt")), run.ToString() + sandbox.Log());
        var calls = File.ReadAllLines(Path.Combine(sandbox.Root, "appels.txt"));
        Assert.Contains(@"pfx Cert:\LocalMachine\Root True 14", calls);
        Assert.Contains(calls, c => c.Contains("wlan add profile filename=", StringComparison.Ordinal));
        Assert.Contains(@"inscrit \Contoso\Inventaire inv.exe", calls);
        Assert.Contains("imprimante Accueil HP Universal IP_10.0.0.9", calls);
        Assert.Contains(calls, c => c.Contains("/duplicatescheme e9a42b02", StringComparison.Ordinal));
        Assert.Contains(calls, c => c.EndsWith("/hibernate on", StringComparison.Ordinal));
        var added = context.Contributions.SetupCompleteHooks.Select(h => h.Label).ToList();
        var steps = sandbox.Steps().Where(s => added.Any(l => s.Name.Contains(l, StringComparison.Ordinal))).ToList();
        Assert.Equal(added.Count, steps.Count);
        Assert.All(steps, s => Assert.NotEqual("Failed", s.Status));
        Assert.Empty(sandbox.FilesContaining("mot-secret-wifi"));
        Assert.False(Directory.Exists(sandbox.Payload("Additions", "Certificates")));
        Assert.DoesNotContain(sandbox.AllLogs(), l => l.Contains("mot-secret", StringComparison.Ordinal));
    }
}
