using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Registry;

public class UserClassesHookBuilderTests
{
    private const string Clsid = @"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    [Fact]
    public void Hook_runs_at_the_end_of_the_first_logon_and_continues_on_error()
    {
        var hook = UserClassesHookBuilder.CreateHook([RegistryOperation.SetString(Clsid + @"\InprocServer32", null, string.Empty)], order: 7);

        Assert.Equal(UserClassesHookBuilder.HookLabel, hook.Label);
        Assert.Equal(PostSetupHookStage.Final, hook.Stage);
        Assert.Equal(7, hook.Order);
        Assert.True(hook.ContinueOnError);
        Assert.False(hook.ContainsSecret);
        Assert.Contains("[Microsoft.Win32.Registry]::CurrentUser", hook.PowerShell);
    }

    [Fact]
    public void Script_covers_every_operation_kind_and_is_valid_powershell_51()
    {
        var script = UserClassesHookBuilder.BuildScript(
        [
            RegistryOperation.SetString(Clsid + @"\InprocServer32", null, string.Empty),
            RegistryOperation.SetString(@"HKCU\Software\Classes\.ntlike", "Nom", "l'été ‘cité’ $env:TEMP `n"),
            RegistryOperation.SetString(@"HKCU\Software\Classes\.ntlike", "Expand", "%SystemRoot%", RegistryValueType.ExpandString),
            RegistryOperation.SetString(@"HKCU\Software\Classes\.ntlike", "Liste", "a\nb", RegistryValueType.MultiString),
            RegistryOperation.SetString(@"HKCU\Software\Classes\.ntlike", "Nul", "a\0b"),
            new RegistryOperation { Key = @"HKCU\Software\Classes\.ntlike", Name = "Dword", Type = RegistryValueType.DWord, Data = "0xFFFFFFFF" },
            new RegistryOperation { Key = @"HKCU\Software\Classes\.ntlike", Name = "Qword", Type = RegistryValueType.QWord, Data = "0x8000000000000000" },
            new RegistryOperation { Key = @"HKCU\Software\Classes\.ntlike", Name = "Binaire", Type = RegistryValueType.Binary, Data = "01,ff" },
            new RegistryOperation { Key = @"HKCU\Software\Classes\.ntlike", Name = "Aucun", Type = RegistryValueType.None, Data = string.Empty },
            new RegistryOperation { Kind = RegistryOperationKind.CreateKey, Key = @"HKCU\Software\Classes\ntlike.file" },
            RegistryOperation.DeleteValue(@"HKCU\Software\Classes\.ntlike", "Ancienne"),
            RegistryOperation.DeleteKey(@"HKCU\Software\Classes\ntlike.old"),
            new RegistryOperation { Key = @"HKCU\Software\Classes\Existing", Name = "Seul", Type = RegistryValueType.DWord, Data = "1", OnlyIfKeyExists = true },
        ]);

        ScriptChecks.AssertPowerShell40(script);
        Assert.DoesNotContain("\n", script.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.Contains(@"CreateSubKey('Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32')", script);
        Assert.Contains("SetValue('', '', [Microsoft.Win32.RegistryValueKind]::String)", script);
        Assert.Contains("SetValue('Nom', 'l''été ‘‘cité’’ $env:TEMP `n', [Microsoft.Win32.RegistryValueKind]::String)", script);
        Assert.Contains("SetValue('Expand', '%SystemRoot%', [Microsoft.Win32.RegistryValueKind]::ExpandString)", script);
        Assert.Contains("SetValue('Liste', [string[]]@('a', 'b'), [Microsoft.Win32.RegistryValueKind]::MultiString)", script);
        Assert.Contains("SetValue('Nul', ('a' + [string][char]0 + 'b'), [Microsoft.Win32.RegistryValueKind]::String)", script);
        Assert.Contains("SetValue('Dword', [int](-1), [Microsoft.Win32.RegistryValueKind]::DWord)", script);
        Assert.Contains("SetValue('Qword', [long](-9223372036854775808), [Microsoft.Win32.RegistryValueKind]::QWord)", script);
        Assert.Contains("SetValue('Binaire', [byte[]]@(0x01, 0xFF), [Microsoft.Win32.RegistryValueKind]::Binary)", script);
        Assert.Contains("SetValue('Aucun', [byte[]]@(), [Microsoft.Win32.RegistryValueKind]::None)", script);
        Assert.Contains(@"$ntlikeClassesRoot.CreateSubKey('Software\Classes\ntlike.file').Close()", script);
        Assert.Contains("DeleteValue('Ancienne', $false)", script);
        Assert.Contains(@"$ntlikeClassesRoot.DeleteSubKeyTree('Software\Classes\ntlike.old', $false)", script);
        Assert.Contains(@"$ntlikeExisting = $ntlikeClassesRoot.OpenSubKey('Software\Classes\Existing')", script);
        Assert.Contains("throw (", script);
        Assert.DoesNotContain("exit", script, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Une écriture refusée est notée avec sa cause, accolades du CLSID comprises, et la suite est faite.</summary>
    [UnixPowerShellFact]
    public void A_refused_write_is_logged_and_the_next_ones_are_done()
    {
        var script = UserClassesHookBuilder.BuildScript(
        [
            RegistryOperation.SetString(Clsid + @"\InprocServer32", null, string.Empty),
            RegistryOperation.SetString(@"HKCU\Software\Classes\ntlike.file", "Nom", "x"),
        ]);
        const string CurrentUser = "[Microsoft.Win32.Registry]::CurrentUser";
        Assert.Contains(CurrentUser, script);
        const string Double = """
            $registry = New-Object psobject
            $registry | Add-Member ScriptMethod CreateSubKey {
                param($path)
                if ($path -like '*{*') { throw 'accès refusé' }
                [Console]::Out.WriteLine('CLE ' + $path)
                $key = New-Object psobject
                $key | Add-Member ScriptMethod SetValue { param($name, $value, $kind) }
                $key | Add-Member ScriptMethod Close { }
                return $key
            }
            function Write-NtlikeLog { param($Message, $Level) [Console]::Out.WriteLine($Message) }

            """;

        var run = PwshRunner.Run(Double + script.Replace(CurrentUser, "$registry", StringComparison.Ordinal));

        Assert.Contains(@"Échec de « HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32\(par défaut) » : ", run.Output);
        Assert.Contains("accès refusé", run.Output);
        Assert.Contains(@"CLE Software\Classes\ntlike.file", run.Output);
        Assert.Contains("1 opération(s)", run.Output);
    }

    [Fact]
    public void Operations_are_numbered_in_order()
    {
        var script = UserClassesHookBuilder.BuildScript(
        [
            RegistryOperation.SetDword(@"HKCU\Software\Classes\A", "X", 1),
            RegistryOperation.DeleteKey(@"HKCU\Software\Classes\B"),
        ]);

        var first = script.IndexOf(@"# 1. Écrire HKCU\Software\Classes\A\X", StringComparison.Ordinal);
        var second = script.IndexOf(@"# 2. Supprimer la clé HKCU\Software\Classes\B", StringComparison.Ordinal);
        Assert.True(first > 0 && second > first, script);
        Assert.Equal(2, script.Split("$ntlikeClassesFailures++").Length - 1);
    }

    [Fact]
    public void Forward_slash_is_kept_in_key_names()
    {
        var script = UserClassesHookBuilder.BuildScript([RegistryOperation.SetString(@"HKCU\Software\Classes\MIME\Database\Content Type\text/x-ntlike", "Extension", ".ntlike")]);

        Assert.Contains(@"CreateSubKey('Software\Classes\MIME\Database\Content Type\text/x-ntlike')", script);
    }

    [Theory]
    [InlineData(@"HKCU\Software\Microsoft")]
    [InlineData(@"HKLM\SOFTWARE\Classes\.txt")]
    [InlineData(@"HKCR\.txt")]
    [InlineData(@"HKLM\SAM\X")]
    public void Operations_outside_user_classes_are_rejected(string key)
    {
        var exception = Assert.Throws<ArgumentException>(() => UserClassesHookBuilder.BuildScript([RegistryOperation.SetDword(key, "X", 1)]));

        Assert.Contains("HKCU\\Software\\Classes", exception.Message);
    }

    [Fact]
    public void Invalid_operations_are_rejected()
    {
        var invalid = new RegistryOperation { Key = @"HKCU\Software\Classes\A", Name = "X", Type = RegistryValueType.DWord, Data = "abc" };

        Assert.Throws<ArgumentException>(() => UserClassesHookBuilder.BuildScript([invalid]));
        Assert.Throws<ArgumentException>(() => UserClassesHookBuilder.BuildScript([null!]));
        Assert.Throws<ArgumentNullException>(() => UserClassesHookBuilder.BuildScript(null!));
    }
}
