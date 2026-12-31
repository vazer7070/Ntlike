using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Réglages du générateur, scénario par scénario.</summary>
public sealed class UnattendGeneratorTests
{
    private const string Setup = "Microsoft-Windows-Setup";
    private const string Shell = "Microsoft-Windows-Shell-Setup";

    // ----- Passes par scénario -----

    [Fact]
    public void Image_embedded_file_has_specialize_and_oobe_only()
    {
        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, UnattendTestData.ReferenceOptions());

        Assert.Equal(["specialize", "oobeSystem"], document.Passes);
        Assert.NotNull(document.Component("specialize", "Microsoft-Windows-International-Core"));
        Assert.NotNull(document.Component("oobeSystem", "Microsoft-Windows-International-Core"));
        Assert.DoesNotContain("LabConfig", document.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("DiskConfiguration", document.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Media_install_sets_regional_settings_in_windowsPE_and_oobe_but_not_specialize()
    {
        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, UnattendTestData.Minimal());
        var winpe = document.RequiredComponent("windowsPE", "Microsoft-Windows-International-Core-WinPE");

        Assert.Equal(["SetupUILanguage", "InputLocale", "SystemLocale", "UILanguage", "UserLocale"], winpe.ChildNames());
        Assert.Equal("fr-FR", winpe.Value("SetupUILanguage/UILanguage"));
        Assert.Equal("040c:0000040c", winpe.Value("InputLocale"));
        Assert.Null(document.Component("specialize", "Microsoft-Windows-International-Core"));
        Assert.Equal("fr-FR", document.RequiredComponent("oobeSystem", "Microsoft-Windows-International-Core").Value("UserLocale"));
        Assert.Equal("Romance Standard Time", document.RequiredComponent("specialize", Shell).Value("TimeZone"));
        Assert.Equal("Romance Standard Time", document.RequiredComponent("oobeSystem", Shell).Value("TimeZone"));
    }

    [Fact]
    public void Sysprep_file_has_generalize_with_device_settings()
    {
        var options = UnattendTestData.Minimal();
        options.PersistAllDeviceInstalls = true;
        options.DoNotCleanUpNonPresentDevices = true;
        options.SkipRearm = true;
        options.CopyProfile = true;

        var document = UnattendTestData.Generate(UnattendScenario.Sysprep, options);
        var pnp = document.RequiredComponent("generalize", "Microsoft-Windows-PnpSysprep");

        Assert.Equal(["generalize", "specialize", "oobeSystem"], document.Passes);
        Assert.Equal("true", pnp.Value("PersistAllDeviceInstalls"));
        Assert.Equal("true", pnp.Value("DoNotCleanUpNonPresentDevices"));
        Assert.Equal("1", document.RequiredComponent("generalize", "Microsoft-Windows-Security-SPP").Value("SkipRearm"));
        Assert.Equal("true", document.RequiredComponent("specialize", Shell).Value("CopyProfile"));
        Assert.Contains("NTL-UNATT-083", document.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Device_cleanup_without_persist_is_reported()
    {
        var options = UnattendTestData.Minimal();
        options.DoNotCleanUpNonPresentDevices = true;

        var document = UnattendTestData.Generate(UnattendScenario.Sysprep, options);

        Assert.Equal("false", document.RequiredComponent("generalize", "Microsoft-Windows-PnpSysprep").Value("PersistAllDeviceInstalls"));
        Assert.Contains("NTL-UNATT-088", document.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Copy_profile_is_ignored_outside_sysprep()
    {
        var options = UnattendTestData.Minimal();
        options.CopyProfile = true;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Null(document.RequiredComponent("specialize", Shell).Value("CopyProfile"));
        Assert.Contains("NTL-UNATT-080", document.Issues.Codes(IssueSeverity.Info));
    }

    // ----- Nom de l'ordinateur -----

    [Theory]
    [InlineData(ComputerNameMode.Random, null, "*")]
    [InlineData(ComputerNameMode.Fixed, "PC-0042", "PC-0042")]
    [InlineData(ComputerNameMode.Fixed, " PC-0042 ", "PC-0042")]
    [InlineData(ComputerNameMode.Pattern, "PC-{SERIAL:8}", "*")]
    [InlineData(ComputerNameMode.Prompt, null, "*")]
    public void Computer_name_follows_the_mode(ComputerNameMode mode, string? name, string? expected)
    {
        var options = UnattendTestData.Minimal();
        options.ComputerNameMode = mode;
        options.ComputerName = name;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal(expected, document.RequiredComponent("specialize", Shell).Value("ComputerName"));
        Assert.False(document.HasErrors);
    }

    [Theory]
    [InlineData(UnattendScenario.MediaInstall)]
    [InlineData(UnattendScenario.ImageEmbedded)]
    [InlineData(UnattendScenario.Sysprep)]
    public void The_question_of_the_name_is_the_first_command(UnattendScenario scenario)
    {
        var options = UnattendTestData.Minimal();
        options.ComputerNameMode = ComputerNameMode.Prompt;
        options.EnableBuiltInAdministrator = true;
        options.SpecializeCommands.Add(new UnattendCommand { Order = -500, CommandLine = "cmd.exe /c echo user" });

        var document = UnattendTestData.Generate(scenario, options, extraSpecialize: [new UnattendCommand { Order = -500, CommandLine = "cmd.exe /c echo extra" }]);

        var commands = document.RequiredComponent("specialize", "Microsoft-Windows-Deployment").Descendants(UnattendTestData.Ns + "Path").Select(p => p.Value).ToList();
        Assert.Equal(
            @"cmd.exe /c if exist ""%SystemRoot%\Setup\NTLike\Naming\ComputerName.ps1"" powershell.exe -NoProfile -ExecutionPolicy Bypass -File ""%SystemRoot%\Setup\NTLike\Naming\ComputerName.ps1""",
            commands[0]);
        Assert.True(commands[0].Length <= UnattendValidation.MaxCommandPathLength);
        Assert.Single(commands, c => c.Contains("Naming", StringComparison.Ordinal));

        // Ce fichier seul ne pose la question que dans une image faite avec le preset.
        Assert.Contains("NTL-UNATT-013", document.Issues.Codes(IssueSeverity.Warning));
    }

    [Theory]
    [InlineData("PC_0042", "NTL-UNATT-010")]
    [InlineData("TROP-LONG-NOM-PC1", "NTL-UNATT-010")]
    [InlineData("123456", "NTL-UNATT-010")]
    [InlineData(null, "NTL-UNATT-011")]
    public void Invalid_fixed_name_falls_back_to_a_random_name(string? name, string code)
    {
        var options = UnattendTestData.Minimal();
        options.ComputerNameMode = ComputerNameMode.Fixed;
        options.ComputerName = name;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("*", document.RequiredComponent("specialize", Shell).Value("ComputerName"));
        Assert.Contains(code, document.Issues.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Account_named_like_the_computer_is_rejected()
    {
        var options = UnattendTestData.ReferenceOptions();
        options.LocalAccounts.Add(new LocalAccount { Name = "PC-0001", Password = SecretValue.FromPlain("x") });

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        var names = document.ToXDocument().Descendants(UnattendTestData.Ns + "LocalAccount").Select(a => a.Value("Name")).ToList();

        Assert.Equal(["itadmin"], names);
        Assert.Contains("NTL-UNATT-020", document.Issues.Codes(IssueSeverity.Error));
    }

    // ----- Édition, clé de produit -----

    [Fact]
    public void Client_edition_is_selected_by_index_with_an_empty_key()
    {
        var options = UnattendTestData.Minimal();
        options.EditionIndex = 6;

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, image: TestContexts.Windows11Pro());
        var setup = document.RequiredComponent("windowsPE", Setup);
        var metadata = setup.Descendants(UnattendTestData.Ns + "MetaData").Single();

        Assert.Equal("add", (string?)metadata.Attribute(UnattendTestData.Wcm + "action"));
        Assert.Equal("/IMAGE/INDEX", metadata.Value("Key"));
        Assert.Equal("6", metadata.Value("Value"));
        Assert.Equal(string.Empty, setup.Value("UserData/ProductKey/Key"));
        Assert.Equal("OnError", setup.Value("ImageInstall/OSImage/WillShowUI"));
        Assert.False(document.ContainsSecrets);
    }

    [Fact]
    public void Edition_can_be_selected_by_name()
    {
        var options = UnattendTestData.Minimal();
        options.EditionName = "Windows 11 Pro";

        var metadata = UnattendTestData.Generate(UnattendScenario.MediaInstall, options)
            .RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "MetaData").Single();

        Assert.Equal("/IMAGE/NAME", metadata.Value("Key"));
        Assert.Equal("Windows 11 Pro", metadata.Value("Value"));
    }

    [Fact]
    public void Index_wins_over_name_and_invalid_index_is_reported()
    {
        var options = UnattendTestData.Minimal();
        options.EditionIndex = 2;
        options.EditionName = "Windows 11 Pro";
        var both = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);

        options.EditionIndex = 0;
        options.EditionName = null;
        var invalid = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);

        Assert.Equal("2", both.RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "MetaData").Single().Value("Value"));
        Assert.Contains("NTL-UNATT-036", both.Issues.Codes(IssueSeverity.Warning));
        Assert.Empty(invalid.RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "MetaData"));
        Assert.Contains("NTL-UNATT-037", invalid.Issues.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Server_edition_selected_by_index_gets_its_published_kms_client_key()
    {
        var options = UnattendTestData.Minimal();
        options.EditionIndex = 2;
        var server = new WimImageInfo
        {
            Index = 2,
            Name = "Windows Server 2025 Standard (expérience de bureau)",
            Architecture = ImageArchitecture.Amd64,
            Build = 26100,
            EditionId = "ServerStandard",
            InstallationType = "Server",
        };

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, image: server);
        var productKey = document.RequiredComponent("windowsPE", Setup).Element(UnattendTestData.Ns + "UserData")!.Element(UnattendTestData.Ns + "ProductKey")!;

        Assert.Equal("TVRH6-WHNXV-R9WG3-9XRFY-MY832", productKey.Value("Key"));
        Assert.Equal("OnError", productKey.Value("WillShowUI"));
        Assert.Contains("NTL-UNATT-035", document.Issues.Codes(IssueSeverity.Info));
        Assert.False(document.ContainsSecrets);
    }

    [Fact]
    public void Automatic_key_can_be_disabled()
    {
        var options = UnattendTestData.Minimal();
        options.EditionIndex = 2;
        options.AutoProductKey = false;
        var server = new WimImageInfo { Index = 2, Name = "Server", Build = 26100, EditionId = "ServerStandard", InstallationType = "Server Core" };

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, image: server);

        Assert.Equal(string.Empty, document.RequiredComponent("windowsPE", Setup).Value("UserData/ProductKey/Key"));
    }

    [Fact]
    public void User_key_is_validated_and_marks_the_file_sensitive_when_unpublished()
    {
        var options = UnattendTestData.Minimal();
        options.ProductKey = "abcde-fghij-klmno-pqrst-uvwxy";
        var custom = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);

        options.ProductKey = "not-a-key";
        var invalid = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);

        Assert.Equal("ABCDE-FGHIJ-KLMNO-PQRST-UVWXY", custom.RequiredComponent("windowsPE", Setup).Value("UserData/ProductKey/Key"));
        Assert.True(custom.ContainsSecrets);
        Assert.Equal(string.Empty, invalid.RequiredComponent("windowsPE", Setup).Value("UserData/ProductKey/Key"));
        Assert.Contains("NTL-UNATT-030", invalid.Issues.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Published_key_for_another_edition_is_reported()
    {
        var options = UnattendTestData.Minimal();
        options.ProductKey = "NPPR9-FWDCX-D2C8J-H872K-2YT43";

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, image: TestContexts.Windows11Pro());

        Assert.Contains("NTL-UNATT-031", document.Issues.Codes(IssueSeverity.Warning));
        Assert.False(document.ContainsSecrets);
    }

    [Fact]
    public void Activation_key_goes_to_specialize_outside_media_install()
    {
        var options = UnattendTestData.Minimal();
        options.ProductKey = "W269N-WFGWX-YVC9B-4J6C9-T83GX";

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("W269N-WFGWX-YVC9B-4J6C9-T83GX", document.RequiredComponent("specialize", Shell).Value("ProductKey"));
    }

    // ----- Disque -----

    [Theory]
    [InlineData(DiskLayoutKind.UefiGpt, new[] { "EFI", "MSR", "Primary" }, 3)]
    [InlineData(DiskLayoutKind.UefiGptWithRecovery, new[] { "Primary", "EFI", "MSR", "Primary" }, 4)]
    [InlineData(DiskLayoutKind.BiosMbr, new[] { "Primary", "Primary" }, 2)]
    [InlineData(DiskLayoutKind.BiosMbrWithRecovery, new[] { "Primary", "Primary", "Primary" }, 3)]
    public void Disk_layouts_create_the_expected_partitions(DiskLayoutKind layout, string[] types, int windowsPartition)
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = layout;
        options.DiskId = 1;

        var setup = UnattendTestData.Generate(UnattendScenario.MediaInstall, options).RequiredComponent("windowsPE", Setup);
        var disk = setup.Element(UnattendTestData.Ns + "DiskConfiguration")!.Element(UnattendTestData.Ns + "Disk")!;
        var created = disk.Descendants(UnattendTestData.Ns + "CreatePartition").ToList();
        var windows = disk.Descendants(UnattendTestData.Ns + "ModifyPartition").Single(p => p.Value("Label") == "Windows");

        Assert.Equal("1", disk.Value("DiskID"));
        Assert.Equal("true", disk.Value("WillWipeDisk"));
        Assert.Equal(types, created.Select(p => p.Value("Type")));
        Assert.Equal(Enumerable.Range(1, types.Length).Select(i => i.ToString()), created.Select(p => p.Value("Order")));
        Assert.Equal("true", created[^1].Value("Extend"));
        Assert.Null(created[^1].Value("Size"));
        Assert.Equal(windowsPartition.ToString(), windows.Value("PartitionID"));
        Assert.Equal("C", windows.Value("Letter"));
        Assert.Equal("1", setup.Value("ImageInstall/OSImage/InstallTo/DiskID"));
        Assert.Equal(windowsPartition.ToString(), setup.Value("ImageInstall/OSImage/InstallTo/PartitionID"));
        Assert.DoesNotContain(disk.Descendants(UnattendTestData.Ns + "ModifyPartition"), p => p.Value("Format") is null);
    }

    [Fact]
    public void Gpt_layout_sizes_and_types_match_the_microsoft_layout()
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        options.EfiPartitionSizeMb = 260;
        options.RecoveryPartitionSizeMb = 990;

        var disk = UnattendTestData.Generate(UnattendScenario.MediaInstall, options)
            .RequiredComponent("windowsPE", Setup).Element(UnattendTestData.Ns + "DiskConfiguration")!;
        var created = disk.Descendants(UnattendTestData.Ns + "CreatePartition").ToList();
        var modified = disk.Descendants(UnattendTestData.Ns + "ModifyPartition").ToList();

        Assert.Equal(["990", "260", "16", null], created.Select(p => p.Value("Size")));
        Assert.Equal("OnError", disk.Value("WillShowUI"));
        Assert.Equal("DE94BBA4-06D1-4D40-A16A-BFD50179D6AC", modified[0].Value("TypeID"));
        Assert.Equal("FAT32", modified[1].Value("Format"));
        Assert.Equal(["1", "2", "4"], modified.Select(p => p.Value("PartitionID")));
    }

    [Fact]
    public void Mbr_layout_marks_the_system_partition_active_and_the_recovery_type()
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.BiosMbrWithRecovery;

        var modified = UnattendTestData.Generate(UnattendScenario.MediaInstall, options)
            .RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "ModifyPartition").ToList();

        Assert.Equal("0x27", modified[0].Value("TypeID"));
        Assert.Equal("true", modified[1].Value("Active"));
        Assert.Equal("NTFS", modified[1].Value("Format"));
        Assert.Equal("500", UnattendTestData.Generate(UnattendScenario.MediaInstall, options)
            .RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "CreatePartition").ElementAt(1).Value("Size"));
    }

    [Fact]
    public void Recovery_partition_attributes_are_set_by_a_specialize_command()
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);
        var commands = document.Commands("specialize");

        Assert.Equal([UnattendGenerator.RecoveryAttributesCommand], commands);
        Assert.True(UnattendGenerator.RecoveryAttributesCommand.Length <= UnattendValidation.MaxCommandPathLength);
        Assert.Contains("NTL-UNATT-044", document.Issues.Codes(IssueSeverity.Info));
        ScriptChecks.AssertPowerShell40(UnattendGenerator.RecoveryAttributesScript);
    }

    [Theory]
    [InlineData("de94bba4-06d1-4d40-a16a-bfd50179d6ac", true, true)]
    [InlineData("DE94BBA4-06D1-4D40-A16A-BFD50179D6AC", true, true)]
    [InlineData("de94bba4-06d1-4d40-a16a-bfd50179d6ac", false, false)]
    [InlineData("0x27", true, false)]
    public void Recovery_partition_of_a_fragment_gets_its_attributes_too(string typeId, bool enabled, bool expected)
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.None;
        options.Fragments.Add(new UnattendFragment
        {
            Name = "Partitions",
            Pass = UnattendPass.WindowsPE,
            Enabled = enabled,
            Xml = "<component name=\"Microsoft-Windows-Setup\"><DiskConfiguration><Disk wcm:action=\"add\"><DiskID>0</DiskID><ModifyPartitions>"
                + $"<ModifyPartition wcm:action=\"add\"><Order>1</Order><PartitionID>4</PartitionID><TypeID>{typeId}</TypeID></ModifyPartition>"
                + "</ModifyPartitions></Disk></DiskConfiguration></component>",
        });

        var commands = UnattendTestData.Generate(UnattendScenario.MediaInstall, options).Commands("specialize");

        Assert.Equal(expected, commands.Contains(UnattendGenerator.RecoveryAttributesCommand));
    }

    [Fact]
    public void Gpt_layout_without_recovery_needs_no_attribute_command()
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGpt;

        Assert.Empty(UnattendTestData.Generate(UnattendScenario.MediaInstall, options).Commands("specialize"));
    }

    [Theory]
    [InlineData(0, 1024, "NTL-UNATT-042", IssueSeverity.Error)]
    [InlineData(100, 1024, "NTL-UNATT-043", IssueSeverity.Warning)]
    [InlineData(300, 200, "NTL-UNATT-043", IssueSeverity.Warning)]
    public void Partition_sizes_are_checked(int efi, int recovery, string code, IssueSeverity severity)
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGptWithRecovery;
        options.EfiPartitionSizeMb = efi;
        options.RecoveryPartitionSizeMb = recovery;

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);

        Assert.Contains(code, document.Issues.Codes(severity));
        Assert.Equal(severity == IssueSeverity.Error, document.ToXDocument().Descendants(UnattendTestData.Ns + "DiskConfiguration").Any() == false);
    }

    [Fact]
    public void Recent_setup_and_unstable_disk_numbers_are_reported()
    {
        var options = UnattendTestData.Minimal();
        options.DiskLayout = DiskLayoutKind.UefiGpt;
        options.WipeDisk = false;

        var recent = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, build: 26100);
        var older = UnattendTestData.Generate(UnattendScenario.MediaInstall, options, build: 22631);

        Assert.Contains("NTL-UNATT-045", recent.Issues.Codes(IssueSeverity.Info));
        Assert.DoesNotContain("NTL-UNATT-045", older.Issues.Codes());
        Assert.Contains("NTL-UNATT-041", older.Issues.Codes(IssueSeverity.Info));
        Assert.Contains("NTL-UNATT-040", older.Issues.Codes(IssueSeverity.Warning));
    }

    // ----- Commandes -----

    [Fact]
    public void Hardware_bypass_writes_the_labconfig_values_first()
    {
        var options = UnattendTestData.Minimal();
        options.BypassHardwareRequirements = true;
        options.WinPECommands.Add(new UnattendCommand { Order = 1, CommandLine = "cmd.exe /c echo preset" });
        options.WinPECommands.Add(new UnattendCommand { Enabled = false, CommandLine = "cmd.exe /c echo inactive" });

        var document = UnattendTestData.Generate(
            UnattendScenario.MediaInstall,
            options,
            extraWinPE: [new UnattendCommand { CommandLine = "cmd.exe /c echo module" }]);
        var orders = document.RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "RunSynchronousCommand").Select(c => c.Value("Order"));

        Assert.Equal(
            [
                "reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v BypassTPMCheck /t REG_DWORD /d 1 /f",
                "reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v BypassSecureBootCheck /t REG_DWORD /d 1 /f",
                "reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v BypassRAMCheck /t REG_DWORD /d 1 /f",
                "reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v BypassStorageCheck /t REG_DWORD /d 1 /f",
                "reg.exe add \"HKLM\\SYSTEM\\Setup\\LabConfig\" /v BypassCPUCheck /t REG_DWORD /d 1 /f",
                "cmd.exe /c echo preset",
                "cmd.exe /c echo module",
            ],
            document.Commands("windowsPE"));
        Assert.Equal(["1", "2", "3", "4", "5", "6", "7"], orders);
    }

    [Fact]
    public void Preset_commands_are_sorted_by_order_then_renumbered_after_generated_ones()
    {
        var options = UnattendTestData.Minimal();
        options.BypassNetworkRequirement = true;
        options.SpecializeCommands.Add(new UnattendCommand { Order = 20, CommandLine = "cmd.exe /c echo second" });
        options.SpecializeCommands.Add(new UnattendCommand { Order = 10, CommandLine = "cmd.exe /c echo first", WillReboot = "Never" });

        var document = UnattendTestData.Generate(
            UnattendScenario.ImageEmbedded,
            options,
            extraSpecialize: [new UnattendCommand { CommandLine = "cmd.exe /c echo module" }]);
        var commands = document.RequiredComponent("specialize", "Microsoft-Windows-Deployment").Descendants(UnattendTestData.Ns + "RunSynchronousCommand").ToList();

        Assert.Equal(
            [UnattendGenerator.BypassNroCommand, "cmd.exe /c echo first", "cmd.exe /c echo second", "cmd.exe /c echo module"],
            document.Commands("specialize"));
        Assert.Equal(["1", "2", "3", "4"], commands.Select(c => c.Value("Order")));
        Assert.Equal("Never", commands[1].Value("WillReboot"));
        Assert.Contains("NTL-UNATT-081", document.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Invalid_commands_are_dropped_and_reported()
    {
        var options = UnattendTestData.Minimal();
        options.SpecializeCommands.Add(new UnattendCommand { CommandLine = "   " });
        options.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c " + new string('x', 300) });
        options.SpecializeCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c echo ok", WillReboot = "Parfois" });

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Contains("NTL-UNATT-060", document.Issues.Codes());
        Assert.Contains("NTL-UNATT-062", document.Issues.Codes());
        Assert.Contains("NTL-UNATT-063", document.Issues.Codes());
        Assert.DoesNotContain(document.Commands("specialize"), c => c.Length > UnattendValidation.MaxCommandPathLength);
    }

    /// <summary>Commandes générées par le module : elles ne passent pas par la validation des commandes du preset.</summary>
    public static TheoryData<string> GeneratedCommands => new()
    {
        UnattendGenerator.EnableAdministratorCommand,
        UnattendGenerator.BypassNroCommand,
        UnattendGenerator.DisableLuaCommand,
        UnattendGenerator.RecoveryAttributesCommand,
        UnattendGenerator.ResetAutoLogonCountCommand,
    };

    [Theory]
    [MemberData(nameof(GeneratedCommands))]
    public void Generated_commands_fit_in_a_command_element(string command)
    {
        Assert.InRange(command.Length, 1, UnattendValidation.MaxCommandPathLength);
        Assert.Equal(command.Trim(), command);
        Assert.DoesNotContain(command, c => char.IsControl(c) || c > '\u007f');
    }

    [Theory]
    [InlineData(UnattendGenerator.EnableAdministratorCommand)]
    [InlineData(UnattendGenerator.RecoveryAttributesCommand)]
    public void Generated_powershell_commands_are_windows_powershell_51(string command)
    {
        const string prefix = "powershell.exe -NoProfile -NonInteractive -Command \"";
        Assert.StartsWith(prefix, command, StringComparison.Ordinal);
        Assert.EndsWith("\"", command, StringComparison.Ordinal);

        var script = command[prefix.Length..^1];
        Assert.DoesNotContain('"', script);
        ScriptChecks.AssertPowerShell40(script);
    }

    [Fact]
    public void First_logon_commands_keep_their_attributes()
    {
        var options = UnattendTestData.Minimal();
        options.FirstLogonCommands.Add(new UnattendCommand { CommandLine = "cmd.exe /c pause", Description = "Pause", RequiresUserInput = true });

        var command = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options)
            .RequiredComponent("oobeSystem", Shell).Descendants(UnattendTestData.Ns + "SynchronousCommand").Single();

        Assert.Equal("add", (string?)command.Attribute(UnattendTestData.Wcm + "action"));
        Assert.Equal(["Order", "CommandLine", "Description", "RequiresUserInput"], command.ChildNames());
        Assert.Equal("true", command.Value("RequiresUserInput"));
    }

    // ----- Réglages de specialize -----

    [Fact]
    public void Remote_desktop_enables_the_service_the_firewall_group_and_nla()
    {
        var options = UnattendTestData.Minimal();
        options.EnableRemoteDesktop = true;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        var group = document.RequiredComponent("specialize", "Networking-MPSSVC-Svc").Descendants(UnattendTestData.Ns + "FirewallGroup").Single();

        Assert.Equal("false", document.RequiredComponent("specialize", "Microsoft-Windows-TerminalServices-LocalSessionManager").Value("fDenyTSConnections"));
        Assert.Equal("1", document.RequiredComponent("specialize", "Microsoft-Windows-TerminalServices-RDP-WinStationExtensions").Value("UserAuthentication"));
        Assert.Equal("RemoteDesktop", (string?)group.Attribute(UnattendTestData.Wcm + "keyValue"));
        Assert.Equal("true", group.Value("Active"));
        Assert.Equal("@FirewallAPI.dll,-28752", group.Value("Group"));
        Assert.Equal("all", group.Value("Profile"));

        options.RemoteDesktopRequireNla = false;
        var withoutNla = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        Assert.Equal("0", withoutNla.RequiredComponent("specialize", "Microsoft-Windows-TerminalServices-RDP-WinStationExtensions").Value("UserAuthentication"));
        Assert.Contains("NTL-UNATT-085", withoutNla.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Ceip_and_activation_settings()
    {
        var options = UnattendTestData.Minimal();
        options.SkipAutoActivation = true;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("0", document.RequiredComponent("specialize", "Microsoft-Windows-SQMApi").Value("CEIPEnabled"));
        Assert.Equal("true", document.RequiredComponent("specialize", "Microsoft-Windows-Security-SPP-UX").Value("SkipAutoActivation"));

        options.DisableCeip = false;
        options.SkipAutoActivation = false;
        var defaults = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        Assert.Null(defaults.Component("specialize", "Microsoft-Windows-SQMApi"));
        Assert.Null(defaults.Component("specialize", "Microsoft-Windows-Security-SPP-UX"));
    }

    [Fact]
    public void Uac_is_disabled_in_offline_servicing_for_media_and_by_registry_otherwise()
    {
        var options = UnattendTestData.Minimal();
        options.DisableUac = true;

        var media = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);
        var embedded = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("false", media.RequiredComponent("offlineServicing", "Microsoft-Windows-LUA-Settings").Value("EnableLUA"));
        Assert.Empty(media.Commands("specialize"));
        Assert.Equal([UnattendGenerator.DisableLuaCommand], embedded.Commands("specialize"));
        Assert.Contains("NTL-UNATT-082", embedded.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Driver_paths_are_numbered_keyed_items()
    {
        var options = UnattendTestData.Minimal();
        options.WinPEDriverPaths.AddRange([@"D:\Drivers", @"\\srv\drivers$\x64", @"d:\drivers", ""]);

        var document = UnattendTestData.Generate(UnattendScenario.MediaInstall, options);
        var items = document.RequiredComponent("windowsPE", "Microsoft-Windows-PnpCustomizationsWinPE").Descendants(UnattendTestData.Ns + "PathAndCredentials").ToList();

        Assert.Equal(["1", "2"], items.Select(i => (string?)i.Attribute(UnattendTestData.Wcm + "keyValue")));
        Assert.Equal([@"D:\Drivers", @"\\srv\drivers$\x64"], items.Select(i => i.Value("Path")));
        Assert.Contains("NTL-UNATT-065", document.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Dynamic_update_can_be_disabled()
    {
        var options = UnattendTestData.Minimal();
        options.DisableDynamicUpdate = true;

        var setup = UnattendTestData.Generate(UnattendScenario.MediaInstall, options).RequiredComponent("windowsPE", Setup);

        Assert.Equal("false", setup.Value("DynamicUpdate/Enable"));
        Assert.Equal("Never", setup.Value("DynamicUpdate/WillShowUI"));
    }

    // ----- Comptes, OOBE -----

    [Fact]
    public void Oobe_pages_are_hidden_as_configured()
    {
        var options = UnattendTestData.ReferenceOptions();
        options.ProtectYourPc = ProtectYourPcLevel.Recommended;

        var oobe = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options).RequiredComponent("oobeSystem", Shell).Element(UnattendTestData.Ns + "OOBE")!;

        Assert.Equal(
            ["HideEULAPage", "HideLocalAccountScreen", "HideOEMRegistrationScreen", "HideOnlineAccountScreens", "HideWirelessSetupInOOBE", "ProtectYourPC"],
            oobe.ChildNames());
        Assert.All(oobe.Elements().Take(5), e => Assert.Equal("true", e.Value));
        Assert.Equal("1", oobe.Value("ProtectYourPC"));
    }

    /// <summary>Un poste sans réseau ne s'arrête pas devant la page « Connexion à un réseau » s'il a déjà un compte.</summary>
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, null, false)]
    [InlineData(false, true, true)]
    public void Network_page_is_hidden_when_an_account_is_provided(bool account, bool? choice, bool hidden)
    {
        var options = account ? UnattendTestData.ReferenceOptions() : UnattendTestData.Minimal();
        options.HideWirelessSetup = choice;

        var oobe = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options).RequiredComponent("oobeSystem", Shell).Element(UnattendTestData.Ns + "OOBE")!;

        Assert.Equal(hidden ? "true" : "false", oobe.Value("HideWirelessSetupInOOBE"));
        Assert.Equal(account, UnattendAccounts.AreProvided(options, new DomainJoinOptions(), isServer: false));
    }

    [Fact]
    public void Local_account_screen_stays_visible_without_any_account()
    {
        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, UnattendTestData.Minimal());

        Assert.Equal("false", document.RequiredComponent("oobeSystem", Shell).Value("OOBE/HideLocalAccountScreen"));
        Assert.Contains("NTL-UNATT-086", document.Issues.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Local_accounts_are_added_with_groups_and_hidden_passwords()
    {
        var options = UnattendTestData.Minimal();
        options.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain("admin"), Description = "Support" });
        options.LocalAccounts.Add(new LocalAccount { Name = "eleve", Password = SecretValue.FromPlain("P@ss"), IsAdministrator = false });
        options.LocalAccounts.Add(new LocalAccount { Name = "ADMIN", Password = SecretValue.FromPlain("x") });
        options.LocalAccounts.Add(new LocalAccount { Name = "bad/name" });

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        var accounts = document.RequiredComponent("oobeSystem", Shell).Descendants(UnattendTestData.Ns + "LocalAccount").ToList();

        Assert.Equal(["admin", "eleve"], accounts.Select(a => a.Value("Name")));
        Assert.All(accounts, a => Assert.Equal("add", (string?)a.Attribute(UnattendTestData.Wcm + "action")));
        Assert.Equal(["Administrators", "Users"], accounts.Select(a => a.Value("Group")));
        Assert.Equal("Support", accounts[0].Value("Description"));
        Assert.Equal("YQBkAG0AaQBuAFAAYQBzAHMAdwBvAHIAZAA=", accounts[0].Value("Password/Value"));
        Assert.Equal("false", accounts[0].Value("Password/PlainText"));
        Assert.Contains("NTL-UNATT-021", document.Issues.Codes(IssueSeverity.Error));
        Assert.Contains("NTL-UNATT-020", document.Issues.Codes(IssueSeverity.Error));
        Assert.True(document.ContainsSecrets);
        Assert.DoesNotContain(">admin<", document.Text.Replace("<Name>admin</Name>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_text_passwords_when_hiding_is_disabled()
    {
        var options = UnattendTestData.ReferenceOptions();
        options.HidePasswords = false;

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        var account = document.RequiredComponent("oobeSystem", Shell).Descendants(UnattendTestData.Ns + "LocalAccount").Single();

        Assert.Equal("P@ss", account.Value("Password/Value"));
        Assert.Equal("true", account.Value("Password/PlainText"));
        Assert.Contains("NTL-UNATT-027", document.Issues.Codes(IssueSeverity.Info));
    }

    [Fact]
    public void Account_without_password_gets_an_empty_hidden_password()
    {
        var options = UnattendTestData.Minimal();
        options.LocalAccounts.Add(new LocalAccount { Name = "kiosque" });

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal("UABhAHMAcwB3AG8AcgBkAA==", document.RequiredComponent("oobeSystem", Shell).Descendants(UnattendTestData.Ns + "LocalAccount").Single().Value("Password/Value"));
        Assert.Contains("NTL-UNATT-023", document.Issues.Codes(IssueSeverity.Warning));
        Assert.False(document.ContainsSecrets);
    }

    [Fact]
    public void Built_in_administrator_password_and_activation()
    {
        var options = UnattendTestData.Minimal();
        options.EnableBuiltInAdministrator = true;
        options.AdministratorPassword = SecretValue.FromPlain("admin");

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Equal(
            "YQBkAG0AaQBuAEEAZABtAGkAbgBpAHMAdAByAGEAdABvAHIAUABhAHMAcwB3AG8AcgBkAA==",
            document.RequiredComponent("oobeSystem", Shell).Value("UserAccounts/AdministratorPassword/Value"));
        Assert.Equal([UnattendGenerator.EnableAdministratorCommand], document.Commands("specialize"));
        ScriptChecks.AssertPowerShell40(UnattendGenerator.EnableAdministratorCommand["powershell.exe -NoProfile -NonInteractive -Command \"".Length..^1]);

        options.AdministratorPassword = null;
        Assert.Contains("NTL-UNATT-028", UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options).Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Auto_logon_reuses_the_account_password_and_stops_after_the_first_logon()
    {
        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, UnattendTestData.ReferenceOptions());
        var autoLogon = document.RequiredComponent("oobeSystem", Shell).Element(UnattendTestData.Ns + "AutoLogon")!;

        Assert.Equal("itadmin", autoLogon.Value("Username"));
        Assert.Equal("true", autoLogon.Value("Enabled"));
        Assert.Equal("1", autoLogon.Value("LogonCount"));
        Assert.Equal("UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA", autoLogon.Value("Password/Value"));
        Assert.Equal(UnattendGenerator.ResetAutoLogonCountCommand, document.Commands("oobeSystem")[0]);
    }

    [Fact]
    public void Domain_auto_logon_password_stays_in_plain_text()
    {
        var options = UnattendTestData.Minimal();
        options.AutoLogon = new AutoLogonOptions { Enabled = true, Username = "kiosk", Domain = "CORP", Password = SecretValue.FromPlain("K1osk"), LogonCount = 3 };

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);
        var autoLogon = document.RequiredComponent("oobeSystem", Shell).Element(UnattendTestData.Ns + "AutoLogon")!;

        Assert.Equal("CORP", autoLogon.Value("Domain"));
        Assert.Equal("K1osk", autoLogon.Value("Password/Value"));
        Assert.Equal("true", autoLogon.Value("Password/PlainText"));

        // Windows en ajoute une.
        Assert.Equal("2", autoLogon.Value("LogonCount"));
        Assert.DoesNotContain(UnattendGenerator.ResetAutoLogonCountCommand, document.Commands("oobeSystem"));
    }

    /// <summary>Une seule ouverture : le compteur n'est pas remis à zéro quand la post-installation le garde jusqu'à sa fin.</summary>
    [Theory]
    [InlineData(false, "0x0")]
    [InlineData(true, "0x1")]
    public void Single_auto_logon_is_ended_by_its_command_unless_the_post_installation_does_it(bool kept, string expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var key = @"HKCU\Software\NTLikeTests\" + Guid.NewGuid().ToString("N");
        try
        {
            Run($"/d /c reg add \"{key}\" /v AutoLogonCount /t REG_DWORD /d 1 /f");
            if (kept)
            {
                Run($"/d /c reg add \"{key}\" /v NTLikeAutoLogonCount /t REG_DWORD /d 0 /f");
            }

            var command = UnattendGenerator.ResetAutoLogonCountCommand.Replace(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", key, StringComparison.Ordinal);
            Run(command["cmd.exe ".Length..]);

            Assert.Matches($@"AutoLogonCount\s+REG_DWORD\s+{expected}\b", Run($"/d /c reg query \"{key}\" /v AutoLogonCount"));
        }
        finally
        {
            Run($"/d /c reg delete \"{key}\" /f");
        }

        static string Run(string arguments)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", arguments) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output;
        }
    }

    [Fact]
    public void Auto_logon_errors_are_reported()
    {
        var options = UnattendTestData.Minimal();
        options.AutoLogon = new AutoLogonOptions { Enabled = true };
        var missing = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        options.AutoLogon = new AutoLogonOptions { Enabled = true, Username = "inconnu", LogonCount = 0 };
        var unknown = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Null(missing.RequiredComponent("oobeSystem", Shell).Element(UnattendTestData.Ns + "AutoLogon"));
        Assert.Contains("NTL-UNATT-024", missing.Issues.Codes(IssueSeverity.Error));
        Assert.Contains("NTL-UNATT-025", unknown.Issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-UNATT-026", unknown.Issues.Codes(IssueSeverity.Warning));
    }

    [Fact]
    public void Secret_resolution_failure_is_reported_without_throwing()
    {
        var options = UnattendTestData.Minimal();
        options.LocalAccounts.Add(new LocalAccount { Name = "itadmin", Password = SecretValue.FromEnvironment("NTLIKE_TEST_UNDEFINED_VARIABLE_4242") });

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options);

        Assert.Contains("NTL-SECRET-001", document.Issues.Codes(IssueSeverity.Error));
    }

    // ----- Langue -----

    [Fact]
    public void Regional_values_are_validated_against_the_catalogs()
    {
        var options = UnattendTestData.Minimal();
        options.UILanguage = "ar-AE";
        options.InputLocale = "040C:0000040C";
        options.SystemLocale = "fr_FR";
        options.TimeZone = "Europe/Paris";

        var document = UnattendTestData.Generate(UnattendScenario.ImageEmbedded, options, image: TestContexts.Windows11Pro());
        var international = document.RequiredComponent("oobeSystem", "Microsoft-Windows-International-Core");

        Assert.Equal("040c:0000040c", international.Value("InputLocale"));
        Assert.Null(international.Value("SystemLocale"));
        Assert.Contains("NTL-UNATT-050", document.Issues.Codes(IssueSeverity.Error));
        Assert.Contains("NTL-UNATT-053", document.Issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-UNATT-054", document.Issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-UNATT-055", document.Issues.Codes(IssueSeverity.Warning));
    }

    // ----- WDS -----

    [Fact]
    public void Wds_client_without_credentials_or_image_lets_the_client_ask()
    {
        var document = UnattendTestData.Generate(UnattendScenario.WdsClient, UnattendTestData.Minimal(), build: 22621, wds: new WdsClientSettings());
        var setup = document.RequiredComponent("windowsPE", Setup);

        Assert.Null(setup.Element(UnattendTestData.Ns + "WindowsDeploymentServices"));
        Assert.Contains("NTL-UNATT-073", document.Issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-UNATT-075", document.Issues.Codes(IssueSeverity.Warning));
        Assert.Contains("NTL-UNATT-074", document.Issues.Codes(IssueSeverity.Info));
        Assert.False(document.ContainsSecrets);
    }

    [Fact]
    public void Wds_client_never_receives_an_unpublished_product_key()
    {
        var options = UnattendTestData.Minimal();
        options.ProductKey = "ABCDE-FGHIJ-KLMNO-PQRST-UVWXY";
        var custom = UnattendTestData.Generate(UnattendScenario.WdsClient, options);

        options.ProductKey = "W269N-WFGWX-YVC9B-4J6C9-T83GX";
        var published = UnattendTestData.Generate(UnattendScenario.WdsClient, options);

        Assert.DoesNotContain("ABCDE", custom.Text, StringComparison.Ordinal);
        Assert.False(custom.ContainsSecrets);
        Assert.Contains("NTL-UNATT-076", custom.Issues.Codes(IssueSeverity.Warning));
        Assert.Equal("W269N-WFGWX-YVC9B-4J6C9-T83GX", published.RequiredComponent("windowsPE", Setup).Value("UserData/ProductKey/Key"));
        Assert.DoesNotContain("NTL-UNATT-076", published.Issues.Codes());
    }

    [Fact]
    public void Wds_account_without_password_omits_the_password_element()
    {
        var document = UnattendTestData.Generate(
            UnattendScenario.WdsClient,
            UnattendTestData.Minimal(),
            wds: new WdsClientSettings { Username = "svc-wds", ImageName = "Windows 10 Pro" });
        var credentials = document.RequiredComponent("windowsPE", Setup).Descendants(UnattendTestData.Ns + "Credentials").Single();

        Assert.Equal(["Username"], credentials.ChildNames());
        Assert.Equal("NTLike", document.RequiredComponent("windowsPE", Setup).Value("WindowsDeploymentServices/ImageSelection/InstallImage/ImageGroup"));
        Assert.False(document.ContainsSecrets);
    }
}
