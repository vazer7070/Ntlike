using System.Security.Cryptography;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Execution;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Output;

/// <summary>
/// Construction réelle, d'une image à tous ses résultats. <c>NTLIKE_LINUX_SOURCE</c> : image ; <c>NTLIKE_LINUX_PRESET</c> : preset ;
/// <c>NTLIKE_LINUX_KEEP</c> : espace de travail, où restent les résultats.
/// </summary>
public sealed class LinuxOutputRealTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Real_image_gives_every_result()
    {
        if (Environment.GetEnvironmentVariable("NTLIKE_LINUX_SOURCE") is not { Length: > 0 } source
            || Environment.GetEnvironmentVariable("NTLIKE_LINUX_PRESET") is not { Length: > 0 } file
            || Environment.GetEnvironmentVariable("NTLIKE_LINUX_KEEP") is not { Length: > 0 } workspace)
        {
            return;
        }

        var preset = PresetSerializer.LoadFile(file).Preset;
        var image = LinuxImageProbe.Read(source)!;
        var builder = new PlanBuilder();
        var request = new BuildRequest { SourcePath = source, WorkspaceRoot = workspace, LinuxImage = image };
        var plan = builder.Build(preset, request);
        output.WriteLine($"{image.Kind} {image.Name} {image.Version}\n{string.Join('\n', plan.Issues)}\n{PlanTextRenderer.Render(plan)}");
        Assert.False(plan.HasErrors);
        var before = Hash(source);

        await using var sessions = new LinuxSessions(new LocalLinuxHost(Path.Combine(workspace, "travail")));
        var observer = new RecordingObserver();
        var executor = new PlanExecutor(new ProcessRunner(), LocalPathFileSystem.ForThisComputer(), new FakeDismService(), services: new Services(sessions));
        var result = await executor.ExecuteAsync(plan, new ExecutionOptions(), observer, CancellationToken.None);
        output.WriteLine(string.Join('\n', result.Steps.Select(s => $"{s.StepId} {s.Outcome} {s.Duration.TotalSeconds:F0} s")));
        output.WriteLine("avertissements : " + string.Join('\n', observer.Warnings));
        Assert.True(result.Success, result.Error + "\n" + string.Join('\n', observer.Outputs.TakeLast(40)));

        Assert.Equal(before, Hash(source));
        var expected = LinuxMedia.For(image.Kind)!.Outputs(new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout(workspace), new SecretResolver()), image));
        Assert.NotEmpty(expected);
        foreach (var (label, planned) in expected)
        {
            var path = OperatingSystem.IsWindows() ? planned : planned.Replace('\\', '/');
            output.WriteLine($"{label} : {path}, {(File.Exists(path) ? new FileInfo(path).Length : 0)} octets");
            Assert.True(Path.Exists(path), path);
        }

        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(workspace, "Output")), f => f.EndsWith(".partial", StringComparison.Ordinal));
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private sealed class Services(LinuxSessions sessions) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(LinuxSessions) ? sessions : null;
    }
}
