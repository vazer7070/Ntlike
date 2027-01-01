using System.Reflection;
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

    /// <summary>Le SDK écrit le commit du dépôt dans le programme : il dit d'où vient une image.</summary>
    [Fact]
    public void VersionCommand_NamesTheCommit()
    {
        var full = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+');

        var result = CreateTester().Run("version");

        Assert.Contains(full.Length == 2 ? $"{full[0]} ({full[1][..8]})" : full[0], result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownCommandFails()
    {
        var result = CreateTester().Run("does-not-exist");

        Assert.NotEqual(ExitCodes.Success, result.ExitCode);
    }
}
