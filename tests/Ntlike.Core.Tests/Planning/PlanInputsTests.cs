using System.Text;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Planning;

public class PlanInputsTests
{
    [Fact]
    public void InMemoryInputs_ReadTextDetectsBomsAndIgnoresCase()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Presets\a.reg", "Windows Registry Editor Version 5.00", Encoding.Unicode)
            .AddText(@"D:\Presets\b.txt", "été", new UTF8Encoding(true))
            .AddText(@"D:\Presets\c.txt", "plain");

        Assert.Equal("Windows Registry Editor Version 5.00", inputs.TryReadText(@"d:\presets\A.REG"));
        Assert.Equal("été", inputs.TryReadText(@"D:/Presets/b.txt"));
        Assert.Equal("plain", inputs.TryReadText(@"D:\Presets\c.txt"));
        Assert.Null(inputs.TryReadText(@"D:\Presets\missing.txt"));
        Assert.True(inputs.DirectoryExists(@"D:\Presets\"));
        Assert.False(inputs.DirectoryExists(@"D:\Pre"));
    }

    [Fact]
    public void InMemoryInputs_EnumerateFilesHonoursPatternAndRecursion()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\Drivers\net\e1d.inf", "x")
            .AddText(@"D:\Drivers\net\e1d.sys", "x")
            .AddText(@"D:\Drivers\top.INF", "x");

        Assert.Equal([@"D:\Drivers\net\e1d.inf", @"D:\Drivers\top.INF"], inputs.EnumerateFiles(@"D:\Drivers", "*.inf", recurse: true));
        Assert.Equal([@"D:\Drivers\top.INF"], inputs.EnumerateFiles(@"D:\Drivers", "*.inf", recurse: false));
        Assert.Empty(inputs.EnumerateFiles(@"E:\None", "*", recurse: true));
    }

    [Fact]
    public void EveryReading_SaysAllThatTheDiskSays()
    {
        Assert.Contains("DriverPackPlanInputs", PlanInputsGuard.Types(typeof(IPlanInputs).Assembly));
        Assert.Empty(PlanInputsGuard.Missing(typeof(IPlanInputs).Assembly));
    }

    [Fact]
    public void NoPlanInputs_IsUnavailable()
    {
        Assert.False(NoPlanInputs.Instance.IsAvailable);
        var context = TestContexts.Create();
        Assert.Same(NoPlanInputs.Instance, context.Inputs);
    }

    [Fact]
    public void PresetToken_UsesPresetDirectoryOrWorkspace()
    {
        var request = TestContexts.IsoRequest(1);
        request.PresetDirectory = @"D:\Presets\";
        Assert.Equal(@"D:\Presets\drivers", TestContexts.Create(request: request).ExpandTokens(@"{preset}\drivers"));
        Assert.Equal(@"C:\NTLike\drivers", TestContexts.Create().ExpandTokens(@"{preset}\drivers"));
    }

    [Fact]
    public void OnlyIfKeyExists_SkipsMissingKeysAndSurvivesControlSetResolution()
    {
        var editor = new InMemoryRegistryEditor();
        editor.Set(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Services\DiagTrack", "Start", RegistryValueType.DWord, "2");
        var operations = ControlSetResolver.Resolve(
            [
                new RegistryOperation { Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\DiagTrack", Name = "Start", Data = "4", OnlyIfKeyExists = true },
                new RegistryOperation { Key = @"HKLM\NTLIKE_SYSTEM\{ControlSet}\Services\Absent", Name = "Start", Data = "4", OnlyIfKeyExists = true },
            ],
            key => editor.ReadDword(key, "Current"));

        Assert.All(operations, o => Assert.True(o.OnlyIfKeyExists));
        editor.Apply(operations, verify: true);

        Assert.Equal(4u, editor.ReadDword(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Services\DiagTrack", "Start"));
        Assert.False(editor.KeyExists(@"HKLM\NTLIKE_SYSTEM\ControlSet001\Services\Absent"));
        Assert.Single(editor.Applied);
    }
}
