using System.Diagnostics;
using Ntlike.Core.Execution;
using Ntlike.Core.Tests.Platform;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Programmes qu'une commande lance et laisse, comme <c>dism /Mount-Image</c> laisse <c>wimserv.exe</c>, sans lequel l'image n'est plus lisible.</summary>
public sealed class ChildProcessesTests : IDisposable
{
    private readonly TempDirectory _folder = new();

    public ChildProcessesTests()
    {
        // Attend un signal, une minute au plus, puis se montre.
        File.WriteAllText(
            _folder.Combine("reste.cmd"),
            "@for /l %%i in (1,1,60) do @if exist signal (echo %1> vu-%1& exit) else (ping -n 2 127.0.0.1 >nul)\r\n");
        File.WriteAllText(
            _folder.Combine("commande.cmd"),
            "@ping -n 2 127.0.0.1 >nul\r\n@start \"\" /min cmd /c reste.cmd laisse\r\n@echo x> lance\r\n@call reste.cmd commande\r\n");
    }

    [WindowsFact]
    public async Task Program_left_by_a_finished_command_goes_on()
    {
        var runner = new ProcessRunner { OutputDrainTimeout = TimeSpan.FromSeconds(1) };
        var result = await runner.RunAsync(new ProcessRequest("cmd.exe", "/c start \"\" /min cmd /c reste.cmd laisse") { WorkingDirectory = _folder.FullName });

        Assert.Equal(0, result.ExitCode);
        Signal();
        Assert.True(await ExistsAsync("vu-laisse", 30));
    }

    /// <summary>Quand NTLike est tué, Windows ferme ses descripteurs : <see cref="ChildProcesses.Dispose"/> fait la même chose.</summary>
    [WindowsFact]
    public async Task Running_command_and_what_it_started_stop_with_ntlike()
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c commande.cmd") { WorkingDirectory = _folder.FullName, UseShellExecute = false, CreateNoWindow = true })!;
        using (ChildProcesses.Attach(process))
        {
            Assert.True(await ExistsAsync("lance", 30));
        }

        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Signal();
        Assert.False(await ExistsAsync("vu-laisse", 4));
        Assert.False(File.Exists(_folder.Combine("vu-commande")));
    }

    public void Dispose() => _folder.Dispose();

    private void Signal() => File.WriteAllText(_folder.Combine("signal"), string.Empty);

    private async Task<bool> ExistsAsync(string name, int seconds)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(seconds); await Task.Delay(200))
        {
            if (File.Exists(_folder.Combine(name)))
            {
                return true;
            }
        }

        return false;
    }
}
