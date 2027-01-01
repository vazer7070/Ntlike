using System.Text;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Placement des fichiers de réponses par <see cref="UnattendPlanner"/>.</summary>
public sealed class UnattendPlannerTests
{
    private const string PantherFile = @"C:\NTLike\Mount\Install\Windows\Panther\unattend.xml";
    private const string MediaFile = @"C:\NTLike\Media\autounattend.xml";

    private static Preset PresetWith(Action<UnattendOptions>? configure = null, Action<Preset>? preset = null)
    {
        var result = new Preset { Name = "Test" };
        result.Unattend.Enabled = true;
        configure?.Invoke(result.Unattend);
        preset?.Invoke(result);
        return result;
    }

    // ----- Fichier intégré à l'image -----

    [Fact]
    public void Embedded_file_is_written_to_panther_as_ascii_and_sensitive_when_it_holds_a_secret()
    {
        var preset = PresetWith(u =>
        {
            u.EmbedInImage = true;
            u.WriteToMedia = false;
            u.LocalAccounts.Add(new LocalAccount { Name = "itadmin", Password = SecretValue.FromPlain("P@ss") });
        });
        var context = TestContexts.Create(preset);

        var steps = UnattendPlanner.EmbedInImage(context).ToList();
        var file = steps.WrittenFile(PantherFile);

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Single(steps);
        Assert.Equal(PlanPhase.Unattend, steps[0].Phase);
        Assert.StartsWith("install#1:unattend.embed:", steps[0].Id, StringComparison.Ordinal);
        Assert.Equal(TextFileEncoding.Utf8, file.Encoding);
        Assert.True(file.Sensitive);
        Assert.True(file.Overwrite);
        Assert.All(Encoding.UTF8.GetBytes(file.Content), b => Assert.True(b < 0x80));
        Assert.Contains("<settings pass=\"specialize\">", file.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("pass=\"windowsPE\"", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Embedded_file_without_secret_is_not_sensitive_and_receives_the_edition_contributions()
    {
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.WriteToMedia = false; }));
        context.Contributions.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo fog" });
        context.Contributions.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo logon" });

        var file = UnattendPlanner.EmbedInImage(context).WrittenFile(PantherFile);

        Assert.False(file.Sensitive);
        Assert.Contains("<Path>cmd.exe /c echo fog</Path>", file.Content, StringComparison.Ordinal);
        Assert.Contains("<CommandLine>cmd.exe /c echo logon</CommandLine>", file.Content, StringComparison.Ordinal);
    }

    /// <summary>Windows lit <c>Panther\Unattend</c> avant <c>Panther</c> : un ancien fichier y passerait avant le nouveau.</summary>
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 6)]
    [InlineData(true, true, 6)]
    public void Old_answer_files_never_win_over_the_new_one(bool embed, bool remove, int deleted)
    {
        var preset = PresetWith(u => { u.EmbedInImage = embed; u.RemoveExisting = remove; u.Enabled = embed; });
        var context = TestContexts.Create(preset);

        var steps = UnattendPlanner.RemoveExisting(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var paths = steps.SelectMany(s => s.Actions).Cast<DeletePathAction>().Select(a => a.Path).ToList();
        Assert.Equal(deleted, paths.Count);
        Assert.Equal(deleted > 0, paths.Contains(@"C:\NTLike\Mount\Install\Windows\Panther\Unattend\unattend.xml"));
        Assert.Equal(remove, paths.Contains(@"C:\NTLike\Mount\Install\Windows\System32\Sysprep\unattend.xml"));
        Assert.Equal(remove, paths.Contains(@"C:\NTLike\Mount\Install\autounattend.xml"));
        if (embed || remove)
        {
            var plan = new PlanBuilder().Build(preset, TestContexts.IsoRequest(6));
            var all = plan.Steps.Select(s => s.Id).ToList();
            Assert.True(!embed || all.FindIndex(i => i.Contains(":unattend.remove:", StringComparison.Ordinal)) < all.FindIndex(i => i.Contains(":unattend.embed:", StringComparison.Ordinal)));
        }

        Assert.Empty(UnattendPlanner.RemoveExisting(TestContexts.Create(preset, kind: ImageTargetKind.WinRE)));
    }

    [Theory]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.WinRE)]
    public void Nothing_is_embedded_in_boot_or_recovery_images(ImageTargetKind kind)
    {
        var context = TestContexts.Create(PresetWith(u => u.EmbedInImage = true), kind: kind);

        Assert.Empty(UnattendPlanner.EmbedInImage(context));
    }

    [Fact]
    public void Nothing_is_embedded_when_disabled_or_without_target()
    {
        Assert.Empty(UnattendPlanner.EmbedInImage(TestContexts.Create(PresetWith(u => u.EmbedInImage = false))));
        Assert.Empty(UnattendPlanner.EmbedInImage(TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.Enabled = false; }))));
        Assert.Empty(UnattendPlanner.EmbedInImage(TestContexts.Create(PresetWith(u => u.EmbedInImage = true), kind: null)));
        Assert.Empty(UnattendPlanner.WriteMediaAnswerFile(TestContexts.Create(new Preset { Name = "Vide" }, kind: null)));
    }

    [Fact]
    public void Embedding_and_media_together_is_reported_once()
    {
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.WriteToMedia = true; }));

        _ = UnattendPlanner.EmbedInImage(context).ToList();
        _ = UnattendPlanner.EmbedInImage(context).ToList();

        Assert.Single(context.Issues, i => i.Code == "NTL-UNATT-070" && i.Severity == IssueSeverity.Warning);
    }

    // ----- autounattend.xml du support -----

    [Fact]
    public void Media_file_is_written_at_the_media_root_with_all_passes()
    {
        var preset = PresetWith(u =>
        {
            u.DiskLayout = DiskLayoutKind.UefiGpt;
            u.BypassHardwareRequirements = true;
        });
        var context = TestContexts.Create(preset, TestContexts.IsoRequest(6), kind: null);

        var steps = UnattendPlanner.WriteMediaAnswerFile(context).ToList();
        var file = steps.WrittenFile(MediaFile);

        PlanAssert.WellFormed(steps, context.Issues);
        Assert.Equal(PlanPhase.Media, steps[0].Phase);
        Assert.StartsWith("global:unattend.media:", steps[0].Id, StringComparison.Ordinal);
        Assert.Contains("<settings pass=\"windowsPE\">", file.Content, StringComparison.Ordinal);
        Assert.Contains("BypassTPMCheck", file.Content, StringComparison.Ordinal);
        Assert.Contains("<Key>/IMAGE/INDEX</Key>", file.Content, StringComparison.Ordinal);
        Assert.Contains("<Value>6</Value>", file.Content, StringComparison.Ordinal);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-034" && i.Severity == IssueSeverity.Info);
        Assert.False(file.Sensitive);
    }

    [Fact]
    public void Wim_source_writes_the_media_file_to_the_output_folder()
    {
        var context = TestContexts.Create(PresetWith(), TestContexts.WimRequest(indexes: 1), kind: null);

        var file = UnattendPlanner.WriteMediaAnswerFile(context).WrittenFile(@"C:\NTLike\Output\autounattend.xml");

        Assert.NotNull(file);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-071" && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void Media_file_uses_the_last_install_edition_contributions_even_after_boot_images()
    {
        var context = TestContexts.Create(PresetWith(), TestContexts.IsoRequest(6), index: 6);
        context.Contributions.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo edition" });
        context.Contributions.WinPECommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo winpe" });
        context.EndEdition();
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.BootSetup,
            ImageFile = context.Layout.BootWim,
            Index = 2,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.BootSetup),
        });
        context.EndEdition();

        var file = UnattendPlanner.WriteMediaAnswerFile(context).WrittenFile(MediaFile);

        Assert.Contains("<Path>cmd.exe /c echo edition</Path>", file.Content, StringComparison.Ordinal);
        Assert.Contains("<Path>cmd.exe /c echo winpe</Path>", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_file_with_domain_join_is_sensitive()
    {
        var preset = PresetWith(preset: p => p.Domain = UnattendTestData.ReferenceDomain());
        var context = TestContexts.Create(preset, kind: null);

        var file = UnattendPlanner.WriteMediaAnswerFile(context).WrittenFile(MediaFile);

        Assert.True(file.Sensitive);
        Assert.Contains("<JoinDomain>corp.contoso.local</JoinDomain>", file.Content, StringComparison.Ordinal);
    }

    // ----- Sélection de l'édition -----

    /// <summary>Support de six éditions (numérotées sans trou, comme dans un vrai install.wim).</summary>
    private static BuildRequest MultiEditionRequest(params int[] indexes)
    {
        var request = TestContexts.IsoRequest(indexes);
        request.KnownImages =
        [
            Rename(TestContexts.Windows11Pro(1, 26200), "Windows 11 Famille", "Core"),
            Rename(TestContexts.Windows11Pro(2, 26200), "Windows 11 Famille N", "CoreN"),
            Rename(TestContexts.Windows11Pro(3, 26200), "Windows 11 Éducation", "Education"),
            Rename(TestContexts.Windows11Pro(4, 26200), "Windows 11 Éducation N", "EducationN"),
            Rename(TestContexts.Windows11Pro(5, 26200), "Windows 11 Professionnel Éducation", "ProfessionalEducation"),
            TestContexts.Windows11Pro(6, 26200),
        ];
        return request;
    }

    private static WimImageInfo Rename(WimImageInfo image, string name, string editionId) => new()
    {
        Index = image.Index,
        Name = name,
        Description = name,
        Architecture = image.Architecture,
        Version = image.Version,
        Build = image.Build,
        EditionId = editionId,
        InstallationType = image.InstallationType,
        ProductType = image.ProductType,
        Languages = image.Languages,
        DefaultLanguage = image.DefaultLanguage,
    };

    [Fact]
    public void Edition_index_is_recomputed_when_other_editions_are_removed()
    {
        var preset = PresetWith(u => u.EditionIndex = 6, p => p.Output.RemoveOtherEditions = true);
        var context = TestContexts.Create(preset, MultiEditionRequest(3, 6), kind: null);

        var selection = UnattendPlanner.SelectMediaEdition(context);

        Assert.Equal(2, selection.FinalIndex);
        Assert.Equal(6, selection.SourceIndex);
        Assert.Equal("Professional", selection.Info?.EditionId);
    }

    [Fact]
    public void Edition_index_is_kept_when_editions_are_not_removed()
    {
        var context = TestContexts.Create(PresetWith(u => u.EditionIndex = 6), MultiEditionRequest(3, 6), kind: null);

        Assert.Equal(6, UnattendPlanner.SelectMediaEdition(context).FinalIndex);
    }

    [Fact]
    public void Unprocessed_edition_is_an_error_when_it_will_be_removed()
    {
        var preset = PresetWith(u => u.EditionIndex = 1, p => p.Output.RemoveOtherEditions = true);
        var context = TestContexts.Create(preset, MultiEditionRequest(6), kind: null);

        var selection = UnattendPlanner.SelectMediaEdition(context);
        var file = UnattendPlanner.WriteMediaAnswerFile(context).WrittenFile(MediaFile);

        Assert.Null(selection.FinalIndex);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-032" && i.Severity == IssueSeverity.Error);
        Assert.DoesNotContain("/IMAGE/INDEX", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Unprocessed_edition_is_a_warning_when_it_is_kept()
    {
        var context = TestContexts.Create(PresetWith(u => u.EditionIndex = 1), MultiEditionRequest(6), kind: null);

        var selection = UnattendPlanner.SelectMediaEdition(context);

        Assert.Equal(1, selection.FinalIndex);
        Assert.Equal("Core", selection.Info?.EditionId);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-032" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Edition_name_matches_the_renamed_or_original_name()
    {
        var renamed = PresetWith(u => u.EditionName = "Poste élève", p => p.Output.Renames.Add(new EditionRename { Index = 3, Name = "Poste élève" }));
        var original = PresetWith(u => u.EditionName = "windows 11 pro");

        Assert.Equal(3, UnattendPlanner.SelectMediaEdition(TestContexts.Create(renamed, MultiEditionRequest(3, 6), kind: null)).FinalIndex);
        Assert.Equal(6, UnattendPlanner.SelectMediaEdition(TestContexts.Create(original, MultiEditionRequest(3, 6), kind: null)).FinalIndex);
    }

    [Theory]
    [InlineData(CompressionKind.Maximum, false)]
    [InlineData(CompressionKind.Recovery, false)]
    [InlineData(CompressionKind.Maximum, true)]
    public void Final_index_is_the_one_of_the_image_module_for_every_output_format(CompressionKind compression, bool split)
    {
        foreach (var removeOthers in new[] { false, true })
        {
            var preset = PresetWith(u => u.EditionName = "Poste élève", p =>
            {
                p.Output.Compression = compression;
                p.Output.SplitImage = split;
                p.Output.RemoveOtherEditions = removeOthers;
                p.Output.Renames.Add(new EditionRename { Index = 6, Name = "Poste élève" });
            });
            var context = TestContexts.Create(preset, MultiEditionRequest(6, 3), kind: null);

            var selection = UnattendPlanner.SelectMediaEdition(context);

            Assert.Equal(ImagePlanner.DescribeFinalInstallImage(context).FinalIndexOf(6), selection.FinalIndex);
            Assert.Equal(removeOthers ? 2 : 6, selection.FinalIndex);
            Assert.Equal(6, selection.SourceIndex);
        }
    }

    [Fact]
    public void Last_rename_of_an_edition_gives_its_final_name()
    {
        // Le module Image applique le dernier renommage d'un même index : c'est ce nom que porte l'image finale.
        var preset = PresetWith(u => u.EditionName = "Poste enseignant", p =>
        {
            p.Output.Renames.Add(new EditionRename { Index = 3, Name = "Poste élève" });
            p.Output.Renames.Add(new EditionRename { Index = 3, Name = "Poste enseignant" });
        });

        Assert.Equal(3, UnattendPlanner.SelectMediaEdition(TestContexts.Create(preset, MultiEditionRequest(3, 6), kind: null)).FinalIndex);
        preset.Unattend.EditionName = "Poste élève";
        Assert.Null(UnattendPlanner.SelectMediaEdition(TestContexts.Create(preset, MultiEditionRequest(3, 6), kind: null)).FinalIndex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Index_beyond_the_editions_of_the_image_leaves_the_choice_to_setup(bool removeOthers)
    {
        var preset = PresetWith(u => u.EditionIndex = 9, p => p.Output.RemoveOtherEditions = removeOthers);
        var context = TestContexts.Create(preset, MultiEditionRequest(6), kind: null);

        Assert.Null(UnattendPlanner.SelectMediaEdition(context).FinalIndex);
        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-UNATT-033");
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Equal("L'image n'a pas d'édition n° 9 : l'installation demandera l'édition.", issue.Message);
        Assert.Equal("Éditions : 1, 2, 3, 4, 5, 6.", issue.Detail);
    }

    [Fact]
    public void Unknown_edition_name_leaves_the_choice_to_setup()
    {
        var context = TestContexts.Create(PresetWith(u => u.EditionName = "Windows 11 Entreprise"), MultiEditionRequest(6), kind: null);

        Assert.Null(UnattendPlanner.SelectMediaEdition(context).FinalIndex);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-033" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Several_processed_editions_without_selection_leave_the_choice_to_setup()
    {
        var context = TestContexts.Create(PresetWith(), MultiEditionRequest(3, 6), kind: null);

        Assert.Null(UnattendPlanner.SelectMediaEdition(context).FinalIndex);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-034" && i.Severity == IssueSeverity.Info);
    }

    [Fact]
    public void Unknown_source_without_index_is_not_guessed()
    {
        var context = TestContexts.Create(PresetWith(), TestContexts.IsoRequest(), kind: null);

        Assert.Null(UnattendPlanner.SelectMediaEdition(context).FinalIndex);
    }

    [Fact]
    public void Selected_server_edition_gets_its_kms_client_key_in_the_media_file()
    {
        var request = TestContexts.IsoRequest(2);
        request.KnownImages =
        [
            new WimImageInfo { Index = 1, Name = "Windows Server 2025 SERVERSTANDARDCORE", Architecture = ImageArchitecture.Amd64, Build = 26100, EditionId = "ServerStandard", InstallationType = "Server Core" },
            new WimImageInfo { Index = 2, Name = "Windows Server 2025 SERVERSTANDARD", Architecture = ImageArchitecture.Amd64, Build = 26100, EditionId = "ServerStandard", InstallationType = "Server" },
        ];
        var context = TestContexts.Create(PresetWith(), request, kind: null);

        var file = UnattendPlanner.WriteMediaAnswerFile(context).WrittenFile(MediaFile);

        Assert.Contains("<Key>TVRH6-WHNXV-R9WG3-9XRFY-MY832</Key>", file.Content, StringComparison.Ordinal);
        Assert.Contains("<Value>2</Value>", file.Content, StringComparison.Ordinal);
    }

    // ----- Fichier personnalisé -----

    private const string CustomFile = @"D:\Presets\mon-unattend.xml";

    private const string ValidCustomXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" />
          </settings>
        </unattend>
        """;

    [Fact]
    public void Valid_custom_file_is_copied_into_the_image()
    {
        var inputs = new InMemoryPlanInputs().AddText(CustomFile, ValidCustomXml);
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.WriteToMedia = false; u.CustomAnswerFile = CustomFile; }), inputs: inputs);

        var steps = UnattendPlanner.EmbedInImage(context).ToList();

        Assert.Equal(
            [new CreateDirectoryAction(@"C:\NTLike\Mount\Install\Windows\Panther"), new CopyAction(CustomFile, PantherFile) { Recurse = false }],
            steps.Single().Actions);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-004" && i.Severity == IssueSeverity.Info);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData("<UserAccounts><AdministratorPassword><Value>x</Value></AdministratorPassword></UserAccounts>", true)]
    [InlineData("<Identification><MachinePassword>x</MachinePassword></Identification>", true)]
    [InlineData("<ProductKey>ABCDE-FGHIJ-KLMNO-PQRST-UVWXY</ProductKey>", true)]
    [InlineData("<ComputerName>PC-01</ComputerName>", false)]
    public void Custom_file_with_secrets_is_copied_as_sensitive(string element, bool sensitive)
    {
        // UTF-16 avec BOM : encodage écrit par certains éditeurs.
        var xml = "<?xml version=\"1.0\" encoding=\"utf-16\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\">" + element + "</settings></unattend>";
        var inputs = new InMemoryPlanInputs().AddBytes(CustomFile, [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)]);
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.CustomAnswerFile = CustomFile; }), inputs: inputs);

        var embedded = Assert.Single(UnattendPlanner.EmbedInImage(context).ActionsOf<CopyAction>());
        var media = Assert.Single(UnattendPlanner.WriteMediaAnswerFile(context).ActionsOf<CopyAction>());

        Assert.Equal(sensitive, embedded.Sensitive);
        Assert.Equal(sensitive, media.Sensitive);
        Assert.DoesNotContain(context.Issues, i => i.Severity == IssueSeverity.Error);
    }

    [Theory]
    [InlineData("Microsoft-Windows-CodeIntegrity", "1", true)]
    [InlineData("Microsoft-Windows-CodeIntegrity", "0", false)]
    [InlineData("Microsoft-Windows-Shell-Setup", "1", false)]
    public void Custom_file_that_turns_s_mode_on_is_reported(string component, string value, bool reported)
    {
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"offlineServicing\"><component name=\"{component}\"><SkuPolicyRequired>{value}</SkuPolicyRequired></component></settings></unattend>";
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.CustomAnswerFile = CustomFile; }), inputs: new InMemoryPlanInputs().AddText(CustomFile, xml));

        Assert.NotEmpty(UnattendPlanner.EmbedInImage(context));

        Assert.Equal(reported, context.Issues.Any(i => i.Code == "NTL-UNATT-182"));
        Assert.Equal(reported, SMode.IsRequiredBy(xml));
        Assert.False(SMode.IsRequiredBy(xml[..^5]));
    }

    [Fact]
    public void Custom_file_that_cannot_be_read_while_planning_is_copied_as_sensitive()
    {
        var context = TestContexts.Create(PresetWith(u => { u.EmbedInImage = true; u.CustomAnswerFile = CustomFile; }));

        Assert.True(Assert.Single(UnattendPlanner.EmbedInImage(context).ActionsOf<CopyAction>()).Sensitive);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-003");
    }

    [Fact]
    public void Custom_media_file_without_windowsPE_pass_is_reported()
    {
        var inputs = new InMemoryPlanInputs().AddText(@"C:\NTLike\answer.xml", ValidCustomXml);
        var context = TestContexts.Create(PresetWith(u => u.CustomAnswerFile = @"{workspace}\answer.xml"), inputs: inputs, kind: null);

        var steps = UnattendPlanner.WriteMediaAnswerFile(context).ToList();

        Assert.Equal(new CopyAction(@"C:\NTLike\answer.xml", MediaFile) { Recurse = false }, steps.ActionsOf<CopyAction>().Single());
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-005" && i.Severity == IssueSeverity.Warning);
    }

    [Theory]
    [InlineData("<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings>", "mal formé")]
    [InlineData("<unattend><settings pass=\"oobeSystem\" /></unattend>", "racine")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE unattend [<!ENTITY x \"y\">]><unattend xmlns=\"urn:schemas-microsoft-com:unattend\">&x;</unattend>", "mal formé")]
    public void Invalid_custom_file_is_an_error_and_not_copied(string content, string reason)
    {
        var inputs = new InMemoryPlanInputs().AddText(CustomFile, content);
        var context = TestContexts.Create(PresetWith(u => u.CustomAnswerFile = CustomFile), inputs: inputs, kind: null);

        Assert.Empty(UnattendPlanner.WriteMediaAnswerFile(context));
        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-UNATT-002");
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Contains(reason, issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_custom_file_is_an_error()
    {
        var context = TestContexts.Create(PresetWith(u => u.CustomAnswerFile = CustomFile), inputs: new InMemoryPlanInputs(), kind: null);

        Assert.Empty(UnattendPlanner.WriteMediaAnswerFile(context));
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-001" && i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Custom_file_is_copied_unchecked_when_inputs_are_unavailable()
    {
        var context = TestContexts.Create(PresetWith(u => u.CustomAnswerFile = CustomFile), kind: null);
        context.LastEditionContributionsForTest(c => c.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo" }));

        var steps = UnattendPlanner.WriteMediaAnswerFile(context).ToList();

        Assert.Single(steps.ActionsOf<CopyAction>());
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-003" && i.Severity == IssueSeverity.Warning);
        Assert.Contains(context.Issues, i => i.Code == "NTL-UNATT-004" && i.Severity == IssueSeverity.Warning);
    }

    [Fact]
    public void Custom_file_check_reports_the_windowsPE_pass()
    {
        Assert.Null(UnattendPlanner.CheckCustomAnswerFile(Encoding.UTF8.GetBytes(ValidCustomXml), out var withoutPE));
        Assert.False(withoutPE);
        Assert.Null(UnattendPlanner.CheckCustomAnswerFile(
            UnattendTestData.Generate(UnattendScenario.MediaInstall).GetBytes(),
            out var withPE));
        Assert.True(withPE);
        Assert.Null(UnattendPlanner.CheckCustomAnswerFile(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(ValidCustomXml.Replace("utf-8", "utf-16"))).ToArray(), out _));
    }

    // ----- Plan complet -----

    [Fact]
    public void Plan_builder_writes_one_panther_file_per_edition_and_one_media_file()
    {
        var preset = PresetWith(u => { u.EmbedInImage = true; u.WriteToMedia = true; });
        var plan = new PlanBuilder().Build(preset, MultiEditionRequest(3, 6));

        var files = plan.Steps.ActionsOf<WriteTextFileAction>().Where(a => a.Path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !a.Path.EndsWith(@"\Launch.xml", StringComparison.Ordinal)).Select(a => a.Path).ToList();

        Assert.Equal([PantherFile, PantherFile, MediaFile], files);
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Code.StartsWith("NTL-UNATT", StringComparison.Ordinal));
    }
}

/// <summary>Aide de test : contributions de la « dernière édition » sans passer par le planificateur complet.</summary>
internal static class PlanContextTestExtensions
{
    public static void LastEditionContributionsForTest(this PlanContext context, Action<PlanContributions> configure)
    {
        context.BeginEdition(new ImageTarget
        {
            Kind = ImageTargetKind.Install,
            ImageFile = context.InstallImagePath,
            Index = 1,
            MountDirectory = context.Layout.MountDirectoryFor(ImageTargetKind.Install),
        });
        configure(context.Contributions);
        context.EndEdition();
    }
}
