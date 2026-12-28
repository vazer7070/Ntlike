using System.Buffers.Binary;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;
using static Ntlike.Core.Tests.Registry.RegistryTestSupport;

namespace Ntlike.Core.Tests.Files;

public class FilesPlannerTests
{
    private const string ShellDirectory = Mount + @"\Users\Default\AppData\Local\Microsoft\Windows\Shell";

    [Fact]
    public void Oem_folders_at_the_drive_root_keep_their_dollar_prefix()
    {
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\$$\System32\config\SOFTWARE", [1])
            .AddBytes(@"D:\$1\Outils\a.exe", [2]);
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\" } }, inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal([@"copy D:\$$ -> " + Mount + @"\Windows", @"copy D:\$1 -> " + Mount], Describe(step));
        AssertIssue(context, RegistryIssueCodes.FileDestinationCritical, IssueSeverity.Warning, "settings.oemFolder", @"Windows\System32\config\SOFTWARE");
    }

    [Fact]
    public void Copy_from_a_drive_root_checks_the_destination_of_each_file()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Application Data\Contoso\a.ini", [1]);
        var context = Install(Copies(new FileCopy { Source = @"D:\", Destination = "ProgramData" }), inputs: inputs);

        Assert.Empty(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileDestinationInvalid, IssueSeverity.Error, "settings.files[0]", @"ProgramData\Contoso\a.ini");
    }

    [Fact]
    public void Nothing_is_planned_without_file_settings()
    {
        var context = Install(new Preset { Name = "Test" });

        Assert.Empty(FilesPlanner.CopyFiles(context));
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup)]
    [InlineData(ImageTargetKind.Kit)]
    [InlineData(null)]
    public void Other_targets_get_no_file_copy(ImageTargetKind? kind)
    {
        var preset = Copies(new FileCopy { Source = @"D:\Fichiers\a.txt", Destination = @"Windows\a.txt" });
        preset.Settings.OemFolder = @"D:\Oem";
        preset.Settings.StartLayout = @"D:\start.json";
        preset.Settings.Oem = new OemInformation { LogoPath = @"D:\logo.bmp" };

        var context = TestContexts.Create(preset, kind: kind);

        Assert.Empty(FilesPlanner.CopyFiles(context));
        Assert.Empty(context.Issues);
    }

    /// <summary>Sans remplacement, un fichier de Windows est gardé : ses droits ne changent pas et rien n'est à signaler.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Existing_files_are_replaced_or_kept(bool overwrite)
    {
        var preset = Copies(new FileCopy { Source = @"D:\ntoskrnl.exe", Destination = @"Windows\System32\ntoskrnl.exe", Overwrite = overwrite });
        var context = Install(preset, inputs: new InMemoryPlanInputs().AddBytes(@"D:\ntoskrnl.exe", [1]));

        var steps = FilesPlanner.CopyFiles(context).ToList();

        Assert.Equal(overwrite, Assert.Single(steps.ActionsOf<CopyAction>()).Overwrite);
        Assert.Equal(overwrite, steps.ActionsOf<PowerShellAction>().Any());
        Assert.Equal(overwrite, context.Issues.Any(i => i.Code == "NTL-FILE-003"));
        Assert.Equal(overwrite, PresetValidator.Validate(preset).Any(i => i.Code == "NTL-FILE-106"));
    }

    [Fact]
    public void File_copies_create_the_parent_folder_and_copy_recursively()
    {
        var preset = Copies(
            new FileCopy { Source = @"D:\Fonds\entreprise.jpg", Destination = @"Windows\Web\Wallpaper\Entreprise\" },
            new FileCopy { Source = @"D:\Fonds\verrou.jpg", Destination = @"Windows/Web/Wallpaper/Entreprise/ecran.jpg" },
            new FileCopy { Source = @"D:\Fonds\ignore.jpg", Destination = @"Windows\ignore.jpg", Enabled = false });
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Fonds\entreprise.jpg", [1]).AddBytes(@"D:\Fonds\verrou.jpg", [2]);
        var context = Install(preset, inputs: inputs);

        var steps = FilesPlanner.CopyFiles(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var step = Assert.Single(steps);
        Assert.StartsWith("install#1:files:", step.Id);
        Assert.Equal("Copier des fichiers dans l'image", step.Title);
        Assert.Equal(PlanPhase.Files, step.Phase);
        Assert.Equal(context.Target!.Label, step.TargetLabel);
        Assert.Equal(
        [
            "mkdir " + Mount + @"\Windows\Web\Wallpaper\Entreprise",
            @"copy D:\Fonds\entreprise.jpg -> " + Mount + @"\Windows\Web\Wallpaper\Entreprise\entreprise.jpg",
            @"copy D:\Fonds\verrou.jpg -> " + Mount + @"\Windows\Web\Wallpaper\Entreprise\ecran.jpg",
        ],
        Describe(step));
        Assert.All(step.Actions.OfType<CopyAction>(), c => Assert.True(c.Recurse));
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData(@"D:\Fonds\a.jpg", @"Windows\Web\Wallpaper", true, true)]
    [InlineData(@"D:\Fonds\hosts.txt", @"Windows\System32\drivers\etc\hosts", true, false)]
    [InlineData(@"D:\Fonds\hosts", @"Windows\System32\drivers\etc\hosts", true, false)]
    [InlineData(@"D:\Fonds\a.jpg", @"Windows\Web\Wallpaper\b.jpg", true, false)]
    [InlineData(@"D:\Fonds\a.jpg", @"Windows\Web\Wallpaper\", false, false)]
    [InlineData(@"D:\Fonds", @"Windows\Web\Wallpaper", false, false)]
    public void File_goes_into_the_destination_when_the_image_has_that_folder(string source, string destination, bool intoExisting, bool warned)
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Fonds\a.jpg", [1]).AddBytes(@"D:\Fonds\hosts", [1]).AddBytes(@"D:\Fonds\hosts.txt", [1]);
        var context = Install(Copies(new FileCopy { Source = source, Destination = destination }), inputs: inputs);

        var copy = Assert.Single(FilesPlanner.CopyFiles(context).ToList().ActionsOf<CopyAction>());

        Assert.Equal(intoExisting, copy.IntoExistingFolder);
        Assert.Equal(warned, copy.Description!.EndsWith("(dans ce dossier s'il existe)", StringComparison.Ordinal));
        Assert.Equal(warned ? [RegistryIssueCodes.FileDestinationAmbiguous] : [], context.Issues.Select(i => i.Code));
        Assert.All(context.Issues, i => Assert.True(i.Message.Length <= 120, i.Message));
    }

    [Fact]
    public void File_goes_into_a_folder_created_by_an_earlier_copy()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\a.jpg", [1]).AddBytes(@"D:\b.jpg", [1]);
        var context = Install(
            Copies(
                new FileCopy { Source = @"D:\a.jpg", Destination = @"Windows\Web\Entreprise\" },
                new FileCopy { Source = @"D:\b.jpg", Destination = @"Windows\Web\Entreprise" }),
            inputs: inputs);

        var copies = FilesPlanner.CopyFiles(context).ToList().ActionsOf<CopyAction>().ToList();

        Assert.Equal(Mount + @"\Windows\Web\Entreprise\b.jpg", copies[1].Destination);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Protected_file_is_found_when_the_destination_is_its_folder()
    {
        var context = Install(
            Copies(new FileCopy { Source = @"D:\ntoskrnl.exe", Destination = @"Windows\System32" }),
            inputs: new InMemoryPlanInputs().AddBytes(@"D:\ntoskrnl.exe", [1]));

        var steps = FilesPlanner.CopyFiles(context).ToList();

        Assert.Single(steps.ActionsOf<PowerShellAction>());
        Assert.Contains(context.Issues, i => i.Code == RegistryIssueCodes.FileDestinationCritical && i.Message.Contains("ntoskrnl.exe", StringComparison.Ordinal));
    }

    [Fact]
    public void Folder_copies_target_the_given_folder()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Outils\bin\outil.exe", [1]);
        var context = Install(Copies(new FileCopy { Source = @"D:\Outils", Destination = @"Program Files\Outils" }), inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal(["mkdir " + Mount + @"\Program Files", @"copy D:\Outils -> " + Mount + @"\Program Files\Outils"], Describe(step));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Sources_and_destinations_accept_tokens_and_relative_paths()
    {
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets\Poste";
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Presets\Poste\fichiers\a.txt", [1]).AddBytes(@"D:\Presets\Poste\b.txt", [2]);
        var preset = Copies(
            new FileCopy { Source = @"fichiers\a.txt", Destination = Mount + @"\Windows\a.txt" },
            new FileCopy { Source = @"{preset}\b.txt", Destination = @"{mount}\Windows\b.txt" });
        var context = Install(preset, inputs: inputs, request: request);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal(
        [
            "mkdir " + Mount + @"\Windows",
            @"copy D:\Presets\Poste\fichiers\a.txt -> " + Mount + @"\Windows\a.txt",
            @"copy D:\Presets\Poste\b.txt -> " + Mount + @"\Windows\b.txt",
        ],
        Describe(step));
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData("", "destination vide")]
    [InlineData(@"..\..\Windows", "sort de la racine")]
    [InlineData(@"Windows\..\..\x", "sort de la racine")]
    [InlineData(@"C:\Windows\x.txt", "hors de l'image montée")]
    [InlineData(@"\\serveur\partage\x", "chemin réseau")]
    [InlineData(@"Documents and Settings\Default", "Users\\Default")]
    [InlineData(@"ProgramData\Bureau\a.txt", "Users\\Public\\Desktop")]
    [InlineData(@".\", "la racine de l'image")]
    [InlineData(@"Windows\a?b", "invalide")]
    [InlineData(@"Windows\dossier.\x", "point ou l'espace final")]
    public void Invalid_destinations_are_errors(string destination, string reason)
    {
        var context = Install(Copies(new FileCopy { Source = @"D:\a.txt", Destination = destination }), inputs: new InMemoryPlanInputs().AddBytes(@"D:\a.txt", [1]));

        Assert.Empty(FilesPlanner.CopyFiles(context));
        var issue = AssertIssue(context, RegistryIssueCodes.FileDestinationInvalid, IssueSeverity.Error, "settings.files[0]", reason);
        Assert.Contains("Copie de a.txt", issue.Message);
    }

    [Theory]
    [InlineData(@"Windows\System32\config\SOFTWARE")]
    [InlineData(@"Windows\System32\config\")]
    [InlineData(@"windows\winsxs\amd64_x\a.dll")]
    [InlineData(@"Windows\servicing\Packages\x.mum")]
    [InlineData(@"Windows\System32\DriverStore\FileRepository\x")]
    [InlineData(@"Windows\System32\CatRoot\{F750E6C3-38EE-11D1-85E5-00C04FC295EE}\x.cat")]
    [InlineData(@"Windows\Boot\EFI\bootmgfw.efi")]
    [InlineData(@"Users\Default\NTUSER.DAT")]
    [InlineData(@"Windows\System32\ntoskrnl.exe")]
    [InlineData(@"Windows\System32\winload.efi")]
    public void Critical_destinations_are_copied_with_a_warning(string destination)
    {
        var context = Install(Copies(new FileCopy { Source = @"D:\a.bin", Destination = destination }), inputs: new InMemoryPlanInputs().AddBytes(@"D:\a.bin", [1]));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));
        Assert.Single(step.Actions.OfType<CopyAction>());
        AssertIssue(context, RegistryIssueCodes.FileDestinationCritical, IssueSeverity.Warning, "settings.files[0]", "Emplacement critique");
    }

    [Fact]
    public void Folder_whose_content_replaces_critical_files_is_copied_with_a_warning()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Kit\System32\drivers\x.sys", [1]).AddBytes(@"D:\Kit\System32\config\SAM", [2]);
        var context = Install(Copies(new FileCopy { Source = @"D:\Kit", Destination = "Windows" }), inputs: inputs);

        Assert.Single(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileDestinationCritical, IssueSeverity.Warning, "settings.files[0]", @"Windows\System32\config\SAM");
    }

    [Fact]
    public void Folder_whose_content_leaves_the_image_through_a_link_is_an_error()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Kit\Application Data\Contoso\a.ini", [1]);
        var context = Install(Copies(new FileCopy { Source = @"D:\Kit", Destination = "ProgramData" }), inputs: inputs);

        Assert.Empty(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileDestinationInvalid, IssueSeverity.Error, "settings.files[0]", @"ProgramData\Contoso\a.ini");
    }

    [Theory]
    [InlineData(ImageTargetKind.WinRE, ImageTargets.WinRE)]
    [InlineData(ImageTargetKind.BootWinPE, ImageTargets.BootWinPE)]
    [InlineData(ImageTargetKind.BootSetup, ImageTargets.BootSetup)]
    public void Files_are_copied_into_the_targeted_images_only(ImageTargetKind kind, ImageTargets targets)
    {
        var preset = Copies(
            new FileCopy { Source = @"D:\a.exe", Destination = @"Tools\", Targets = targets },
            new FileCopy { Source = @"D:\b.exe", Destination = @"Tools\" });
        preset.Settings.OemFolder = @"D:\Oem";
        var context = TestContexts.Create(preset, kind: kind, inputs: new InMemoryPlanInputs().AddBytes(@"D:\a.exe", [1]).AddBytes(@"D:\b.exe", [1]));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.EndsWith(@"\Tools\a.exe", Assert.Single(step.Actions.OfType<CopyAction>()).Destination, StringComparison.Ordinal);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Copies_into_windows_make_protected_files_writable_first()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\l'hôte.exe", [1]).AddBytes(@"D:\b.txt", [1]);
        var context = Install(
            Copies(
                new FileCopy { Source = @"D:\b.txt", Destination = @"Outils\b.txt" },
                new FileCopy { Source = @"D:\l'hôte.exe", Destination = @"Windows\System32\notepad.exe" }),
            inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        var script = Assert.IsType<PowerShellAction>(step.Actions[0]).Script;
        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains(@"Source = 'D:\l''hôte.exe'; Destination = '" + Mount + @"\Windows\System32\notepad.exe'", script);
        Assert.DoesNotContain("b.txt", script);
    }

    [Fact]
    public void Managed_destinations_are_copied_with_a_warning()
    {
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\SetupComplete.cmd", [1])
            .AddBytes(@"D:\Scripts\SetupComplete.cmd", [2])
            .AddBytes(@"D:\Scripts\autre.cmd", [3]);
        var context = Install(
            Copies(
                new FileCopy { Source = @"D:\SetupComplete.cmd", Destination = @"Windows\Setup\Scripts\" },
                new FileCopy { Source = @"D:\Scripts", Destination = @"Windows\Setup\Scripts" }),
            inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal(2, step.Actions.OfType<CopyAction>().Count());
        var warnings = context.WithCode(RegistryIssueCodes.FileDestinationManaged);
        Assert.Equal(["settings.files[0]", "settings.files[1]"], warnings.Select(w => w.Path));
        Assert.All(warnings, w =>
        {
            Assert.Equal(IssueSeverity.Warning, w.Severity);
            Assert.Contains(@"Windows\Setup\Scripts\SetupComplete.cmd", w.Message);
        });
    }

    [Fact]
    public void Missing_sources_are_errors()
    {
        var context = Install(
            Copies(new FileCopy { Source = " ", Destination = @"Windows\a" }, new FileCopy { Source = @"D:\absent.txt", Destination = @"Windows\b" }),
            inputs: new InMemoryPlanInputs());

        Assert.Empty(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileSourceMissing, IssueSeverity.Error, "settings.files[0]");
        AssertIssue(context, RegistryIssueCodes.FileSourceNotFound, IssueSeverity.Error, "settings.files[1]", @"D:\absent.txt");
    }

    [Fact]
    public void Sources_that_cannot_be_examined_are_copied_without_checks()
    {
        var context = Install(Copies(
            new FileCopy { Source = @"D:\Inconnu\a.txt", Destination = @"Windows\a.txt" },
            new FileCopy { Source = @"{workspace}\Fichiers", Destination = @"Windows\System32" }));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal(2, step.Actions.OfType<CopyAction>().Count());
        Assert.Equal(@"C:\NTLike\Fichiers", step.Actions.OfType<CopyAction>().Last().Source);
        AssertIssue(context, RegistryIssueCodes.FileDestinationUnverified, IssueSeverity.Warning, "settings.files[1]", @"Windows\System32");
        Assert.Single(context.Issues);
    }

    [Fact]
    public void Media_and_workspace_sources_are_not_checked_at_planning_time()
    {
        var context = Install(
            Copies(new FileCopy { Source = @"{media}\sources\ei.cfg", Destination = @"Windows\ei.cfg" }),
            inputs: new InMemoryPlanInputs());

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal(@"C:\NTLike\Media\sources\ei.cfg", step.Actions.OfType<CopyAction>().Single().Source);
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Oem_folder_merges_dollar_dollar_and_dollar_one()
    {
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\Oem\$OEM$\$$\Web\Wallpaper\fond.jpg", [1])
            .AddBytes(@"D:\Oem\$OEM$\$$\System32\outil.exe", [2])
            .AddBytes(@"D:\Oem\$OEM$\$1\Outils\a.exe", [3])
            .AddBytes(@"D:\Oem\$OEM$\$Progs\App\x.exe", [4])
            .AddBytes(@"D:\Oem\$OEM$\textmode\y.sys", [5])
            .AddBytes(@"D:\Oem\$OEM$\lisezmoi.txt", [6]);
        var preset = new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Oem\$OEM$\" } };
        var context = Install(preset, inputs: inputs);

        var steps = FilesPlanner.CopyFiles(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var step = Assert.Single(steps);
        Assert.StartsWith("install#1:oem-folder:", step.Id);
        Assert.Equal(PlanPhase.Files, step.Phase);
        Assert.Equal(
            [
                @"copy D:\Oem\$OEM$\$$ -> " + Mount + @"\Windows",
                @"copy D:\Oem\$OEM$\$1 -> " + Mount,
                @"copy D:\Oem\$OEM$\$Progs -> " + Mount + @"\Program Files",
            ],
            Describe(step));
        var unsupported = context.WithCode(RegistryIssueCodes.OemFolderUnsupportedItem);
        Assert.Equal(2, unsupported.Count);
        Assert.All(unsupported, w => Assert.Equal(IssueSeverity.Warning, w.Severity));
        Assert.Contains(unsupported, w => w.Message.Contains("« textmode »", StringComparison.Ordinal));
        Assert.Contains(unsupported, w => w.Message.Contains("« lisezmoi.txt »", StringComparison.Ordinal));
        Assert.Equal(2, context.Issues.Count);
    }

    [Fact]
    public void Oem_folder_can_be_given_by_its_parent()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Support\$OEM$\$1\a.txt", [1]);
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Support" } }, inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal([@"copy D:\Support\$OEM$\$1 -> " + Mount], Describe(step));
    }

    [Fact]
    public void Oem_folder_with_critical_content_is_copied_with_a_warning()
    {
        var inputs = new InMemoryPlanInputs()
            .AddBytes(@"D:\Oem\$OEM$\$$\System32\config\SOFTWARE", [1])
            .AddBytes(@"D:\Oem\$OEM$\$1\a.txt", [2]);
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Oem\$OEM$" } }, inputs: inputs);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.Equal([@"copy D:\Oem\$OEM$\$$ -> " + Mount + @"\Windows", @"copy D:\Oem\$OEM$\$1 -> " + Mount], Describe(step));
        AssertIssue(context, RegistryIssueCodes.FileDestinationCritical, IssueSeverity.Warning, "settings.oemFolder", @"Windows\System32\config\SOFTWARE");
    }

    [Fact]
    public void Oem_folder_that_leaves_the_image_through_a_link_is_an_error()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Oem\$OEM$\$1\Documents and Settings\Default\a.txt", [1]);
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Oem\$OEM$" } }, inputs: inputs);

        Assert.Empty(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileDestinationInvalid, IssueSeverity.Error, "settings.oemFolder", @"Users\Default\a.txt");
    }

    [Fact]
    public void Oem_folder_writing_into_managed_locations_is_a_warning()
    {
        var inputs = new InMemoryPlanInputs().AddBytes(@"D:\Oem\$OEM$\$$\Setup\Scripts\SetupComplete.cmd", [1]);
        var context = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Oem\$OEM$" } }, inputs: inputs);

        Assert.Single(FilesPlanner.CopyFiles(context));
        AssertIssue(context, RegistryIssueCodes.FileDestinationManaged, IssueSeverity.Warning, "settings.oemFolder", @"Windows\Setup\Scripts\SetupComplete.cmd");
    }

    [Fact]
    public void Missing_or_empty_oem_folders_are_reported()
    {
        var missing = Install(new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Absent" } }, inputs: new InMemoryPlanInputs());
        var empty = Install(
            new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = @"D:\Oem\$OEM$" } },
            inputs: new InMemoryPlanInputs().AddBytes(@"D:\Oem\$OEM$\C\a.txt", [1]));

        Assert.Empty(FilesPlanner.CopyFiles(missing));
        Assert.Empty(FilesPlanner.CopyFiles(empty));

        AssertIssue(missing, RegistryIssueCodes.OemFolderNotFound, IssueSeverity.Error, "settings.oemFolder", @"D:\Absent");
        AssertIssue(empty, RegistryIssueCodes.OemFolderEmpty, IssueSeverity.Warning, "settings.oemFolder");
    }

    [Theory]
    [InlineData(@"D:\Oem\$OEM$", false)]
    [InlineData(@"{media}\sources\$OEM$", true)]
    public void Oem_folder_is_merged_at_run_time_when_it_cannot_be_examined(string folder, bool inputsAvailable)
    {
        var context = Install(
            new Preset { Name = "Test", Settings = new SystemSettingsOptions { OemFolder = folder } },
            inputs: inputsAvailable ? new InMemoryPlanInputs() : null);

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        var action = Assert.IsType<PowerShellAction>(Assert.Single(step.Actions));
        var expected = folder.Replace("{media}", @"C:\NTLike\Media", StringComparison.Ordinal);
        Assert.Contains($"$source = '{expected}'", action.Script);
        Assert.Contains($"$imageRoot = '{Mount}'", action.Script);
        AssertIssue(context, RegistryIssueCodes.OemFolderRuntime, IssueSeverity.Info, "settings.oemFolder");
    }

    [Fact]
    public void Runtime_oem_merge_script_is_valid_powershell_51()
    {
        var script = FilesPlanner.BuildMergeOemFolderScript(@"D:\Oem\l'équipe\$OEM$", Mount);

        ScriptChecks.AssertPowerShell51(script);
        Assert.Contains(@"$source = 'D:\Oem\l''équipe\$OEM$'", script);
        Assert.Contains(@"'Windows\System32\config'", script);
        Assert.Contains(@"'Users\Default\NTUSER.DAT'", script);
        Assert.Contains(@"$managedLocations = [string[]]@('Windows\Setup\Scripts\SetupComplete.cmd'", script);
        Assert.DoesNotContain("{{", script);
        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => FilesPlanner.BuildMergeOemFolderScript(" ", Mount));
        Assert.Throws<ArgumentException>(() => FilesPlanner.BuildMergeOemFolderScript(@"D:\Oem", ""));
    }

    [Theory]
    [InlineData(@"D:\Dispositions\menu.json", 26200, FilesPlanner.StartLayoutJsonName)]
    [InlineData(@"D:\Dispositions\menu.JSON", 22000, FilesPlanner.StartLayoutJsonName)]
    [InlineData(@"D:\Dispositions\menu.xml", 19045, FilesPlanner.StartLayoutXmlName)]
    public void Start_layout_is_copied_into_the_default_profile(string source, int build, string fileName)
    {
        var context = Install(StartLayout(source), build: build, inputs: new InMemoryPlanInputs().AddBytes(source, [1]));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.StartsWith("install#1:start-layout:", step.Id);
        Assert.Equal(["mkdir " + ShellDirectory, $"copy {source} -> {ShellDirectory}\\{fileName}"], Describe(step));
        Assert.False(step.Actions.OfType<CopyAction>().Single().Recurse);
        Assert.Empty(context.Issues);
    }

    [Theory]
    [InlineData(@"D:\menu.xml", 26200, FilesPlanner.StartLayoutXmlName, "Windows 11 lit LayoutModification.json")]
    [InlineData(@"D:\menu.json", 19045, FilesPlanner.StartLayoutJsonName, "Windows 10 lit LayoutModification.xml")]
    public void Start_layout_format_mismatch_is_a_warning(string source, int build, string fileName, string expected)
    {
        var context = Install(StartLayout(source), build: build, inputs: new InMemoryPlanInputs().AddBytes(source, [1]));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.EndsWith(fileName, step.Actions.OfType<CopyAction>().Single().Destination);
        AssertIssue(context, RegistryIssueCodes.StartLayoutMismatch, IssueSeverity.Warning, "settings.startLayout", expected);
    }

    [Fact]
    public void Start_layout_problems_are_reported()
    {
        var invalid = Install(StartLayout(@"D:\menu.txt"), inputs: new InMemoryPlanInputs().AddBytes(@"D:\menu.txt", [1]));
        var missing = Install(StartLayout(@"D:\absent.json"), inputs: new InMemoryPlanInputs());
        var unknownBuild = Install(StartLayout(@"D:\menu.json"), build: null, inputs: new InMemoryPlanInputs().AddBytes(@"D:\menu.json", [1]));

        Assert.Empty(FilesPlanner.CopyFiles(invalid));
        Assert.Empty(FilesPlanner.CopyFiles(missing));
        Assert.Single(FilesPlanner.CopyFiles(unknownBuild));

        AssertIssue(invalid, RegistryIssueCodes.StartLayoutInvalid, IssueSeverity.Error, "settings.startLayout", ".json");
        AssertIssue(missing, RegistryIssueCodes.FileSourceNotFound, IssueSeverity.Error, "settings.startLayout", @"D:\absent.json");
        AssertIssue(unknownBuild, RegistryIssueCodes.StartLayoutBuildUnknown, IssueSeverity.Info, "settings.startLayout", FilesPlanner.StartLayoutJsonName);
    }

    [Fact]
    public void Oem_logo_is_copied_to_system32()
    {
        var context = Install(Logo(@"D:\Oem\logo.bmp"), inputs: new InMemoryPlanInputs().AddBytes(@"D:\Oem\logo.bmp", Bitmap(120, 120)));

        var step = Assert.Single(FilesPlanner.CopyFiles(context));

        Assert.StartsWith("install#1:oem-logo:", step.Id);
        Assert.Equal(["mkdir " + Mount + @"\Windows\System32", @"copy D:\Oem\logo.bmp -> " + Mount + @"\Windows\System32\oemlogo.bmp"], Describe(step));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Oem_logo_problems_are_warnings_or_errors()
    {
        var wrongSize = Install(Logo(@"D:\logo.bmp"), inputs: new InMemoryPlanInputs().AddBytes(@"D:\logo.bmp", Bitmap(64, 48)));
        var png = Install(Logo(@"D:\logo.png"), inputs: new InMemoryPlanInputs().AddBytes(@"D:\logo.png", [0x89, 0x50, 0x4E, 0x47]));
        var missing = Install(Logo(@"D:\absent.bmp"), inputs: new InMemoryPlanInputs());

        Assert.Single(FilesPlanner.CopyFiles(wrongSize));
        Assert.Single(FilesPlanner.CopyFiles(png));
        Assert.Empty(FilesPlanner.CopyFiles(missing));

        AssertIssue(wrongSize, RegistryIssueCodes.OemLogoFormat, IssueSeverity.Warning, "settings.oem.logoPath", "64×48");
        Assert.Equal(2, png.WithCode(RegistryIssueCodes.OemLogoFormat).Count);
        Assert.Contains(png.Issues, i => i.Message.Contains("signature « BM » absente", StringComparison.Ordinal));
        AssertIssue(missing, RegistryIssueCodes.FileSourceNotFound, IssueSeverity.Error, "settings.oem.logoPath", @"D:\absent.bmp");
    }

    [Fact]
    public void Oem_logo_is_not_examined_without_inputs()
    {
        var context = Install(Logo(@"D:\logo.bmp"));

        Assert.Single(FilesPlanner.CopyFiles(context));
        Assert.Empty(context.Issues);
    }

    [Fact]
    public void Bitmap_headers_are_checked()
    {
        Assert.Null(FilesPlanner.DescribeBitmapProblem(Bitmap(120, 120)));
        Assert.Null(FilesPlanner.DescribeBitmapProblem(Bitmap(120, -120)));
        Assert.Null(FilesPlanner.DescribeBitmapProblem(Bitmap(120, 120, headerSize: 12)));
        Assert.Null(FilesPlanner.DescribeBitmapProblem(Bitmap(120, 120, headerSize: 124)));
        Assert.Contains("120×121", FilesPlanner.DescribeBitmapProblem(Bitmap(120, 121)));
        Assert.Contains("taille 20", FilesPlanner.DescribeBitmapProblem(Bitmap(120, 120, headerSize: 20)));
        Assert.Contains("signature", FilesPlanner.DescribeBitmapProblem([(byte)'B', (byte)'M']));
        Assert.Contains("signature", FilesPlanner.DescribeBitmapProblem(new byte[54]));
    }

    [Theory]
    [InlineData(@"D:\a.txt", @"D:\a.txt")]
    [InlineData("D:/dossier//a.txt", @"D:\dossier\a.txt")]
    [InlineData(@"relatif\a.txt", @"D:\Presets\relatif\a.txt")]
    [InlineData(@"{preset}\a.txt", @"D:\Presets\a.txt")]
    [InlineData(@"{workspace}\a.txt", @"C:\NTLike\a.txt")]
    [InlineData(@"\\serveur\partage\a.txt", @"\\serveur\partage\a.txt")]
    public void Input_paths_are_resolved_from_the_preset_folder(string path, string expected)
    {
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets\";
        var context = Install(new Preset { Name = "Test" }, request: request);

        Assert.Equal(expected, FilesPlanner.ResolveInputPath(context, path));
    }

    private static Preset Copies(params FileCopy[] copies) => new() { Name = "Test", Settings = new SystemSettingsOptions { Files = [.. copies] } };

    private static Preset StartLayout(string path) => new() { Name = "Test", Settings = new SystemSettingsOptions { StartLayout = path } };

    private static Preset Logo(string path) => new() { Name = "Test", Settings = new SystemSettingsOptions { Oem = new OemInformation { LogoPath = path } } };

    private static List<string> Describe(PlanStep step) => step.Actions.Where(a => a is not PowerShellAction { Description: "Autoriser le remplacement des fichiers protégés de Windows" }).Select(a => a switch
    {
        CreateDirectoryAction d => "mkdir " + d.Path,
        CopyAction c => $"copy {c.Source} -> {c.Destination}",
        _ => a.GetType().Name,
    }).ToList();

    private static byte[] Bitmap(int width, int height, uint headerSize = 40)
    {
        var bytes = new byte[14 + Math.Max(headerSize, 12)];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), headerSize);
        if (headerSize == 12)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18), (ushort)width);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), (ushort)height);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), height);
        }

        return bytes;
    }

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
