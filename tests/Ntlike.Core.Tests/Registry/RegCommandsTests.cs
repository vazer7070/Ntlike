using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Registry;

public class RegCommandsTests
{
    [Fact]
    public void Hive_commands_quote_their_arguments_and_unload_retries()
    {
        var context = TestContexts.Create();

        var load = RegCommands.Load(context, @"HKLM\NTLIKE_SOFTWARE", @"C:\Montage 1\SOFTWARE");
        var unload = RegCommands.Unload(context, @"HKLM\NTLIKE_SOFTWARE");

        Assert.Equal(@"load ""HKLM\NTLIKE_SOFTWARE"" ""C:\Montage 1\SOFTWARE""", load.Arguments);
        Assert.Equal(@"unload ""HKLM\NTLIKE_SOFTWARE""", unload.Arguments);
        Assert.Equal((5, 2), (unload.Retries, unload.RetryDelaySeconds));
        Assert.Equal(@"import ""C:\a b.reg""", RegCommands.Import(context, @"C:\a b.reg").Arguments);
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE", RegCommands.LoadedMountKey(load));
        Assert.Equal(@"HKLM\NTLIKE_SOFTWARE", RegCommands.UnloadedMountKey(unload));
        Assert.Null(RegCommands.UnloadedMountKey(load));
        Assert.Null(RegCommands.LoadedMountKey(unload));
    }

    [Theory]
    [InlineData(@"load HKLM\NTLIKE_PE_SYSTEM C:\SYSTEM", @"HKLM\NTLIKE_PE_SYSTEM")]
    [InlineData(@"LOAD ""hkey_local_machine\ntlike_default"" ""C:\DEFAULT""", @"HKLM\ntlike_default")]
    [InlineData(@"load HKLM\OFFLINE C:\SYSTEM", null)]
    [InlineData(@"load HKLM\NTLIKE_ C:\SYSTEM", null)]
    [InlineData(@"load HKU\NTLIKE_USER C:\NTUSER.DAT", null)]
    [InlineData(@"load ""HKLM\NTLIKE_SOFTWARE\Microsoft"" C:\SOFTWARE", null)]
    [InlineData(@"load ""HKLM\NTLIKE_SOFTWARE C:\SOFTWARE""", null)]
    [InlineData(@"import ""C:\load HKLM\NTLIKE_SOFTWARE.reg""", null)]
    [InlineData("", null)]
    public void Only_hives_mounted_under_ntlike_names_are_recognized(string arguments, string? expected) =>
        Assert.Equal(expected, RegCommands.LoadedMountKey(new RunProcessAction("reg.exe", arguments)));
}
