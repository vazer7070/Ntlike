using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Registry;

public class OfflineRegistryTranslatorTests
{
    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Policies\Microsoft", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft")]
    [InlineData(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Policies")]
    [InlineData(@"hklm\software\x", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\x")]
    [InlineData(@"HKLM\SOFTWARE", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack", OfflineHiveKind.System, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack")]
    [InlineData(@"HKLM\SYSTEM\currentcontrolset\Control", OfflineHiveKind.System, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control")]
    [InlineData(@"HKLM\SYSTEM\{ControlSet}\Control", OfflineHiveKind.System, @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control")]
    [InlineData(@"HKLM\SYSTEM\Setup\LabConfig", OfflineHiveKind.System, @"HKLM\NTLIKE_SYSTEM\Setup\LabConfig")]
    [InlineData(@"HKLM\SYSTEM\Select", OfflineHiveKind.System, @"HKLM\NTLIKE_SYSTEM\Select")]
    [InlineData(@"HKCU\Software\Microsoft\Windows", OfflineHiveKind.DefaultUser, @"HKLM\NTLIKE_DEFAULTUSER\Software\Microsoft\Windows")]
    [InlineData(@"HKEY_CURRENT_USER\Control Panel\Desktop", OfflineHiveKind.DefaultUser, @"HKLM\NTLIKE_DEFAULTUSER\Control Panel\Desktop")]
    [InlineData(@"HKCR\.txt\ShellNew", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Classes\.txt\ShellNew")]
    [InlineData(@"HKEY_CLASSES_ROOT\txtfilelegacy", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Classes\txtfilelegacy")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Classes\CLSID\{x}", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Classes\WOW6432Node\CLSID\{x}")]
    [InlineData(@"hklm\software\wow6432node\classes", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\Classes\WOW6432Node")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Contoso\Classes", OfflineHiveKind.Software, @"HKLM\NTLIKE_SOFTWARE\WOW6432Node\Contoso\Classes")]
    [InlineData(@"HKU\.DEFAULT\Control Panel\Desktop", OfflineHiveKind.Default, @"HKLM\NTLIKE_DEFAULT\Control Panel\Desktop")]
    [InlineData(@"HKEY_USERS\.DEFAULT\Software", OfflineHiveKind.Default, @"HKLM\NTLIKE_DEFAULT\Software")]
    [InlineData(@"HKU\S-1-5-18\Software", OfflineHiveKind.Default, @"HKLM\NTLIKE_DEFAULT\Software")]
    public void Translates_online_keys_to_mounted_hives(string key, OfflineHiveKind hive, string expected)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key);

        Assert.Equal(RegistryKeyDestination.OfflineHive, translation.Destination);
        Assert.Equal(hive, translation.Hive);
        Assert.Equal(expected, translation.OfflineKey);
        Assert.Null(translation.Issue);
        Assert.True(translation.IsSupported);
    }

    [Theory]
    [InlineData(@"\HKLM\SOFTWARE\X\")]
    [InlineData(@"HKLM\\SOFTWARE\\X")]
    [InlineData(@"HKLM/SOFTWARE/X")]
    [InlineData(@"Computer/HKEY_LOCAL_MACHINE/SOFTWARE/X/")]
    [InlineData(@"  HKLM\SOFTWARE\X  ")]
    [InlineData(@"Computer\HKEY_LOCAL_MACHINE\SOFTWARE\X")]
    [InlineData(@"Ordinateur\HKEY_LOCAL_MACHINE\SOFTWARE\X")]
    [InlineData(@"Registry::HKEY_LOCAL_MACHINE\SOFTWARE\X")]
    [InlineData(@"HKLM:\SOFTWARE\X")]
    public void Accepts_separator_and_prefix_variants(string key)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key);

        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE\X", translation.OfflineKey);
        Assert.Equal(@"HKLM\SOFTWARE\X", translation.NormalizedKey);
    }

    [Theory]
    [InlineData(@"HKCR\MIME\Database\Content Type\text/xml", @"HKLM\NTLIKE_SOFTWARE\Classes\MIME\Database\Content Type\text/xml")]
    [InlineData(
        @"HKLM:\SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Ciphers\RC4 128/128",
        @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\SecurityProviders\SCHANNEL\Ciphers\RC4 128/128")]
    public void Forward_slash_is_part_of_the_name_as_soon_as_a_backslash_separates(string key, string expected)
    {
        Assert.Equal(expected, OfflineRegistryTranslator.TranslateKey(key, forwardSlashIsSeparator: false).OfflineKey);
        Assert.Equal(expected, OfflineRegistryTranslator.TranslateKey(key).OfflineKey);
        Assert.EndsWith(key[(key.LastIndexOf('\\') + 1)..], OfflineRegistryTranslator.NormalizeKey(key), StringComparison.Ordinal);
    }

    [Fact]
    public void A_reg_file_never_separates_on_a_forward_slash() =>
        Assert.False(OfflineRegistryTranslator.TranslateKey("HKLM/SOFTWARE/X", forwardSlashIsSeparator: false).IsSupported);

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\X", @"HKLM\NTLIKE_PE_SOFTWARE\X")]
    [InlineData(@"HKLM\SYSTEM\Setup\LabConfig", @"HKLM\NTLIKE_PE_SYSTEM\Setup\LabConfig")]
    [InlineData(@"HKCU\Software\X", @"HKLM\NTLIKE_PE_DEFAULTUSER\Software\X")]
    public void Hive_scope_is_applied_to_the_mount_name(string key, string expected)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key, scope: "pe");

        Assert.Equal(expected, translation.OfflineKey);
    }

    [Theory]
    [InlineData(@"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32")]
    [InlineData(@"HKEY_CURRENT_USER\SOFTWARE\CLASSES\.txt", @"SOFTWARE\CLASSES\.txt")]
    [InlineData(@"HKCU\Software\Classes", @"Software\Classes")]
    public void User_classes_are_deferred_to_first_logon(string key, string relative)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key);

        Assert.Equal(RegistryKeyDestination.UserClassesAtFirstLogon, translation.Destination);
        Assert.Equal(relative, translation.UserRelativeKey);
        Assert.Null(translation.Hive);
        Assert.Null(translation.OfflineKey);
        Assert.True(translation.IsSupported);
        Assert.True(OfflineRegistryTranslator.IsUserClassesKey(key));
    }

    [Fact]
    public void Software_classes_of_the_machine_stay_offline()
    {
        Assert.False(OfflineRegistryTranslator.IsUserClassesKey(@"HKLM\SOFTWARE\Classes\CLSID"));
        Assert.False(OfflineRegistryTranslator.IsUserClassesKey(@"HKCU\Software\ClassesX"));
        Assert.Equal(@"HKLM\NTLIKE_DEFAULTUSER\Software\ClassesX", OfflineRegistryTranslator.TranslateKey(@"HKCU\Software\ClassesX").OfflineKey);
    }

    [Fact]
    public void Explicit_control_set_is_kept_with_an_information()
    {
        var translation = OfflineRegistryTranslator.TranslateKey(@"HKLM\SYSTEM\ControlSet002\Services\X");

        Assert.Equal(@"HKLM\NTLIKE_SYSTEM\ControlSet002\Services\X", translation.OfflineKey);
        Assert.True(translation.IsSupported);
        var issue = Assert.IsType<ValidationIssue>(translation.Issue);
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Equal(RegistryIssueCodes.ExplicitControlSet, issue.Code);
        Assert.Contains("ControlSet002", issue.Message);
        Assert.Contains("CurrentControlSet", issue.Detail);
    }

    [Theory]
    [InlineData(@"HKLM\HARDWARE\DESCRIPTION", RegistryIssueCodes.UnsupportedHive)]
    [InlineData(@"HKLM\BCD00000000\Objects", RegistryIssueCodes.UnsupportedHive)]
    [InlineData(@"HKCC\Software", RegistryIssueCodes.UnsupportedHive)]
    [InlineData(@"HKEY_CURRENT_CONFIG\System", RegistryIssueCodes.UnsupportedHive)]
    [InlineData(@"HKU\S-1-5-21-1-2-3-1001\Software", RegistryIssueCodes.UnsupportedHive)]
    [InlineData(@"HKU", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"HKLM", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\X", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"HKLM\Foo\Bar", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"HKXX\Software", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"HKEY_PERFORMANCE_DATA\X", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"SOFTWARE\Microsoft", RegistryIssueCodes.InvalidKey)]
    [InlineData("", RegistryIssueCodes.InvalidKey)]
    [InlineData(@"\\", RegistryIssueCodes.InvalidKey)]
    [InlineData("HKLM\\SOFTWARE\\A\tB", RegistryIssueCodes.InvalidKey)]
    public void Unsupported_keys_are_errors(string key, string code)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key);

        Assert.Equal(RegistryKeyDestination.Unsupported, translation.Destination);
        Assert.False(translation.IsSupported);
        Assert.Null(translation.OfflineKey);
        var issue = Assert.IsType<ValidationIssue>(translation.Issue);
        Assert.Equal(IssueSeverity.Error, issue.Severity);
        Assert.Equal(code, issue.Code);
        Assert.StartsWith("Clé ", issue.Message);
        Assert.StartsWith(key, issue.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"HKLM\SAM\SAM\Domains", OfflineHiveKind.Sam, @"HKLM\NTLIKE_SAM\SAM\Domains")]
    [InlineData(@"HKLM\Security\Policy", OfflineHiveKind.Security, @"HKLM\NTLIKE_SECURITY\Policy")]
    [InlineData(@"HKLM\COMPONENTS\X", OfflineHiveKind.Components, @"HKLM\NTLIKE_COMPONENTS\X")]
    [InlineData(@"HKLM\DRIVERS\DriverDatabase", OfflineHiveKind.Drivers, @"HKLM\NTLIKE_DRIVERS\DriverDatabase")]
    [InlineData(@"HKLM\ELAM\Microsoft", OfflineHiveKind.Elam, @"HKLM\NTLIKE_ELAM\Microsoft")]
    public void Hives_managed_by_windows_are_written_with_a_warning(string key, OfflineHiveKind hive, string expected)
    {
        var translation = OfflineRegistryTranslator.TranslateKey(key);

        Assert.True(translation.IsSupported);
        Assert.Equal(hive, translation.Hive);
        Assert.Equal(expected, translation.OfflineKey);
        var issue = Assert.IsType<ValidationIssue>(translation.Issue);
        Assert.Equal((IssueSeverity.Warning, RegistryIssueCodes.ProtectedHive), (issue.Severity, issue.Code));
    }

    [Fact]
    public void Batch_translation_lists_hives_and_keeps_order()
    {
        var operations = new[]
        {
            RegistryOperation.SetDword(@"HKCU\Software\A", "X", 1),
            RegistryOperation.SetDword(@"HKLM\SYSTEM\CurrentControlSet\Control\B", "Y", 2),
            RegistryOperation.SetString(@"HKCU\Software\Classes\CLSID\{1}", null, string.Empty),
            RegistryOperation.SetDword(@"HKLM\SOFTWARE\C", "Z", 3),
            RegistryOperation.DeleteValue(@"HKCU\Software\A", "W"),
        };

        var result = OfflineRegistryTranslator.Translate(operations);

        Assert.Equal([OfflineHiveKind.Software, OfflineHiveKind.System, OfflineHiveKind.DefaultUser], result.Hives);
        Assert.Equal(
            [@"HKLM\NTLIKE_DEFAULTUSER\Software\A", @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Control\B", @"HKLM\NTLIKE_SOFTWARE\C", @"HKLM\NTLIKE_DEFAULTUSER\Software\A"],
            result.OfflineOperations.Select(o => o.Key));
        Assert.Equal(@"HKCU\Software\Classes\CLSID\{1}", Assert.Single(result.UserClassesOperations).Key);
        Assert.Empty(result.Issues);
        Assert.False(result.HasErrors);
        Assert.Equal(@"HKCU\Software\A", operations[0].Key);
    }

    [Fact]
    public void Batch_translation_copies_every_field()
    {
        var operation = new RegistryOperation
        {
            Kind = RegistryOperationKind.SetValue,
            Key = @"HKLM\SYSTEM\CurrentControlSet\Services\X",
            Name = "Start",
            Type = RegistryValueType.DWord,
            Data = "4",
            Comment = "commentaire",
            OnlyIfKeyExists = true,
        };

        var copy = Assert.Single(OfflineRegistryTranslator.Translate([operation]).OfflineOperations);

        Assert.NotSame(operation, copy);
        Assert.Equal(RegistryOperationKind.SetValue, copy.Kind);
        Assert.Equal("Start", copy.Name);
        Assert.Equal(RegistryValueType.DWord, copy.Type);
        Assert.Equal("4", copy.Data);
        Assert.Equal("commentaire", copy.Comment);
        Assert.True(copy.OnlyIfKeyExists);
    }

    [Fact]
    public void Batch_translation_reports_unsupported_keys_and_skips_them()
    {
        var result = OfflineRegistryTranslator.Translate(
        [
            RegistryOperation.SetDword(@"HKLM\HARDWARE\X", "A", 1),
            RegistryOperation.SetDword(@"HKLM\SYSTEM\ControlSet001\Control\X", "B", 1),
            RegistryOperation.SetDword(@"HKLM\SOFTWARE\X", "C", 1),
        ]);

        Assert.True(result.HasErrors);
        Assert.Equal(2, result.Issues.Count);
        Assert.Contains(result.Issues, i => i.Code == RegistryIssueCodes.UnsupportedHive && i.Severity == IssueSeverity.Error);
        Assert.Contains(result.Issues, i => i.Code == RegistryIssueCodes.ExplicitControlSet && i.Severity == IssueSeverity.Info);
        Assert.Equal(2, result.OfflineOperations.Count);
        Assert.Equal([OfflineHiveKind.Software, OfflineHiveKind.System], result.Hives);
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE")]
    [InlineData(@"HKLM\SYSTEM")]
    [InlineData(@"HKLM\SAM")]
    [InlineData(@"HKCU")]
    public void Deleting_a_hive_root_is_refused(string key)
    {
        var result = OfflineRegistryTranslator.Translate([RegistryOperation.DeleteKey(key)]);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == RegistryIssueCodes.InvalidOperation && i.Message.Contains("racine", StringComparison.Ordinal));
        Assert.Empty(result.OfflineOperations);
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft")]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion")]
    [InlineData(@"HKLM\SOFTWARE\Policies")]
    [InlineData(@"HKCR")]
    [InlineData(@"HKLM\SOFTWARE\Classes\CLSID")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Classes")]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Classes\CLSID")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services")]
    [InlineData(@"HKLM\SYSTEM\ControlSet001\Control")]
    [InlineData(@"HKLM\SYSTEM\Select")]
    [InlineData(@"HKCU\Software")]
    [InlineData(@"HKCU\Control Panel")]
    [InlineData(@"HKU\.DEFAULT\Software\Microsoft")]
    [InlineData(@"HKCU\Software\Classes")]
    public void Deleting_essential_keys_is_a_warning(string key)
    {
        var result = OfflineRegistryTranslator.Translate([RegistryOperation.DeleteKey(key)]);

        Assert.False(result.HasErrors);
        Assert.Contains(result.Issues, i => i.Code == RegistryIssueCodes.EssentialKeyDeleted && i.Severity == IssueSeverity.Warning);
        Assert.Single(result.OfflineOperations.Concat(result.UserClassesOperations));
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\WindowsUpdate\Orchestrator\UScheduler_Oobe\OutlookUpdate")]
    [InlineData(@"HKLM\SYSTEM\CurrentControlSet\Services\DiagTrack")]
    [InlineData(@"HKCU\Software\Classes\CLSID\{x}")]
    public void Deleting_ordinary_keys_is_allowed(string key)
    {
        var result = OfflineRegistryTranslator.Translate([RegistryOperation.DeleteKey(key)]);

        Assert.False(result.HasErrors);
        Assert.Single(result.OfflineOperations.Concat(result.UserClassesOperations));
    }

    [Theory]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE", true)]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Microsoft\Windows", true)]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Classes\WOW6432Node\CLSID", true)]
    [InlineData(@"HKEY_LOCAL_MACHINE\NTLIKE_SYSTEM\ControlSet001\Services", true)]
    [InlineData(@"HKLM\NTLIKE_SYSTEM\{ControlSet}", true)]
    [InlineData(@"HKLM\NTLIKE_PE_SYSTEM\Setup", true)]
    [InlineData(@"HKLM\NTLIKE_DEFAULTUSER\Software", true)]
    [InlineData(@"HKLM\NTLIKE_SOFTWARE\Policies\Microsoft\Edge", false)]
    [InlineData(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Services\DiagTrack", false)]
    [InlineData(@"HKLM\SOFTWARE\Microsoft", false)]
    [InlineData(@"HKCU\Software", false)]
    public void Essential_mounted_keys_are_detected(string key, bool essential)
    {
        Assert.Equal(essential, OfflineRegistryTranslator.IsEssentialMountedKey(key));
    }

    [Theory]
    [InlineData(@"hkey_local_machine\software\x\", @"HKLM\software\x")]
    [InlineData(@"HKEY_CURRENT_USER", "HKCU")]
    [InlineData(@"HKCR/.txt", @"HKCR\.txt")]
    public void NormalizeKey_uses_short_roots(string key, string expected)
    {
        Assert.Equal(expected, OfflineRegistryTranslator.NormalizeKey(key));
    }

    [Fact]
    public void NormalizeKey_returns_null_for_invalid_keys()
    {
        Assert.Null(OfflineRegistryTranslator.NormalizeKey(@"FOO\Bar"));
        Assert.Null(OfflineRegistryTranslator.NormalizeKey("  "));
    }
}
