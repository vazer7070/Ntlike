using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Testing;

namespace Ntlike.Cli.Tests;

/// <summary>Ctrl+C pendant une saisie : la commande s'arrête au premier appui, sans rien écrire ni contacter.</summary>
public sealed class InterruptionTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly TestConsole _errors = new TestConsole().Interactive();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly InterruptedConsole _console;

    public InterruptionTests() => _console = new InterruptedConsole(_errors, _cancellation.Cancel);

    public void Dispose()
    {
        _cancellation.Dispose();
        _errors.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task SecretOfThePreset()
    {
        using var host = new CliTestHost();
        var preset = TestPresets.WithSecrets();
        preset.Unattend.LocalAccounts[0].Password = SecretValue.PromptAtBuild("Mot de passe du compte admin");
        var output = _directory.File("autounattend.xml");

        await AssertInterruptedAsync(host, "Mot de passe du compte admin", "unattend", "generate", _directory.Save(preset), "-o", output);

        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task SecretOfAPlan()
    {
        using var host = new CliTestHost();
        var preset = TestPresets.WithSecrets();
        preset.Domain.Password = SecretValue.PromptAtBuild("Mot de passe de jonction");

        await AssertInterruptedAsync(host, "Mot de passe de jonction", "plan", _directory.Save(preset), "--source", @"D:\ISO\Win11.iso", "--resolve-secrets");
    }

    [Fact]
    public async Task SecretToProtect()
    {
        using var host = CliTestHost.Windows();

        await AssertInterruptedAsync(host, "Secret à chiffrer", "secret", "protect");
    }

    [Fact]
    public async Task FogToken()
    {
        using var host = new CliTestHost();
        using var server = new FakeFogServer();
        host.Services.AddSingleton<IFogClientFactory>(server);

        await AssertInterruptedAsync(host, "Jeton d'API FOG", "fog", "images", "--server", FakeFogServer.Url);

        Assert.Null(server.Options);
    }

    [Fact]
    public async Task ConfirmationOfATask()
    {
        using var host = new CliTestHost();
        using var server = new FakeFogServer();
        host.Services.AddSingleton<IFogClientFactory>(server);
        host.Host.Variables["FOG_JETON"] = TestPresets.FogToken;
        server
            .On("GET host/search/PC-001", """{"data":[{"id":12,"name":"PC-001","imageID":3}]}""")
            .On("GET host/12", """{"id":12,"name":"PC-001","imageID":3,"primac":"aa:bb:cc:dd:ee:ff"}""")
            .On("GET image/3", """{"id":3,"name":"win11","osID":9}""");

        await AssertInterruptedAsync(host, "Créer la tâche ?", "fog", "task", "deploy", "PC-001", "--server", FakeFogServer.Url, "--token-env", "FOG_JETON");

        Assert.All(server.Requests, r => Assert.Equal("GET", r.Method));
    }

    private async Task AssertInterruptedAsync(CliTestHost host, string question, params string[] args)
    {
        host.Services.AddSingleton(new ErrorConsole(_console));

        var result = await host.RunAsync(_cancellation.Token, args);

        Assert.True(_console.Asked, _errors.Output);
        Assert.Contains(question, _errors.Output);
        Assert.Contains("Opération annulée.", _errors.Output);
        Assert.Equal(ExitCodes.Cancelled, result.ExitCode);
        Assert.Equal(string.Empty, result.Output);
    }
}
