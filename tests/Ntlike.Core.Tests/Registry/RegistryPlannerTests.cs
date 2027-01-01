using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Registry.RegistryTestSupport;

namespace Ntlike.Core.Tests.Registry;

public class RegistryPlannerTests
{
    private const string Clsid = @"CLSID\{11111111-2222-3333-4444-555555555555}\InprocServer32";

    private static readonly TweakCatalog Catalog = new(
    [
        Tweak("test.machine", RegistryOperation.SetDword(@"HKLM\SOFTWARE\Policies\Ntlike", "Machine", 1)),
        Tweak("test.system", RegistryOperation.SetDword(@"HKLM\SYSTEM\CurrentControlSet\Control\Ntlike", "System", 1)),
        Tweak("test.user", RegistryOperation.SetDword(@"HKCU\Software\Ntlike", "User", 1)),
        Tweak("test.classes", RegistryOperation.SetString(@"HKCU\Software\Classes\" + Clsid, null, string.Empty)),
        Tweak("test.commented", new RegistryOperation { Key = @"HKLM\SOFTWARE\Ntlike", Name = "Commented", Data = "1", Comment = " détail " }),
        Tweak("test.recent", Value("Recent"), e => e.MinBuild = 26100),
        Tweak("test.old", Value("Old"), e => e.MaxBuild = 19045),
        Tweak("test.enterprise", Value("Enterprise"), e => e.Editions = ["Enterprise", "Education"]),
        Tweak("test.variant", Value("Level"), e => e.Variants = [new TweakVariant { Editions = ["Enterprise"], Operations = [Value("Level", 0)] }]),
        Tweak("test.ucpd", RegistryOperation.SetDword(@"HKCU\Software\Ntlike", "Ucpd", 1), e => e.UcpdProtected = true),
        Tweak("test.caveat", Value("Caveat"), e => e.ApplyWarning = " à vérifier après l'installation. "),
        Tweak("test.risky", Value("Risky"), e => e.Risk = RiskLevel.Risky),
        Tweak("test.left", Value("Side"), e => e.Conflicts = ["test.right"]),
        Tweak("test.right", Value("Side", 2)),
        Tweak("test.online", Value("Online"), e => e.SetupCompleteScript = "Write-NtlikeLog -Message 'partie en ligne'\nWrite-NtlikeLog -Message 'fin'\n"),
    ]);

    private static readonly ServiceCatalog Services = new(
    [
        new ServiceEntry { Id = "diagtrack", ServiceName = "DiagTrack", Name = "Télémétrie", Category = "Test" },
        new ServiceEntry { Id = "wsearch", ServiceName = "WSearch", Name = "Recherche Windows", Category = "Test", Risk = RiskLevel.Risky, Notes = " Casse la recherche. " },
        new ServiceEntry { Id = "ntlikedrv", ServiceName = "NtlikeDrv", Name = "Pilote", Category = "Test", IsDriver = true },
    ]);

    [Fact]
    public void Registry_step_loads_hives_writes_once_and_unloads_in_finally()
    {
        var context = Install(WithTweaks("test.user", "test.system", "test.machine"));

        var steps = RegistryPlanner.ApplyRegistry(context, Catalog, Services).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var step = Assert.Single(steps);
        Assert.StartsWith("install#1:registry:", step.Id);
        Assert.Equal("Registre hors ligne : réglages", step.Title);
        Assert.Equal(PlanPhase.Registry, step.Phase);
        Assert.Equal(context.Target!.Label, step.TargetLabel);
        Assert.Equal(4, step.Actions.Count);
        Assert.Equal(
        [
            "reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"C:\\NTLike\\Mount\\Install\\Windows\\System32\\config\\SOFTWARE\"",
            "reg.exe load \"HKLM\\NTLIKE_SYSTEM\" \"C:\\NTLike\\Mount\\Install\\Windows\\System32\\config\\SYSTEM\"",
            "reg.exe load \"HKLM\\NTLIKE_DEFAULTUSER\" \"C:\\NTLike\\Mount\\Install\\Users\\Default\\NTUSER.DAT\"",
        ],
        CommandLines(step.Actions));
        Assert.Equal(
        [
            "reg.exe unload \"HKLM\\NTLIKE_DEFAULTUSER\"",
            "reg.exe unload \"HKLM\\NTLIKE_SYSTEM\"",
            "reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\"",
        ],
        CommandLines(step.Finally));
        Assert.All(step.Finally.Cast<RunProcessAction>(), a =>
        {
            Assert.Equal(5, a.Retries);
            Assert.Equal(2, a.RetryDelaySeconds);
        });

        var apply = Assert.IsType<ApplyRegistryAction>(step.Actions[^1]);
        Assert.True(apply.Verify);
        Assert.Equal("Écrire 3 opération(s) de registre dans les ruches de l'image", apply.Description);
        Assert.Equal(
        [
            (@"HKLM\NTLIKE_DEFAULTUSER\Software\Ntlike", "User", "Réglage test.user"),
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\Ntlike", "System", "Réglage test.system"),
            (@"HKLM\NTLIKE_SOFTWARE\Policies\Ntlike", "Machine", "Réglage test.machine"),
        ],
        apply.Operations.Select(o => (o.Key, o.Name!, o.Comment!)));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Only_the_needed_hives_are_loaded()
    {
        var steps = RegistryPlanner.ApplyRegistry(Install(WithTweaks("test.machine")), Catalog, Services).ToList();

        Assert.Equal(["reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"C:\\NTLike\\Mount\\Install\\Windows\\System32\\config\\SOFTWARE\""], CommandLines(steps[0].Actions));
        Assert.Equal(["reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\""], CommandLines(steps[0].Finally));
    }

    [Fact]
    public void Nothing_is_planned_without_registry_settings()
    {
        var context = Install(new Preset { Name = "Test" });

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        Assert.Empty(RegistryPlanner.ApplyRegistry(context));
        Assert.Empty(context.Issues);
        Assert.Empty(context.Contributions.UserFirstLogonHooks);
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.Kit)]
    [InlineData(null)]
    public void Other_targets_get_no_registry_step(ImageTargetKind? kind)
    {
        var preset = WithTweaks("test.machine", "test.classes", "test.online");
        preset.Services.Changes.Add(new ServiceChange { Name = "DiagTrack" });
        var context = TestContexts.Create(preset, kind: kind);

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        Assert.Empty(RegistryPlanner.UnhidePackages(context));
        Assert.Empty(context.Issues);
        Assert.Empty(context.Contributions.UserFirstLogonHooks);
        Assert.Empty(context.Contributions.SetupCompleteHooks);
    }

    [Fact]
    public void Sources_are_applied_in_the_documented_order()
    {
        var preset = new Preset
        {
            Name = "Test",
            Registry = new RegistryOptions
            {
                Tweaks = ["test.machine"],
                RegFiles = [@"D:\Reg\a.reg"],
                Operations = [new RegistryOperation { Key = @"HKLM\SOFTWARE\Custom", Name = "C", Data = "3", Comment = "mon commentaire" }],
            },
            Services = new ServiceOptions { Changes = [new ServiceChange { Name = "DiagTrack", StartMode = ServiceStartMode.Disabled }] },
            Settings = new SystemSettingsOptions { Oem = new OemInformation { Manufacturer = "Contoso" } },
        };
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Reg\a.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\FromFile]", "\"F\"=dword:00000002"), Encoding.Unicode);
        var context = Install(preset, inputs: inputs);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal("Registre hors ligne : réglages, fichiers .reg, opérations personnalisées, services, informations OEM", step.Title);
        Assert.Equal(
        [
            (@"HKLM\NTLIKE_SOFTWARE\Policies\Ntlike", "Réglage test.machine"),
            (@"HKLM\NTLIKE_SOFTWARE\FromFile", "Fichier a.reg"),
            (@"HKLM\NTLIKE_SOFTWARE\Custom", "mon commentaire"),
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Service DiagTrack : désactivé"),
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", "Service DiagTrack : désactivé"),
            (@"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\OEMInformation", "Informations OEM"),
        ],
        Apply(step).Operations.Select(o => (o.Key, o.Comment!)));
        AssertNoErrors(context);
    }

    [Fact]
    public void Source_comment_is_prefixed_to_the_operation_comment()
    {
        var context = Install(WithTweaks("test.commented"));

        var operation = Assert.Single(Apply(RegistryPlanner.ApplyRegistry(context, Catalog, Services).Single()).Operations);

        Assert.Equal("Réglage test.commented — détail", operation.Comment);
        Assert.Equal(" détail ", Catalog.Find("test.commented")!.Operations[0].Comment);
    }

    [Fact]
    public void Reg_file_operations_are_tagged_with_the_file_name()
    {
        var context = Install(
            RegFiles(@"D:\Reg\b.reg"),
            inputs: new InMemoryPlanInputs().AddText(@"D:\Reg\b.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\X]", "\"A\"=\"1\"")));

        var operation = Assert.Single(Apply(RegistryPlanner.ApplyRegistry(context, Catalog, Services).Single()).Operations);

        Assert.Equal("Fichier b.reg", operation.Comment);
        Assert.Equal(RegistryValueType.String, operation.Type);
        Assert.Equal("1", operation.Data);
    }

    [Fact]
    public void User_classes_are_deferred_to_a_first_logon_hook()
    {
        var context = Install(WithTweaks("test.classes"));

        var steps = RegistryPlanner.ApplyRegistry(context, Catalog, Services).ToList();

        Assert.Empty(steps);
        var hook = Assert.Single(context.Contributions.UserFirstLogonHooks);
        Assert.Equal(UserClassesHookBuilder.HookLabel, hook.Label);
        Assert.Equal(PostSetupHookStage.Final, hook.Stage);
        Assert.Contains(@"CreateSubKey('Software\Classes\" + Clsid + "')", hook.PowerShell);
        var info = Assert.Single(context.WithCode(RegistryIssueCodes.UserClassesDeferred));
        Assert.Equal(IssueSeverity.Info, info.Severity);
        Assert.Equal("registry", info.Path);
        Assert.Contains("(1)", info.Message);
    }

    [Fact]
    public void User_classes_from_every_source_share_one_hook()
    {
        var preset = new Preset
        {
            Name = "Test",
            Registry = new RegistryOptions
            {
                Tweaks = ["test.classes", "test.machine"],
                RegFiles = [@"D:\Reg\classes.reg"],
                Operations = [RegistryOperation.DeleteKey(@"HKCU\Software\Classes\ntlike.old")],
            },
        };
        var inputs = new InMemoryPlanInputs().AddText(
            @"D:\Reg\classes.reg",
            Reg(@"[HKEY_CURRENT_USER\Software\Classes\MIME\Database\Content Type\text/x-ntlike]", "\"Extension\"=\".ntlike\""),
            Encoding.Unicode);
        var context = Install(preset, inputs: inputs);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Single(Apply(step).Operations);
        var hook = Assert.Single(context.Contributions.UserFirstLogonHooks);
        Assert.Contains(@"CreateSubKey('Software\Classes\MIME\Database\Content Type\text/x-ntlike')", hook.PowerShell);
        Assert.Contains(@"DeleteSubKeyTree('Software\Classes\ntlike.old', $false)", hook.PowerShell);
        Assert.Contains("(3)", Assert.Single(context.WithCode(RegistryIssueCodes.UserClassesDeferred)).Message);
        ScriptChecks.AssertPowerShell40(hook.PowerShell);
    }

    [Fact]
    public void Online_parts_of_tweaks_are_contributed_to_setup_complete()
    {
        var context = Install(WithTweaks("test.machine", "test.online"));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(2, Apply(step).Operations.Count);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal("Réglage test.online (partie en ligne)", hook.Label);
        Assert.Equal(PostSetupHookStage.Early, hook.Stage);
        Assert.Equal(RegistryPlanner.TweakHookBaseOrder + 1, hook.Order);
        Assert.True(hook.ContinueOnError);
        Assert.Equal("Write-NtlikeLog -Message 'partie en ligne'\r\nWrite-NtlikeLog -Message 'fin'\r\n", hook.PowerShell);
    }

    [Fact]
    public void Catalog_online_parts_are_valid_powershell_51()
    {
        var context = Install(WithTweaks(TweakCatalog.Default.Entries.Where(e => e.HasOnlinePart).Select(e => e.Id).ToArray()));

        RegistryPlanner.ApplyRegistry(context).ToList();

        Assert.NotEmpty(context.Contributions.SetupCompleteHooks);
        ScriptChecks.AssertPowerShell40(string.Join("\r\n", context.Contributions.SetupCompleteHooks.Select(h => h.PowerShell)));
    }

    [Fact]
    public void Tweak_selection_problems_are_reported_with_their_path()
    {
        var context = Install(WithTweaks("test.machine", " ", "inconnu.reglage", "TEST.MACHINE"));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Single(Apply(step).Operations);
        AssertIssue(context, RegistryIssueCodes.TweakEmptyId, IssueSeverity.Warning, "registry.tweaks[1]");
        AssertIssue(context, RegistryIssueCodes.UnknownTweak, IssueSeverity.Error, "registry.tweaks[2]", "« inconnu.reglage »");
        AssertIssue(context, RegistryIssueCodes.TweakDuplicate, IssueSeverity.Info, "registry.tweaks[3]");
    }

    [Theory]
    [InlineData("test.recent", 22631, "les builds 26100 et suivantes")]
    [InlineData("test.old", 26200, "les builds jusqu'à 19045")]
    public void Tweaks_outside_their_build_range_are_skipped(string id, int build, string range)
    {
        var context = Install(WithTweaks(id), build: build);

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        var issue = AssertIssue(context, RegistryIssueCodes.TweakBuildNotApplicable, IssueSeverity.Warning, "registry.tweaks[0]", range);
        Assert.Contains($"build {build}", issue.Detail);
    }

    [Fact]
    public void Unknown_build_does_not_filter_tweaks()
    {
        var context = Install(WithTweaks("test.recent", "test.old"), build: null);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(2, Apply(step).Operations.Count);
        Assert.False(context.HasCode(RegistryIssueCodes.TweakBuildNotApplicable));
    }

    [Fact]
    public void Build_from_image_information_is_used_when_the_target_has_none()
    {
        var context = Install(WithTweaks("test.recent"), info: Edition("Professional", build: 22631), build: null);

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        Assert.True(context.HasCode(RegistryIssueCodes.TweakBuildNotApplicable));
    }

    [Fact]
    public void Edition_restricted_tweaks_are_skipped_on_other_editions()
    {
        var context = Install(WithTweaks("test.enterprise"), info: Edition("Professional"));

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        var issue = AssertIssue(context, RegistryIssueCodes.TweakEditionNotApplicable, IssueSeverity.Warning, "registry.tweaks[0]", "Professional");
        Assert.Contains("Enterprise, Education", issue.Detail);
    }

    [Fact]
    public void Edition_restricted_tweaks_apply_on_matching_editions()
    {
        var context = Install(WithTweaks("test.enterprise"), info: Edition("EducationN"));

        Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Unknown_edition_applies_restricted_tweaks_with_a_warning()
    {
        var context = Install(WithTweaks("test.enterprise", "test.variant"));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal([("Enterprise", "1"), ("Level", "1")], Apply(step).Operations.Select(o => (o.Name!, o.Data!)));
        var issues = context.WithCode(RegistryIssueCodes.TweakEditionUnknown);
        Assert.Equal(2, issues.Count);
        Assert.Contains("appliqué sans vérification", issues[0].Detail);
        Assert.Contains("la variante par défaut (sûre) est appliquée", issues[1].Detail);
        Assert.Equal(["registry.tweaks[0]", "registry.tweaks[1]"], issues.Select(i => i.Path));
    }

    [Theory]
    [InlineData("Enterprise", "0")]
    [InlineData("Professional", "1")]
    [InlineData("Core", "1")]
    public void Edition_variants_are_selected(string editionId, string expected)
    {
        var context = Install(WithTweaks("test.variant"), info: Edition(editionId));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(expected, Assert.Single(Apply(step).Operations).Data);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Catalog_telemetry_variant_depends_on_the_edition()
    {
        string Level(string editionId)
        {
            var context = Install(WithTweaks("privacy.disable-telemetry"), info: Edition(editionId));
            return Apply(RegistryPlanner.ApplyRegistry(context).Single()).Operations.Single(o => o.Name == "AllowTelemetry").Data!;
        }

        Assert.Equal("0", Level("Enterprise"));
        Assert.Equal("1", Level("Professional"));
    }

    [Fact]
    public void Tweak_flags_raise_warnings()
    {
        var context = Install(WithTweaks("test.ucpd", "test.caveat", "test.risky"));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(3, Apply(step).Operations.Count);
        AssertIssue(context, RegistryIssueCodes.TweakUcpdProtected, IssueSeverity.Warning, "registry.tweaks[0]", "UCPD");
        AssertIssue(context, RegistryIssueCodes.TweakCaveat, IssueSeverity.Warning, "registry.tweaks[1]", "à vérifier après l'installation.");
        AssertIssue(context, RegistryIssueCodes.TweakRisky, IssueSeverity.Warning, "registry.tweaks[2]", "risqué");
    }

    [Fact]
    public void Conflicting_tweaks_are_both_applied_and_the_last_one_wins()
    {
        var context = Install(WithTweaks("test.right", "test.left"));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(["2", "1"], Apply(step).Operations.Select(o => o.Data));
        var issue = AssertIssue(context, RegistryIssueCodes.TweakConflict, IssueSeverity.Warning, "registry.tweaks", "test.left l'emporte");
        Assert.Contains("test.right", issue.Message);
    }

    [Fact]
    public void Every_canonical_tweak_plans_on_windows_11_pro()
    {
        var context = Install(WithTweaks([.. TweakCatalog.CanonicalIds]), info: Edition("Professional"));

        var steps = RegistryPlanner.ApplyRegistry(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var apply = Apply(Assert.Single(steps));
        Assert.All(apply.Operations, o => Assert.StartsWith(@"HKLM\NTLIKE_", o.Key));
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
        Assert.NotEmpty(context.Contributions.UserFirstLogonHooks);
        ScriptChecks.AssertPowerShell40(context.Contributions.UserFirstLogonHooks.Single().PowerShell);
    }

    [Fact]
    public void Reg_files_need_readable_inputs()
    {
        var context = Install(RegFiles(@"D:\Reg\a.reg"));

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        AssertIssue(context, RegistryIssueCodes.RegFileInputsUnavailable, IssueSeverity.Error, "registry.regFiles[0]", @"D:\Reg\a.reg");
    }

    [Fact]
    public void Missing_and_blank_reg_files_are_reported()
    {
        var context = Install(RegFiles(@"D:\Reg\absent.reg", "  "), inputs: new InMemoryPlanInputs());

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        AssertIssue(context, RegistryIssueCodes.RegFileNotFound, IssueSeverity.Error, "registry.regFiles[0]", @"D:\Reg\absent.reg");
        AssertIssue(context, RegistryIssueCodes.RegFileEmpty, IssueSeverity.Warning, "registry.regFiles[1]", "vide");
    }

    [Fact]
    public void Unicode_reg_file_is_translated_to_the_image_hives()
    {
        var content = Reg(
            @"[HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Ntlike]",
            "\"Chemin\"=\"C:\\\\Données\\\\été\"",
            "\"Ancienne\"=-",
            @"[-HKEY_LOCAL_MACHINE\SOFTWARE\Ntlike\Obsolete]",
            @"[HKEY_CURRENT_USER\Control Panel\Desktop]",
            "\"WallpaperStyle\"=\"10\"",
            @"[HKEY_CLASSES_ROOT\MIME\Database\Content Type\text/x-ntlike]",
            "\"Extension\"=\".ntlike\"",
            @"[HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\Ntlike]",
            "\"Start\"=dword:00000004",
            @"[HKEY_USERS\.DEFAULT\Control Panel\Keyboard]",
            "\"InitialKeyboardIndicators\"=\"2\"");
        var context = Install(RegFiles(@"D:\Reg\unicode.reg"), inputs: new InMemoryPlanInputs().AddText(@"D:\Reg\unicode.reg", content, Encoding.Unicode));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal("Registre hors ligne : fichiers .reg", step.Title);
        Assert.Equal(
        [
            (RegistryOperationKind.SetValue, @"HKLM\NTLIKE_SOFTWARE\Policies\Ntlike", @"C:\Données\été"),
            (RegistryOperationKind.DeleteValue, @"HKLM\NTLIKE_SOFTWARE\Policies\Ntlike", null),
            (RegistryOperationKind.DeleteKey, @"HKLM\NTLIKE_SOFTWARE\Ntlike\Obsolete", null),
            (RegistryOperationKind.SetValue, @"HKLM\NTLIKE_DEFAULTUSER\Control Panel\Desktop", "10"),
            (RegistryOperationKind.SetValue, @"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/x-ntlike", ".ntlike"),
            (RegistryOperationKind.SetValue, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Ntlike", "4"),
            (RegistryOperationKind.SetValue, @"HKLM\NTLIKE_DEFAULT\Control Panel\Keyboard", "2"),
        ],
        Apply(step).Operations.Select(o => (o.Kind, o.Key, o.Data)));
        Assert.Equal(4, CommandLines(step.Actions).Count);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Relative_reg_paths_are_resolved_from_the_preset_folder()
    {
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets\Entreprise";
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Presets\Entreprise\reg\relatif.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\A]", "\"A\"=dword:00000001"))
            .AddText(@"D:\Presets\Entreprise\jeton.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\B]", "\"B\"=dword:00000001"));
        var context = Install(RegFiles(@"reg/relatif.reg", @"{preset}\jeton.reg"), inputs: inputs, request: request);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal([@"HKLM\NTLIKE_SOFTWARE\A", @"HKLM\NTLIKE_SOFTWARE\B"], Apply(step).Operations.Select(o => o.Key));
        Assert.Equal(["Fichier relatif.reg", "Fichier jeton.reg"], Apply(step).Operations.Select(o => o.Comment));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Reg_file_with_syntax_errors_is_skipped_entirely()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Reg\casse.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\A]", "\"A\"=dword:00000001", "\"B\"=dword:zz"))
            .AddText(@"D:\Reg\bon.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\C]", "\"C\"=dword:00000001"));
        var context = Install(RegFiles(@"D:\Reg\casse.reg", @"D:\Reg\bon.reg"), inputs: inputs);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\C", Assert.Single(Apply(step).Operations).Key);
        AssertIssue(context, RegistryIssueCodes.RegFileSyntaxError, IssueSeverity.Error, "registry.regFiles[0]", "casse.reg, ligne 5 : ");
    }

    [Fact]
    public void Reg_file_warnings_are_reported_and_the_file_is_applied()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"D:\Reg\w.reg", Reg(@"[HKEY_LOCAL_MACHINE\SOFTWARE\A]", "\"A\"=\"C:\\Windows\"", "\"B\"=hex(5):00,00,00,01"));
        var context = Install(RegFiles(@"D:\Reg\w.reg"), inputs: inputs);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(@"C:\Windows", Assert.Single(Apply(step).Operations).Data);
        var warnings = context.WithCode(RegistryIssueCodes.RegFileWarning);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
        Assert.StartsWith("w.reg, ligne 4 : ", warnings[0].Message);
        Assert.StartsWith("w.reg, ligne 5 : ", warnings[1].Message);
    }

    [Fact]
    public void Reg_file_without_operations_is_reported()
    {
        var context = Install(RegFiles(@"D:\Reg\vide.reg"), inputs: new InMemoryPlanInputs().AddText(@"D:\Reg\vide.reg", Reg("; rien")));

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        AssertIssue(context, RegistryIssueCodes.RegFileEmpty, IssueSeverity.Warning, "registry.regFiles[0]", "vide.reg ne contient aucune clé");
    }

    [Fact]
    public void Ansi_reg_file_is_read_as_windows_1252()
    {
        var bytes = Encoding.Latin1.GetBytes("REGEDIT4\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Ntlike]\r\n\"Nom\"=\"Société été\"\r\n");
        var context = Install(RegFiles(@"D:\Reg\ansi.reg"), inputs: new InMemoryPlanInputs().AddBytes(@"D:\Reg\ansi.reg", bytes));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal("Société été", Assert.Single(Apply(step).Operations).Data);
        AssertIssue(context, RegistryIssueCodes.RegFileAnsiDecoded, IssueSeverity.Info, "registry.regFiles[0]", "Windows-1252");
    }

    [Fact]
    public void Reg_files_may_write_protected_hives_but_not_missing_ones()
    {
        var content = Reg(@"[HKEY_LOCAL_MACHINE\HARDWARE\X]", "\"A\"=dword:00000001", @"[HKEY_LOCAL_MACHINE\SAM\SAM\Domains]", "\"A\"=dword:00000001", @"[-HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft]");
        var context = Install(RegFiles(@"D:\Reg\interdit.reg"), inputs: new InMemoryPlanInputs().AddText(@"D:\Reg\interdit.reg", content));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal([@"HKLM\NTLIKE_SAM\SAM\Domains", @"HKLM\NTLIKE_SOFTWARE\Microsoft"], Apply(step).Operations.Select(o => o.Key).Distinct());
        PlanAssert.HivesAreBalanced([step]);
        AssertIssue(context, RegistryIssueCodes.UnsupportedHive, IssueSeverity.Error, "registry.regFiles[0]", "HARDWARE");
        AssertIssue(context, RegistryIssueCodes.ProtectedHive, IssueSeverity.Warning, "registry.regFiles[0]", "SAM");
        AssertIssue(context, RegistryIssueCodes.EssentialKeyDeleted, IssueSeverity.Warning, "registry.regFiles[0]", "clé essentielle");
    }

    [Fact]
    public void Custom_operations_are_validated_and_translated()
    {
        var preset = new Preset
        {
            Name = "Test",
            Registry = new RegistryOptions
            {
                Operations =
                [
                    new RegistryOperation { Key = @"HKLM\SOFTWARE\X", Name = "Bad", Type = RegistryValueType.DWord, Data = "abc" },
                    RegistryOperation.SetDword(@"HKLM\HARDWARE\Policy", "A", 1),
                    RegistryOperation.SetDword(@"HKLM\SYSTEM\ControlSet001\Control\X", "B", 1),
                    null!,
                    RegistryOperation.SetDword(@"hkey_local_machine/software/y", "C", 1),
                ],
            },
        };
        var context = Install(preset);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal([@"HKLM\NTLIKE_SYSTEM\ControlSet001\Control\X", @"HKLM\NTLIKE_SOFTWARE\y"], Apply(step).Operations.Select(o => o.Key));
        AssertIssue(context, RegistryIssueCodes.InvalidOperation, IssueSeverity.Error, "registry.operations[0]", "Opération de registre invalide");
        AssertIssue(context, RegistryIssueCodes.UnsupportedHive, IssueSeverity.Error, "registry.operations[1]", "HARDWARE");
        AssertIssue(context, RegistryIssueCodes.ExplicitControlSet, IssueSeverity.Info, "registry.operations[2]", "ControlSet001");
    }

    [Theory]
    [InlineData(ServiceStartMode.Boot, "0")]
    [InlineData(ServiceStartMode.System, "1")]
    [InlineData(ServiceStartMode.Automatic, "2")]
    [InlineData(ServiceStartMode.Manual, "3")]
    [InlineData(ServiceStartMode.Disabled, "4")]
    public void Service_start_modes_write_start_and_remove_delayed_autostart(ServiceStartMode mode, string start)
    {
        var operations = RegistryPlanner.BuildServiceOperations("DiagTrack", mode);

        Assert.Equal(
        [
            (RegistryOperationKind.SetValue, "Start", start),
            (RegistryOperationKind.DeleteValue, "DelayedAutostart", null),
        ],
        operations.Select(o => (o.Kind, o.Name!, o.Data)));
        Assert.All(operations, o =>
        {
            Assert.Equal(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", o.Key);
            Assert.True(o.OnlyIfKeyExists);
        });
        Assert.Equal(RegistryValueType.DWord, operations[0].Type);
    }

    [Fact]
    public void Delayed_automatic_start_sets_both_values()
    {
        var operations = RegistryPlanner.BuildServiceOperations("BITS", ServiceStartMode.AutomaticDelayed);

        Assert.Equal([("Start", "2"), ("DelayedAutostart", "1")], operations.Select(o => (o.Name!, o.Data!)));
        Assert.All(operations, o => Assert.True(o.OnlyIfKeyExists));
    }

    [Fact]
    public void Invalid_service_arguments_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => RegistryPlanner.BuildServiceOperations(@"Bad\Name", ServiceStartMode.Disabled));
        Assert.Throws<ArgumentException>(() => RegistryPlanner.BuildServiceOperations(" ", ServiceStartMode.Disabled));
        Assert.Throws<ArgumentException>(() => RegistryPlanner.BuildServiceOperations("DiagTrack", (ServiceStartMode)9));
    }

    [Fact]
    public void Services_are_written_only_if_their_key_exists()
    {
        var context = Install(ServiceChanges(("DiagTrack", ServiceStartMode.Disabled), ("Contoso", ServiceStartMode.Manual)));

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        var operations = Apply(step).Operations;
        Assert.Equal(4, operations.Count);
        Assert.All(operations, o => Assert.True(o.OnlyIfKeyExists));
        Assert.Equal(
        [
            @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack",
            @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack",
            @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Contoso",
            @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Contoso",
        ],
        operations.Select(o => o.Key));
        Assert.Equal("Registre hors ligne : services", step.Title);
        Assert.Equal(["reg.exe load \"HKLM\\NTLIKE_SYSTEM\" \"C:\\NTLike\\Mount\\Install\\Windows\\System32\\config\\SYSTEM\""], CommandLines(step.Actions));
        AssertIssue(context, RegistryIssueCodes.UnknownService, IssueSeverity.Info, "services.changes[1]", "« Contoso »");
        Assert.Single(context.Issues);
    }

    [Fact]
    public void Service_problems_are_reported_with_their_path()
    {
        var preset = ServiceChanges(
            (@"Bad\Name", ServiceStartMode.Disabled),
            ("WSearch", ServiceStartMode.Disabled),
            ("DiagTrack", ServiceStartMode.Boot),
            ("NtlikeDrv", ServiceStartMode.Boot),
            ("diagtrack", ServiceStartMode.Manual),
            ("Contoso", (ServiceStartMode)9));
        preset.Services.Changes.Add(null!);
        var context = Install(preset);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));

        Assert.Equal(
        [
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\WSearch", "4"),
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\NtlikeDrv", "0"),
            (@"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\diagtrack", "3"),
        ],
        Apply(step).Operations.Where(o => o.Name == "Start").Select(o => (o.Key, o.Data!)));
        AssertIssue(context, RegistryIssueCodes.InvalidServiceName, IssueSeverity.Error, "services.changes[0]", @"« Bad\Name »");
        var sensitive = AssertIssue(context, RegistryIssueCodes.SensitiveService, IssueSeverity.Warning, "services.changes[1]", "Recherche Windows");
        Assert.EndsWith("Casse la recherche.", sensitive.Detail);
        AssertIssue(context, RegistryIssueCodes.DuplicateService, IssueSeverity.Warning, "services.changes[2]", "services.changes[4]");
        AssertIssue(context, RegistryIssueCodes.InvalidStartMode, IssueSeverity.Error, "services.changes[5]", "(9)");
        Assert.DoesNotContain(context.Issues, i => i.Code == RegistryIssueCodes.DriverStartMode);
    }

    [Fact]
    public void Boot_start_mode_for_a_win32_service_is_a_warning()
    {
        var context = Install(ServiceChanges(("DiagTrack", ServiceStartMode.System)));

        Assert.Single(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        AssertIssue(context, RegistryIssueCodes.DriverStartMode, IssueSeverity.Warning, "services.changes[0]", "système (System)");
    }

    [Fact]
    public void Oem_information_writes_only_filled_values()
    {
        var operations = RegistryPlanner.BuildOemOperations(new OemInformation
        {
            Manufacturer = " Contoso ",
            Model = "Station 42",
            SupportUrl = "https://support.contoso.example",
            SupportPhone = "  ",
            SupportHours = "9h-18h",
            SupportProvider = "Contoso Services",
            SupportAppUrl = " ",
            LogoPath = @"D:\Oem\logo.bmp",
        });

        Assert.Equal(
        [
            ("Manufacturer", "Contoso"),
            ("Model", "Station 42"),
            ("SupportURL", "https://support.contoso.example"),
            ("SupportHours", "9h-18h"),
            ("SupportProvider", "Contoso Services"),
            ("Logo", RegistryPlanner.OemLogoRuntimePath),
        ],
        operations.Select(o => (o.Name!, o.Data!)));
        Assert.All(operations, o =>
        {
            Assert.Equal(RegistryPlanner.OemInformationKey, o.Key);
            Assert.Equal(RegistryValueType.String, o.Type);
        });
        Assert.Empty(RegistryPlanner.BuildOemOperations(new OemInformation()));
        Assert.Equal("SupportAppURL", Assert.Single(RegistryPlanner.BuildOemOperations(new OemInformation { SupportAppUrl = "contoso-support:" })).Name);
    }

    [Fact]
    public void Start_folders_are_one_value_in_the_order_of_windows()
    {
        var preset = new Preset { Name = "Test", Settings = { StartFolders = [StartFolder.Downloads, StartFolder.Settings, StartFolder.Downloads] } };

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(Install(preset)));

        var operation = Assert.Single(Apply(step).Operations);
        Assert.Equal(("VisiblePlaces", RegistryValueType.Binary), (operation.Name, operation.Type));
        Assert.EndsWith(@"\Software\Microsoft\Windows\CurrentVersion\Start", operation.Key, StringComparison.Ordinal);
        Assert.Equal("86,08,73,52,aa,51,43,42,9f,7b,27,76,58,46,59,d4,2f,b3,67,e3,de,89,55,43,bf,ce,61,f3,7b,18,a9,37", operation.Data);
        Assert.Contains(step.Report, r => r.Name == "Dossiers du menu Démarrer");
    }

    [Theory]
    [InlineData(19045, false)]
    [InlineData(22000, true)]
    [InlineData(null, true)]
    public void Start_folders_need_windows_11(int? build, bool written)
    {
        var context = Install(new Preset { Name = "Test", Settings = { StartFolders = [StartFolder.Network] } }, build: build);

        Assert.Equal(written, RegistryPlanner.ApplyRegistry(context).Any());
        Assert.Equal(written, RegistryPlanner.OnlineOperations(context).Any(o => o.Path == "settings.startFolders"));
        Assert.Equal(!written, context.HasCode(RegistryIssueCodes.StartFoldersUnsupported));
    }

    [Fact]
    public void Return_of_removed_apps_is_blocked_by_the_policy_for_those_it_knows()
    {
        var preset = new Preset
        {
            Name = "Test",
            Components = { BlockAppsReturn = true, RemoveAppx = ["Microsoft.Bing*", "Clipchamp.Clipchamp_*", "Microsoft.Paint*", "Microsoft.WindowsNotepad", "!Microsoft.BingWeather*"] },
            Features = { AddAppx = [new AppxProvisioning { PackagePath = @"D:\Apps\Microsoft.Paint_11.2508.0.0_x64.msixbundle" }] },
        };
        var context = Install(preset, new WimImageInfo { Index = 1, EditionId = "Enterprise", InstallationType = "Client" }, build: 26200);

        var step = Assert.Single(RegistryPlanner.ApplyRegistry(context));

        const string Root = @"\Policies\Microsoft\Windows\Appx\RemoveDefaultMicrosoftStorePackages";
        Assert.Equal(
            [Root, Root + @"\Clipchamp.Clipchamp_yxz26nhyzhsrt", Root + @"\Microsoft.BingNews_8wekyb3d8bbwe", Root + @"\Microsoft.WindowsNotepad_8wekyb3d8bbwe"],
            Apply(step).Operations.Select(o => o.Key[o.Key.IndexOf(@"\Policies", StringComparison.OrdinalIgnoreCase)..]));
        Assert.Equal(["Enabled", "RemovePackage", "RemovePackage", "RemovePackage"], Apply(step).Operations.Select(o => o.Name));
        Assert.All(Apply(step).Operations, o => Assert.Equal((RegistryValueType.DWord, "1"), (o.Type, o.Data)));
        Assert.Contains(step.Report, r => r.Name == "Retour des applications bloqué");
        Assert.Equal(4, RegistryPlanner.OnlineOperations(context).Count(o => o.Path == "components.blockAppsReturn"));
        Assert.Empty(context.Issues);
    }

    /// <summary>
    /// La stratégie refuserait aussi une application que le preset installe, sous son nom, celui d'un catalogue de logiciels, l'identifiant du
    /// Store ou un fichier renommé.
    /// </summary>
    [Theory]
    [InlineData("MSTeams", @"D:\Apps\MSTeams-x64.msix", null, null)]
    [InlineData("MSTeams", null, "Microsoft.Teams", null)]
    [InlineData("MSTeams", null, "XP8BT8DW290MPQ", null)]
    [InlineData("MSTeams", null, null, "microsoft-teams")]
    [InlineData("MSTeams", @"https://exemple.invalid/teamsbootstrapper.exe?canal=1", null, null)]
    [InlineData("Microsoft.WindowsTerminal", null, null, "windows-terminal")]
    [InlineData("Microsoft.WindowsTerminal", null, "microsoft-windows-terminal", null)]
    [InlineData("Microsoft.Paint", @"D:\Apps\Microsoft.Paint_11.2508.0.0_x64.msixbundle", null, null)]
    [InlineData("Microsoft.Paint", @"D:\Apps\dessin.msixbundle", null, null)]
    [InlineData("Microsoft.WindowsNotepad", @"D:\Apps\bloc.msix", null, null)]
    [InlineData(null, @"D:\Apps\Microsoft.PaintStudio_1.0.0.0_x64.msix", "Microsoft.Teams.Classic", null)]
    public void Apps_the_preset_installs_stay_out_of_the_return_policy(string? app, string? file, string? package, string? catalogId)
    {
        string[] removed = ["Microsoft.Paint", "Microsoft.WindowsNotepad", "Microsoft.WindowsTerminal", "MSTeams"];
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\Apps\dessin.msixbundle", TestApp.Package("AppxMetadata/AppxBundleManifest.xml", "Microsoft.Paint"))
            .AddBytes(@"D:\Apps\bloc.msix", TestApp.Package("AppxManifest.xml", "Microsoft.WindowsNotepad"));
        foreach (var (enabled, asSoftware) in new[] { (true, true), (false, true), (true, false), (false, false) })
        {
            var preset = new Preset { Name = "Test", Components = { BlockAppsReturn = true, RemoveAppx = [.. removed] } };
            if (!asSoftware && file is not null)
            {
                preset.Features.AddAppx.Add(new AppxProvisioning { PackagePath = file, Enabled = enabled });
            }
            else
            {
                var kind = package is not null ? SoftwareKind.Winget : file?.Contains(".msix", StringComparison.Ordinal) == true ? SoftwareKind.Msix : SoftwareKind.Exe;
                preset.PostSetup.Software.Add(new SoftwareItem { Name = "Application", Kind = kind, Source = file ?? string.Empty, PackageId = package, CatalogId = catalogId, Enabled = enabled });
            }

            var context = Install(preset, new WimImageInfo { Index = 1, EditionId = "Enterprise", InstallationType = "Client" }, build: 26200, inputs: inputs);

            var families = Apply(Assert.Single(RegistryPlanner.ApplyRegistry(context))).Operations.Skip(1).Select(o => o.Key[(o.Key.LastIndexOf('\\') + 1)..]);
            Assert.Equal(removed.Where(n => !enabled || n != app).Select(n => n + "_8wekyb3d8bbwe"), families);
        }
    }

    /// <summary>Windows lit d'abord le fichier de réponses que cette valeur désigne.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Old_answer_file_named_in_the_registry_is_forgotten(bool remove)
    {
        var preset = new Preset { Name = "Test", Unattend = { RemoveExisting = remove } };

        var steps = RegistryPlanner.ApplyRegistry(Install(preset)).ToList();

        Assert.Equal(remove, steps.Count == 1);
        if (remove)
        {
            var operation = Assert.Single(Apply(steps[0]).Operations);
            Assert.Equal((RegistryOperationKind.DeleteValue, "UnattendFile", true), (operation.Kind, operation.Name, operation.OnlyIfKeyExists));
            Assert.EndsWith(@"SYSTEM\Setup", operation.Key, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(26100, 4484, false, true)]
    [InlineData(26100, 4484, true, false)]
    [InlineData(26100, 8328, false, false)]
    [InlineData(26200, 6584, false, false)]
    public void An_old_24H2_needs_its_update_to_block_the_return_of_apps(int build, int revision, bool updates, bool warned)
    {
        var preset = new Preset { Name = "Test", Components = { BlockAppsReturn = true, RemoveAppx = ["Microsoft.BingNews*"] }, Updates = { Online = { Enabled = updates } } };
        var context = Install(preset, new WimImageInfo { Index = 1, EditionId = "Enterprise", ServicePackBuild = revision }, build: build);

        Assert.Single(RegistryPlanner.ApplyRegistry(context));
        Assert.Equal(warned, context.HasCode(ComponentIssueCodes.AppsReturnUnsupported));
    }

    [Theory]
    [InlineData(22631, "Enterprise", false)]
    [InlineData(26100, "Professional", false)]
    [InlineData(26100, "EducationN", true)]
    [InlineData(26200, null, true)]
    public void Return_of_removed_apps_is_only_blocked_where_windows_reads_the_policy(int build, string? edition, bool written)
    {
        var preset = new Preset { Name = "Test", Components = { BlockAppsReturn = true, RemoveAppx = ["Microsoft.BingNews*"] } };
        var context = Install(preset, new WimImageInfo { Index = 1, EditionId = edition }, build: build);

        Assert.Equal(written, RegistryPlanner.ApplyRegistry(context).Any());
        Assert.Equal(written, RegistryPlanner.OnlineOperations(context).Any());
        Assert.Equal(!written, context.HasCode(ComponentIssueCodes.AppsReturnUnsupported));
    }

    [Fact]
    public void Empty_oem_information_plans_nothing()
    {
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { Oem = new OemInformation { Model = " " } } });

        Assert.Empty(RegistryPlanner.ApplyRegistry(context, Catalog, Services));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Hardware_bypass_without_boot_image_processing_is_reported_once()
    {
        var preset = new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = false, BypassHardwareRequirements = true } };
        var context = Install(preset);

        RegistryPlanner.ApplyRegistry(context, Catalog, Services).ToList();
        RegistryPlanner.ApplyRegistry(context, Catalog, Services).ToList();

        AssertIssue(context, RegistryIssueCodes.HardwareBypassNotApplied, IssueSeverity.Warning, "bootImage.bypassHardwareRequirements", "boot.wim n'est pas traité");
    }

    [Fact]
    public void Hardware_bypass_needs_full_media()
    {
        var preset = new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true, BypassHardwareRequirements = true } };
        var context = Install(preset, request: TestContexts.WimRequest());

        RegistryPlanner.ApplyRegistry(context, Catalog, Services).ToList();

        AssertIssue(context, RegistryIssueCodes.HardwareBypassNotApplied, IssueSeverity.Warning, "bootImage.bypassHardwareRequirements", "la source n'a pas de boot.wim");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Hardware_bypass_needs_the_setup_index(bool processSetup, bool warned)
    {
        var preset = new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true, ProcessSetup = processSetup, BypassHardwareRequirements = true } };
        var install = Install(preset);
        var winpe = TestContexts.Create(preset, kind: ImageTargetKind.BootWinPE);

        RegistryPlanner.ApplyRegistry(install, Catalog, Services).ToList();
        Assert.Empty(RegistryPlanner.ApplyBootImageRegistry(winpe));

        Assert.Equal(warned, install.HasCode(RegistryIssueCodes.HardwareBypassNotApplied));
        Assert.Equal(warned, winpe.HasCode(RegistryIssueCodes.HardwareBypassNotApplied));
        if (warned)
        {
            Assert.Equal(
                Assert.Single(install.Issues).Message,
                Assert.Single(winpe.Issues).Message);
            Assert.Contains("le programme d'installation n'est pas traité", install.Issues[0].Message);
        }
    }

    [Fact]
    public void Lab_config_is_written_into_the_setup_index_of_boot_wim()
    {
        var preset = new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true, BypassHardwareRequirements = true } };
        var context = TestContexts.Create(preset, kind: ImageTargetKind.BootSetup);

        var steps = RegistryPlanner.ApplyBootImageRegistry(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var step = Assert.Single(steps);
        Assert.StartsWith("boot#2:labconfig:", step.Id);
        Assert.Equal(PlanPhase.BootImage, step.Phase);
        Assert.Equal(["reg.exe load \"HKLM\\NTLIKE_PE_SYSTEM\" \"C:\\NTLike\\Mount\\Boot\\Windows\\System32\\config\\SYSTEM\""], CommandLines(step.Actions));
        Assert.Equal(["reg.exe unload \"HKLM\\NTLIKE_PE_SYSTEM\""], CommandLines(step.Finally));
        var apply = Apply(step);
        Assert.Equal(["BypassTPMCheck", "BypassSecureBootCheck", "BypassRAMCheck", "BypassStorageCheck", "BypassCPUCheck"], apply.Operations.Select(o => o.Name));
        Assert.All(apply.Operations, o =>
        {
            Assert.Equal(@"HKLM\NTLIKE_PE_SYSTEM\Setup\LabConfig", o.Key);
            Assert.Equal(RegistryValueType.DWord, o.Type);
            Assert.Equal("1", o.Data);
        });
        Assert.DoesNotContain(apply.Operations, o => o.Key.Contains("MoSetup", StringComparison.OrdinalIgnoreCase));
        AssertIssue(context, RegistryIssueCodes.HardwareBypass, IssueSeverity.Warning, "bootImage.bypassHardwareRequirements", "non pris en charge");
    }

    [Theory]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.Install)]
    public void Lab_config_is_only_written_when_requested(ImageTargetKind kind)
    {
        var context = TestContexts.Create(new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true } }, kind: kind);

        Assert.Empty(RegistryPlanner.ApplyBootImageRegistry(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Lab_config_is_not_written_into_install_images()
    {
        var preset = new Preset { Name = "Test", BootImage = new BootImageOptions { Enabled = true, BypassHardwareRequirements = true } };

        Assert.Empty(RegistryPlanner.ApplyBootImageRegistry(TestContexts.Create(preset, kind: ImageTargetKind.Install)));
        Assert.Empty(RegistryPlanner.ApplyBootImageRegistry(TestContexts.Create(preset, kind: ImageTargetKind.WinRE)));
    }

    [Fact]
    public void Upgrade_bypass_is_a_catalog_tweak_for_the_installed_system()
    {
        var entry = TweakCatalog.Default.Find("system.allow-upgrade-unsupported-hardware");

        Assert.NotNull(entry);
        var operation = Assert.Single(entry.Operations);
        Assert.Equal(@"HKLM\SYSTEM\Setup\MoSetup", operation.Key);
        Assert.Equal("AllowUpgradesWithUnsupportedTPMOrCPU", operation.Name);
        Assert.Equal(RiskLevel.Risky, entry.Risk);
        Assert.StartsWith("Mises à niveau sur place seulement.", entry.Notes);
    }

    [Fact]
    public void Unhide_packages_uses_the_native_action_between_hive_load_and_unload()
    {
        var preset = new Preset { Name = "Test", Components = new ComponentOptions { UnhidePackages = true } };
        var context = Install(preset);

        var steps = RegistryPlanner.UnhidePackages(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var step = Assert.Single(steps);
        Assert.StartsWith("install#1:unhide-packages:", step.Id);
        Assert.Equal(PlanPhase.RemoveComponents, step.Phase);
        Assert.Equal(["reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"C:\\NTLike\\Mount\\Install\\Windows\\System32\\config\\SOFTWARE\""], CommandLines(step.Actions));
        Assert.Equal(["reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\""], CommandLines(step.Finally));
        Assert.Equal(2, step.Actions.Count);
        var action = Assert.IsType<UnhidePackagesAction>(step.Actions[^1]);
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE", action.SoftwareMountKey);
        Assert.Contains("paquets CBS supprimables", action.Description);
        AssertIssue(context, RegistryIssueCodes.UnhidePackagesRisky, IssueSeverity.Warning, "components.unhidePackages", "au risque");
    }

    [Fact]
    public void Unhide_packages_script_is_valid_powershell_51()
    {
        var script = RegistryPlanner.BuildUnhidePackagesScript(@"NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages");

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains(@"'NTLIKE_SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\Packages'", script);
        Assert.Contains("SeBackupPrivilege", script);
        Assert.Contains("SeRestorePrivilege", script);
        Assert.DoesNotContain("{{", script);
        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => RegistryPlanner.BuildUnhidePackagesScript(" "));
    }

    [Fact]
    public void Unhide_packages_is_opt_in()
    {
        var context = Install(new Preset { Name = "Test" });

        Assert.Empty(RegistryPlanner.UnhidePackages(context));
        Assert.Empty(context.Issues);
    }

    private static TweakEntry Tweak(string id, RegistryOperation operation, Action<TweakEntry>? configure = null)
    {
        var entry = new TweakEntry { Id = id, Name = "Réglage de test " + id, Category = "Test", Operations = [operation] };
        configure?.Invoke(entry);
        return entry;
    }

    private static RegistryOperation Value(string name, uint data = 1) => RegistryOperation.SetDword(@"HKLM\SOFTWARE\Ntlike", name, data);

    private static Preset RegFiles(params string[] files) => new() { Name = "Test", Registry = new RegistryOptions { RegFiles = [.. files] } };

    private static Preset ServiceChanges(params (string Name, ServiceStartMode Mode)[] changes) => new()
    {
        Name = "Test",
        Services = new ServiceOptions { Changes = [.. changes.Select(c => new ServiceChange { Name = c.Name, StartMode = c.Mode })] },
    };

    private static string Reg(params string[] lines) =>
        string.Join("\r\n", [RegFileParser.Regedit5Header, string.Empty, .. lines, string.Empty]);

    private static ApplyRegistryAction Apply(PlanStep step) => step.Actions.OfType<ApplyRegistryAction>().Single();

    private static List<string> CommandLines(IEnumerable<PlanAction> actions) =>
        actions.OfType<RunProcessAction>().Select(a => a.FileName + " " + a.Arguments).ToList();

    private static ValidationIssue AssertIssue(PlanContext context, string code, IssueSeverity severity, string path, string? fragment = null)
    {
        var issue = Assert.Single(context.WithCode(code));
        Assert.Equal(severity, issue.Severity);
        Assert.Equal(path, issue.Path);
        if (fragment is not null)
        {
            Assert.Contains(fragment, issue.Message + " " + issue.Detail, StringComparison.OrdinalIgnoreCase);
        }

        Assert.InRange(issue.Message.Length, 1, 120);
        return issue;
    }
}
