using System.Text;
using Ntlike.Core.Domain;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Deployment;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Domain;

/// <summary>Jonction au domaine planifiée par <see cref="DomainPlanner"/>, mode par mode.</summary>
public sealed class DomainPlannerTests
{
    private const string BlobFile = @"D:\Jonction\PC-0001.txt";

    private static Preset PresetWith(DomainJoinOptions domain, Action<UnattendOptions>? unattend = null)
    {
        var preset = new Preset { Name = "Test", Domain = domain };
        preset.Unattend.Enabled = true;
        unattend?.Invoke(preset.Unattend);
        return preset;
    }

    private static DomainJoinOptions PostSetupJoin() => new()
    {
        Mode = DomainJoinMode.PostSetup,
        Domain = "corp.contoso.local",
        Username = "svc-join",
        CredentialDomain = "CORP",
        Password = SecretValue.FromPlain("J0in'Secret!"),
        OrganizationalUnit = "OU=Postes,DC=corp,DC=contoso,DC=local",
        LocalAdministrators = { "Support", @"CORP\Admins poste" },
        RetryCount = 5,
        RetryDelaySeconds = 20,
    };

    [Fact]
    public void Nothing_happens_without_join_or_outside_install_images()
    {
        Assert.Empty(DomainPlanner.ApplyOffline(TestContexts.Create(new Preset { Name = "Vide" })));

        var context = TestContexts.Create(PresetWith(PostSetupJoin()), kind: ImageTargetKind.BootSetup);
        Assert.Empty(DomainPlanner.ApplyOffline(context));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Messages_are_one_short_sentence()
    {
        var issues = new List<ValidationIssue>();
        foreach (var mode in Enum.GetValues<DomainJoinMode>())
        {
            foreach (var method in Enum.GetValues<OfflineBlobMethod>())
            {
                foreach (var name in Enum.GetValues<ComputerNameMode>())
                {
                    foreach (var blob in new[] { null, BlobFile })
                    {
                        foreach (var valid in new[] { true, false })
                        {
                            var domain = new DomainJoinOptions
                            {
                                Mode = mode,
                                BlobMethod = method,
                                OfflineBlobFile = blob,
                                Domain = valid ? "corp.contoso.local" : "corp..local",
                                Username = valid ? "svc-join" : @"CORP\svc-join",
                                Password = valid ? SecretValue.FromPlain("x") : null,
                                OrganizationalUnit = "OU=Postes,DC=autre,DC=local",
                                LocalAdministrators = { @"a\b\c" },
                                RetryCount = valid ? 5 : 0,
                                RetryDelaySeconds = valid ? 20 : -1,
                                RebootAfterJoin = false,
                            };
                            var context = TestContexts.Create(PresetWith(domain, u =>
                            {
                                u.ComputerNameMode = name;
                                u.Enabled = valid;
                                u.CustomAnswerFile = name == ComputerNameMode.Fixed ? @"D:\a.xml" : null;
                            }));
                            _ = DomainPlanner.ApplyOffline(context).ToList();
                            issues.AddRange(context.Issues);
                            issues.AddRange(DomainJoinValidator.Validate(domain, context.Preset.Unattend));
                        }
                    }
                }
            }
        }

        Assert.InRange(issues.Select(i => i.Code).Distinct().Count(), 15, 40);
        Assert.All(issues, i =>
        {
            Assert.InRange(i.Message.Length, 1, 120);
            Assert.DoesNotContain('\n', i.Message);
        });
    }

    // ----- Jonction après l'installation -----

    [Fact]
    public void Post_setup_join_contributes_a_secret_hook_and_requests_a_reboot()
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin()));

        var steps = DomainPlanner.ApplyOffline(context).ToList();
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);

        Assert.Empty(steps);
        Assert.Equal(DomainPlanner.PostSetupJoinLabel, hook.Label);
        Assert.Equal(PostSetupHookStage.Final, hook.Stage);
        Assert.Equal(DomainPlanner.JoinHookOrder, hook.Order);
        Assert.True(hook.ContainsSecret);
        Assert.True(context.Contributions.RebootRequired);
        Assert.Contains("NTL-DOM-019", context.Issues.Select(i => i.Code));
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Post_setup_hook_joins_with_retries_ou_and_local_administrators()
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin()));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        var script = context.Contributions.SetupCompleteHooks.Single().PowerShell;

        ScriptChecks.AssertPowerShell40(script);
        Assert.Contains("$ntlDomainName = 'corp.contoso.local'", script, StringComparison.Ordinal);
        Assert.Contains("$ntlRetryCount = 5", script, StringComparison.Ordinal);
        Assert.Contains("$ntlRetryDelay = 20", script, StringComparison.Ordinal);
        Assert.Contains("Wait-NtlikeNetwork -TimeoutSeconds 300", script, StringComparison.Ordinal);
        Assert.Contains("_ldap._tcp.dc._msdcs.$DomainName", script, StringComparison.Ordinal);
        Assert.DoesNotContain("nltest", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(@"$ntlJoinUser = 'CORP\svc-join'", script, StringComparison.Ordinal);
        Assert.Contains("$ntlJoinSecret.Password = 'J0in''Secret!'\r\n", script, StringComparison.Ordinal);
        Assert.Contains("$ntlJoinParameters['OUPath'] = 'OU=Postes,DC=corp,DC=contoso,DC=local'", script, StringComparison.Ordinal);
        Assert.Contains("Add-Computer @ntlJoinParameters", script, StringComparison.Ordinal);
        Assert.Contains(@"@('corp.contoso.local\Support', 'CORP\Admins poste')", script, StringComparison.Ordinal);
        Assert.Contains("Add-NtlikeAdministrator -Member $ntlMember", script, StringComparison.Ordinal);
        Assert.Contains("Request-NtlikeReboot", script, StringComparison.Ordinal);
        Assert.Contains("throw \"Jonction au domaine", script, StringComparison.Ordinal);
        Assert.DoesNotContain("ConvertTo-SecureString", script, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?i)\bexit\b", script);
        Assert.Single(script.Split('\n'), line => line.Contains("J0in", StringComparison.Ordinal));
        Assert.DoesNotContain(script.Split('\n'), line => line.TrimStart().StartsWith('#') && line.Contains("J0in", StringComparison.Ordinal));
    }

    [Fact]
    public void Post_setup_hook_uses_upn_accounts_as_is_and_can_skip_the_reboot()
    {
        var domain = PostSetupJoin();
        domain.Username = "svc-join@corp.contoso.local";
        domain.RebootAfterJoin = false;
        domain.LocalAdministrators.Clear();
        domain.OrganizationalUnit = null;
        var context = TestContexts.Create(PresetWith(domain));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var script = context.Contributions.SetupCompleteHooks.Single().PowerShell;

        ScriptChecks.AssertPowerShell40(script);
        Assert.Contains("$ntlJoinUser = 'svc-join@corp.contoso.local'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("$ntlJoinParameters['OUPath'] =", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Add-NtlikeAdministrator -Member", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\n    Request-NtlikeReboot", script, StringComparison.Ordinal);
        Assert.False(context.Contributions.RebootRequired);
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-035" && i.Severity == IssueSeverity.Info);
    }

    /// <summary>
    /// Sans nom de repli, le fichier de réponses joindrait le poste sous un nom aléatoire : la post-installation s'en charge, avec le
    /// même compte, et le fichier de réponses ne contient plus rien de la jonction.
    /// </summary>
    [Fact]
    public void A_strict_name_moves_the_join_of_the_answer_file_after_the_installation()
    {
        var domain = PostSetupJoin();
        domain.Mode = DomainJoinMode.Unattend;
        var preset = PresetWith(domain);
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Pattern;
        preset.Unattend.ComputerName = "UC{MAC:12}";

        Assert.Equal(DomainJoinMode.Unattend, DomainPlanner.EffectiveJoin(preset.Unattend, domain).Mode);
        preset.Unattend.ComputerNameFallback = ComputerNameFallback.None;
        preset.Unattend.ComputerNameIgnoredAddresses = ["00:50:B6"];
        var context = TestContexts.Create(preset);
        _ = DomainPlanner.ApplyOffline(context).ToList();

        var hooks = context.Contributions.SetupCompleteHooks;
        Assert.Equal([DomainPlanner.ComputerNameLabel, DomainPlanner.PostSetupJoinLabel], hooks.Select(h => h.Label));
        Assert.All(hooks, h => Assert.Contains("Get-NtlikeComputerNameFromPattern -Pattern 'UC{MAC:12}' -Ignore @('0050B6') -Strict", h.PowerShell, StringComparison.Ordinal));
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-037");
        Assert.DoesNotContain(context.Issues, i => i.Code is "NTL-DOM-014" or "NTL-DOM-020");

        var answer = new UnattendGenerator().Generate(new UnattendRequest { Scenario = UnattendScenario.ImageEmbedded, Options = preset.Unattend, Domain = domain });
        Assert.DoesNotContain("UnattendedJoin", answer, StringComparison.Ordinal);

        // Compte pré-créé : pas de compte de jonction, la post-installation ne peut pas joindre.
        domain.UnsecureJoin = true;
        Assert.Equal(DomainJoinMode.Unattend, DomainPlanner.EffectiveJoin(preset.Unattend, domain).Mode);
    }

    /// <summary>Un nom saisi n'est connu qu'une fois demandé : mêmes règles qu'un modèle sans nom de repli.</summary>
    [Fact]
    public void An_asked_name_moves_the_join_of_the_answer_file_after_the_installation()
    {
        var domain = PostSetupJoin();
        domain.Mode = DomainJoinMode.Unattend;
        var preset = PresetWith(domain, u => (u.ComputerNameMode, u.EmbedInImage) = (ComputerNameMode.Prompt, true));
        var context = TestContexts.Create(preset);
        _ = DomainPlanner.ApplyOffline(context).ToList();

        var hooks = context.Contributions.SetupCompleteHooks;
        Assert.Equal([DomainPlanner.ComputerNameLabel, DomainPlanner.PostSetupJoinLabel], hooks.Select(h => h.Label));
        Assert.All(hooks, h => Assert.Contains("Get-NtlikeAskedName -Root $NtlikeRoot", h.PowerShell, StringComparison.Ordinal));
        Assert.Equal("La jonction est faite après l'installation, sous le nom saisi.", Assert.Single(context.Issues, i => i.Code == "NTL-DOM-037").Message);
        Assert.DoesNotContain(context.Issues, i => i.Code is "NTL-DOM-014" or "NTL-DOM-020");
        Assert.DoesNotContain("UnattendedJoin", UnattendPlanner.EmbedInImage(context).SelectMany(s => s.Actions).OfType<WriteTextFileAction>().Single().Content, StringComparison.Ordinal);

        // Compte pré-créé : pas de compte de jonction, la post-installation ne peut pas joindre.
        domain.UnsecureJoin = true;
        context = TestContexts.Create(preset);
        _ = DomainPlanner.ApplyOffline(context).ToList();
        var warning = Assert.Single(context.Issues, i => i.Code == "NTL-DOM-020");
        Assert.Equal((IssueSeverity.Warning, "Le nom saisi doit être celui du compte créé d'avance."), (warning.Severity, warning.Message));
        Assert.Equal(DomainPlanner.ComputerNameLabel, Assert.Single(context.Contributions.SetupCompleteHooks).Label);
    }

    [Theory]
    [InlineData(DomainJoinMode.None, true)]
    [InlineData(DomainJoinMode.Workgroup, true)]
    [InlineData(DomainJoinMode.Unattend, true)]
    [InlineData(DomainJoinMode.PostSetup, false)]
    public void An_asked_name_is_checked_at_the_first_start(DomainJoinMode mode, bool restarts)
    {
        var domain = PostSetupJoin();
        domain.Mode = mode;
        domain.UnsecureJoin = mode == DomainJoinMode.Unattend;
        domain.Workgroup = "COMPTA";
        domain.RebootAfterJoin = false;
        var context = TestContexts.Create(PresetWith(domain, u => u.ComputerNameMode = ComputerNameMode.Prompt));
        _ = DomainPlanner.ApplyOffline(context).ToList();

        var hook = context.Contributions.SetupCompleteHooks[0];
        Assert.Equal((DomainPlanner.ComputerNameLabel, PostSetupHookStage.Early, DomainPlanner.ComputerNameHookOrder, false), (hook.Label, hook.Stage, hook.Order, hook.ContainsSecret));
        ScriptChecks.AssertPowerShell40(hook.PowerShell);
        Assert.Equal(restarts, hook.PowerShell.Contains("Request-NtlikeReboot", StringComparison.Ordinal));

        // Le nom saisi est le plus souvent déjà en service : pas de redémarrage pour rien.
        Assert.False(context.Contributions.RebootRequired);
    }

    [Fact]
    public void The_check_of_the_account_needs_a_join_after_the_installation()
    {
        var domain = PostSetupJoin();
        domain.CheckExistingAccount = true;
        var context = TestContexts.Create(PresetWith(domain));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        Assert.Contains("Get-NtlikeDomainAccount -Domain", Assert.Single(context.Contributions.SetupCompleteHooks).PowerShell, StringComparison.Ordinal);
        Assert.DoesNotContain(context.Issues, i => i.Code == "NTL-DOM-038");

        domain.Mode = DomainJoinMode.FogClient;
        context = TestContexts.Create(PresetWith(domain));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-038" && i.Severity == IssueSeverity.Warning);
    }

    [Theory]
    [InlineData(ComputerNameMode.Fixed, "PC-0042", "$ntlDesiredName = 'PC-0042'")]
    [InlineData(ComputerNameMode.Pattern, "PC-{SERIAL:6}", "Get-NtlikeComputerNameFromPattern -Pattern 'PC-{SERIAL:6}'")]
    [InlineData(ComputerNameMode.Random, null, null)]
    [InlineData(ComputerNameMode.Prompt, null, "$ntlDesiredName = (Get-NtlikeAskedName -Root $NtlikeRoot).Name")]
    public void Post_setup_hook_renames_consistently_with_the_naming_mode(ComputerNameMode mode, string? name, string? expected)
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin(), u => { u.ComputerNameMode = mode; u.ComputerName = name; }));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var script = context.Contributions.SetupCompleteHooks.Single(h => h.Label == DomainPlanner.PostSetupJoinLabel).PowerShell;

        ScriptChecks.AssertPowerShell40(script);
        Assert.Contains("Options = @('JoinWithNewName', 'AccountCreate')", script, StringComparison.Ordinal);
        if (expected is null)
        {
            // Le poste garde son nom, ou le renommage déjà en attente (repris par JoinWithNewName).
            Assert.DoesNotContain("Rename-Computer", script, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(expected, script, StringComparison.Ordinal);
            Assert.Contains("Rename-Computer -NewName $ntlDesiredName -Force -ErrorAction Stop", script, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("['NewName']", script, StringComparison.Ordinal);
        Assert.Equal(mode == ComputerNameMode.Pattern, script.Contains("function Get-NtlikeComputerNameFromPattern", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ComputerNameMode.Fixed, "SERVER", "NTL-UNATT-010")]
    [InlineData(ComputerNameMode.Fixed, "DC", "NTL-UNATT-010")]
    [InlineData(ComputerNameMode.Fixed, "PC_42", "NTL-UNATT-010")]
    [InlineData(ComputerNameMode.Fixed, " ", "NTL-UNATT-011")]
    [InlineData(ComputerNameMode.Pattern, "PC-{SERIE}", "NTL-UNATT-010")]
    [InlineData(ComputerNameMode.Pattern, null, "NTL-UNATT-010")]
    public void Post_setup_hook_never_joins_with_an_invalid_name(ComputerNameMode mode, string? name, string code)
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin(), u => { u.ComputerNameMode = mode; u.ComputerName = name; }));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var script = context.Contributions.SetupCompleteHooks.Single().PowerShell;

        ScriptChecks.AssertPowerShell40(script);
        Assert.DoesNotContain("Rename-Computer", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-NtlikeComputerNameFromPattern", script, StringComparison.Ordinal);
        Assert.Single(context.Issues, i => i.Code == code && i.Severity == IssueSeverity.Error && i.Path == "unattend.computerName");

        // Le générateur du fichier de réponses signale le même problème : il n'apparaît qu'une fois dans le plan.
        _ = UnattendPlanner.WriteMediaAnswerFile(context).ToList();
        Assert.Single(context.Issues, i => i.Code == code);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, @"D:\Reponses\unattend.xml")]
    public void Post_setup_hook_ignores_the_name_of_an_unused_answer_file(bool enabled, string? customAnswerFile)
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin(), u =>
        {
            u.Enabled = enabled;
            u.CustomAnswerFile = customAnswerFile;
            u.ComputerNameMode = ComputerNameMode.Fixed;
            u.ComputerName = "PC-0042";
        }));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var script = context.Contributions.SetupCompleteHooks.Single().PowerShell;

        Assert.DoesNotContain("PC-0042", script, StringComparison.Ordinal);
        Assert.DoesNotContain("Rename-Computer", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Post_setup_join_without_password_contributes_nothing()
    {
        var domain = PostSetupJoin();
        domain.Password = null;
        var context = TestContexts.Create(PresetWith(domain));

        _ = DomainPlanner.ApplyOffline(context).ToList();

        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-005" && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Post_setup_join_reports_secret_resolution_failures()
    {
        var domain = PostSetupJoin();
        domain.Password = SecretValue.FromEnvironment("NTLIKE_TEST_UNDEFINED_JOIN_PASSWORD_4242");
        var context = TestContexts.Create(PresetWith(domain));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        context.EndEdition();
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 2,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
        });
        _ = DomainPlanner.ApplyOffline(context).ToList();

        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Single(context.Issues, i => i.Code == "NTL-SECRET-001" && i.Severity == IssueSeverity.Error);
    }

    // ----- Jonction hors ligne -----

    private static DomainJoinOptions OfflineJoin(OfflineBlobMethod method) => new()
    {
        Mode = DomainJoinMode.OfflineBlob,
        OfflineBlobFile = BlobFile,
        BlobMethod = method,
        LocalAdministrators = { @"CORP\Support" },
    };

    [Fact]
    public void Request_odj_runs_djoin_on_the_mounted_windows_folder()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(BlobFile, Encoding.Unicode.GetBytes(OfflineDomainBlobTests.SampleBlob + "\0"));
        var context = TestContexts.Create(PresetWith(OfflineJoin(OfflineBlobMethod.RequestOdj), u => { u.ComputerNameMode = ComputerNameMode.Fixed; u.ComputerName = "PC-0001"; }), inputs: inputs);

        var steps = DomainPlanner.ApplyOffline(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(PlanPhase.Domain, Assert.Single(steps).Phase);
        Assert.Equal(
            [@"djoin.exe /requestodj /loadfile D:\Jonction\PC-0001.txt /windowspath C:\NTLike\Mount\Install\Windows"],
            steps.CommandLines());
        Assert.Empty(steps.ActionsOf<CopyAction>());
        Assert.Empty(steps.ActionsOf<WriteTextFileAction>());
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-031" && i.Severity == IssueSeverity.Info);
        Assert.DoesNotContain(context.Issues, i => i.Code == "NTL-DOM-034");

        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(DomainPlanner.LocalAdministratorsLabel, hook.Label);
        Assert.False(hook.ContainsSecret);
        ScriptChecks.AssertPowerShell40(hook.PowerShell);
        Assert.Contains(@"@('CORP\Support')", hook.PowerShell, StringComparison.Ordinal);
    }

    [Fact]
    public void Request_odj_uses_the_djoin_of_the_tool_locator()
    {
        const string djoin = @"C:\Windows\Sysnative\djoin.exe";
        var inputs = new InMemoryPlanInputs().AddBytes(BlobFile, Encoding.Unicode.GetBytes(OfflineDomainBlobTests.SampleBlob + "\0"));
        var context = TestContexts.Create(
            PresetWith(OfflineJoin(OfflineBlobMethod.RequestOdj)),
            tools: new FakeAdkTools { DjoinPath = djoin },
            inputs: inputs);

        var run = Assert.IsType<RunProcessAction>(Assert.Single(Assert.Single(DomainPlanner.ApplyOffline(context)).Actions));

        Assert.Equal(djoin, run.FileName);
    }

    [Fact]
    public void Request_odj_quotes_paths_and_warns_about_non_utf16_blobs()
    {
        const string spaced = @"D:\Jonction hors ligne\PC-0001.txt";
        var domain = OfflineJoin(OfflineBlobMethod.RequestOdj);
        domain.OfflineBlobFile = spaced;
        var inputs = new InMemoryPlanInputs().AddText(spaced, OfflineDomainBlobTests.SampleBlob);
        var context = TestContexts.Create(PresetWith(domain), inputs: inputs);

        var steps = DomainPlanner.ApplyOffline(context).ToList();

        Assert.Equal(
            [@"djoin.exe /requestodj /loadfile ""D:\Jonction hors ligne\PC-0001.txt"" /windowspath C:\NTLike\Mount\Install\Windows"],
            steps.CommandLines());
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-034" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Request_odj_defers_the_check_when_inputs_are_unavailable()
    {
        var context = TestContexts.Create(PresetWith(OfflineJoin(OfflineBlobMethod.RequestOdj)));

        var steps = DomainPlanner.ApplyOffline(context).ToList();

        Assert.Single(steps);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData(false, null, "NTL-DOM-008")]
    [InlineData(true, "QUJD", "NTL-DOM-010")]
    public void Missing_or_invalid_blob_stops_the_offline_join(bool exists, string? content, string code)
    {
        var inputs = new InMemoryPlanInputs();
        if (exists)
        {
            inputs.AddText(BlobFile, content!);
        }

        var context = TestContexts.Create(PresetWith(OfflineJoin(OfflineBlobMethod.RequestOdj)), inputs: inputs);

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        Assert.Contains(context.Issues, i => i.Code == code && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Blob_in_answer_file_is_inserted_by_the_answer_file_planners()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(BlobFile, Encoding.Unicode.GetBytes(OfflineDomainBlobTests.SampleBlob + "\0"));
        var context = TestContexts.Create(PresetWith(OfflineJoin(OfflineBlobMethod.Unattend), u => { u.EmbedInImage = true; u.WriteToMedia = false; }), inputs: inputs);

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        var file = UnattendPlanner.EmbedInImage(context).WrittenFile(@"C:\NTLike\Mount\Install\Windows\Panther\unattend.xml");

        Assert.Contains($"<AccountData>{OfflineDomainBlobTests.SampleBlob}</AccountData>", file.Content, StringComparison.Ordinal);
        Assert.Contains("<Group>Administrators</Group>", file.Content, StringComparison.Ordinal);
        Assert.True(file.Sensitive);
        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Blob_in_answer_file_needs_readable_inputs()
    {
        var context = TestContexts.Create(PresetWith(OfflineJoin(OfflineBlobMethod.Unattend), u => u.EmbedInImage = true));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var file = UnattendPlanner.EmbedInImage(context).WrittenFile(@"C:\NTLike\Mount\Install\Windows\Panther\unattend.xml");

        Assert.Single(context.Issues, i => i.Code == "NTL-DOM-033" && i.Severity == IssueSeverity.Error);
        Assert.DoesNotContain(context.Issues, i => i.Code == "NTL-DOM-026");
        Assert.DoesNotContain("AccountData", file.Content, StringComparison.Ordinal);
    }

    // ----- Fichier de réponses, groupe de travail, FOG -----

    [Fact]
    public void Answer_file_join_without_answer_file_is_reported()
    {
        var domain = new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "corp.contoso.local", Username = "svc-join", Password = SecretValue.FromPlain("x") };

        var none = TestContexts.Create(PresetWith(domain, u => { u.EmbedInImage = false; u.WriteToMedia = false; }));
        _ = DomainPlanner.ApplyOffline(none).ToList();
        var custom = TestContexts.Create(PresetWith(domain, u => u.CustomAnswerFile = @"D:\a.xml"));
        _ = DomainPlanner.ApplyOffline(custom).ToList();
        var generated = TestContexts.Create(PresetWith(domain));
        _ = DomainPlanner.ApplyOffline(generated).ToList();

        Assert.Contains(none.Issues, i => i.Code == "NTL-DOM-013" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(custom.Issues, i => i.Code == "NTL-DOM-029" && i.Severity == IssueSeverity.Warning);
        Assert.DoesNotContain(generated.Issues, i => i.Code is "NTL-DOM-013" or "NTL-DOM-029");
        Assert.Contains(generated.Issues, i => i.Code == "NTL-DOM-014");
    }

    [Fact]
    public void Custom_workgroup_without_answer_file_falls_back_to_post_setup()
    {
        var domain = new DomainJoinOptions { Mode = DomainJoinMode.Workgroup, Workgroup = "COMPTA" };
        var context = TestContexts.Create(PresetWith(domain, u => u.Enabled = false));

        _ = DomainPlanner.ApplyOffline(context).ToList();
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);

        ScriptChecks.AssertPowerShell40(hook.PowerShell);
        Assert.Contains("$ntlWorkgroup = 'COMPTA'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Add-Computer -WorkgroupName $ntlWorkgroup -Force -ErrorAction Stop", hook.PowerShell, StringComparison.Ordinal);
        Assert.True(context.Contributions.RebootRequired);
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-032" && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void Workgroup_in_the_answer_file_or_default_workgroup_needs_no_hook()
    {
        var inFile = TestContexts.Create(PresetWith(new DomainJoinOptions { Mode = DomainJoinMode.Workgroup, Workgroup = "COMPTA" }));
        _ = DomainPlanner.ApplyOffline(inFile).ToList();
        var byDefault = TestContexts.Create(PresetWith(new DomainJoinOptions { Mode = DomainJoinMode.Workgroup }, u => u.Enabled = false));
        _ = DomainPlanner.ApplyOffline(byDefault).ToList();

        Assert.Empty(inFile.Contributions.SetupCompleteHooks);
        Assert.Empty(byDefault.Contributions.SetupCompleteHooks);
        var file = UnattendPlanner.WriteMediaAnswerFile(inFile).WrittenFile(@"C:\NTLike\Media\autounattend.xml");
        Assert.Contains("<JoinWorkgroup>COMPTA</JoinWorkgroup>", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Fog_client_join_is_only_validated()
    {
        var context = TestContexts.Create(PresetWith(new DomainJoinOptions { Mode = DomainJoinMode.FogClient }));

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        Assert.Empty(context.Contributions.SetupCompleteHooks);
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-017" && i.Severity == IssueSeverity.Info);
    }

    /// <summary>Avec l'intégration FOG, le compte du preset va au serveur : il n'est pas ignoré.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fog_client_join_uses_the_account_only_when_the_server_receives_it(bool fog)
    {
        var preset = PresetWith(new DomainJoinOptions { Mode = DomainJoinMode.FogClient, Domain = "corp.contoso.local", Username = "svc-jonction" });
        preset.Deployment.Fog.Enabled = fog;
        var context = TestContexts.Create(preset);

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        Assert.Equal(!fog, context.Issues.Any(i => i.Code == "NTL-DOM-022"));
    }

    // ----- Modèle de nom -----

    [Theory]
    [InlineData(DomainJoinMode.None)]
    [InlineData(DomainJoinMode.Workgroup)]
    public void Name_pattern_is_applied_by_an_early_rename_hook_outside_a_domain(DomainJoinMode mode)
    {
        var domain = new DomainJoinOptions { Mode = mode, Workgroup = "COMPTA" };
        var context = TestContexts.Create(PresetWith(domain, u => { u.ComputerNameMode = ComputerNameMode.Pattern; u.ComputerName = "SALLE-{SERIAL:6}"; }));

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);

        Assert.Equal(DomainPlanner.ComputerNameLabel, hook.Label);
        Assert.Equal(PostSetupHookStage.Early, hook.Stage);
        Assert.Equal(DomainPlanner.ComputerNameHookOrder, hook.Order);
        Assert.False(hook.ContainsSecret);
        Assert.True(context.Contributions.RebootRequired);
        ScriptChecks.AssertPowerShell40(hook.PowerShell);
        Assert.Contains("function Get-NtlikeComputerNameFromPattern", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("$ntlDesiredName = Get-NtlikeComputerNameFromPattern -Pattern 'SALLE-{SERIAL:6}'", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Rename-Computer -NewName $ntlDesiredName -Force -ErrorAction Stop", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("if ($ntlComputerSystem.PartOfDomain) {", hook.PowerShell, StringComparison.Ordinal);
        Assert.Contains("Request-NtlikeReboot", hook.PowerShell, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"(?i)\bexit\b", hook.PowerShell);
    }

    [Fact]
    public void Name_pattern_is_applied_early_before_a_join_and_never_during_an_installation_join()
    {
        void Pattern(UnattendOptions u)
        {
            u.ComputerNameMode = ComputerNameMode.Pattern;
            u.ComputerName = "PC-{RANDOM:4}";
        }

        var postSetup = TestContexts.Create(PresetWith(PostSetupJoin(), Pattern));
        _ = DomainPlanner.ApplyOffline(postSetup).ToList();
        var unattend = TestContexts.Create(PresetWith(
            new DomainJoinOptions { Mode = DomainJoinMode.Unattend, Domain = "corp.contoso.local", Username = "svc-join", Password = SecretValue.FromPlain("x") },
            Pattern));
        _ = DomainPlanner.ApplyOffline(unattend).ToList();
        var fog = TestContexts.Create(PresetWith(new DomainJoinOptions { Mode = DomainJoinMode.FogClient }, Pattern));
        _ = DomainPlanner.ApplyOffline(fog).ToList();

        // Nommé avant les logiciels et les scripts ; la jonction demande elle-même le redémarrage.
        var hooks = postSetup.Contributions.SetupCompleteHooks;
        Assert.Equal([(DomainPlanner.ComputerNameLabel, PostSetupHookStage.Early), (DomainPlanner.PostSetupJoinLabel, PostSetupHookStage.Final)], hooks.Select(h => (h.Label, h.Stage)));
        Assert.DoesNotContain("Request-NtlikeReboot", hooks[0].PowerShell, StringComparison.Ordinal);
        Assert.False(hooks[0].ContainsSecret);
        Assert.Empty(unattend.Contributions.SetupCompleteHooks);
        Assert.Contains(unattend.Issues, i => i.Code == "NTL-DOM-020" && i.Severity == IssueSeverity.Warning);
        Assert.Empty(fog.Contributions.SetupCompleteHooks);
        Assert.Contains(fog.Issues, i => i.Code == "NTL-DOM-027");
    }

    [Fact]
    public void Name_pattern_hook_needs_a_valid_pattern_and_the_generated_answer_file()
    {
        var invalid = TestContexts.Create(PresetWith(new DomainJoinOptions(), u => { u.ComputerNameMode = ComputerNameMode.Pattern; u.ComputerName = "PC-{SERIE}"; }));
        _ = DomainPlanner.ApplyOffline(invalid).ToList();
        var custom = TestContexts.Create(PresetWith(new DomainJoinOptions(), u =>
        {
            u.ComputerNameMode = ComputerNameMode.Pattern;
            u.ComputerName = "PC-{RANDOM}";
            u.CustomAnswerFile = @"D:\a.xml";
        }));
        _ = DomainPlanner.ApplyOffline(custom).ToList();
        var disabled = TestContexts.Create(PresetWith(new DomainJoinOptions(), u =>
        {
            u.Enabled = false;
            u.ComputerNameMode = ComputerNameMode.Pattern;
            u.ComputerName = "PC-{RANDOM}";
        }));
        _ = DomainPlanner.ApplyOffline(disabled).ToList();

        Assert.Empty(invalid.Contributions.SetupCompleteHooks);
        Assert.Single(invalid.Issues, i => i.Code == "NTL-UNATT-010" && i.Severity == IssueSeverity.Error);
        Assert.Empty(custom.Contributions.SetupCompleteHooks);
        Assert.Empty(disabled.Contributions.SetupCompleteHooks);

        // Le générateur signale le même problème : il n'apparaît qu'une fois dans le plan.
        _ = UnattendPlanner.WriteMediaAnswerFile(invalid).ToList();
        Assert.Single(invalid.Issues, i => i.Code == "NTL-UNATT-010");
    }

    [Fact]
    public void Unknown_mode_is_an_error()
    {
        var context = TestContexts.Create(PresetWith(new DomainJoinOptions { Mode = (DomainJoinMode)99 }));

        Assert.Empty(DomainPlanner.ApplyOffline(context));
        Assert.Contains(context.Issues, i => i.Code == "NTL-DOM-036" && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Issues_are_reported_once_for_several_editions()
    {
        var context = TestContexts.Create(PresetWith(PostSetupJoin()));
        _ = DomainPlanner.ApplyOffline(context).ToList();
        context.EndEdition();
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 2,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
        });
        _ = DomainPlanner.ApplyOffline(context).ToList();

        Assert.Single(context.Issues, i => i.Code == "NTL-DOM-019");
        Assert.Single(context.Contributions.SetupCompleteHooks);
    }
}
