using Spectre.Console.Cli.Testing;

namespace Ntlike.Cli.Tests;

public class VersionCommandTests
{
    private static CommandAppTester CreateTester()
    {
        var app = new CommandAppTester(new TypeRegistrar(CliServices.Create()));
        app.Configure(Program.Configure);
        return app;
    }

    [Fact]
    public void VersionCommandSucceeds()
    {
        var result = CreateTester().Run("version");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("NTLike", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownCommandFails()
    {
        var result = CreateTester().Run("does-not-exist");

        Assert.NotEqual(ExitCodes.Success, result.ExitCode);
    }
}
