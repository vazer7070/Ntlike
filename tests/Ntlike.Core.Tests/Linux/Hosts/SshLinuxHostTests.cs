using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Security;
using Xunit.Abstractions;

namespace Ntlike.Core.Tests.Linux.Hosts;

/// <summary>Hôte SSH contre un vrai <c>sshd</c> privé. Sous Linux et en root seulement.</summary>
public sealed class SshLinuxHostTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _directory = PrivateSshServer.IsUsable ? LinuxMachine.CreateDirectory() : string.Empty;

    public void Dispose()
    {
        if (_directory.Length > 0)
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Host_key_must_be_accepted_before_any_login()
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        var settings = server.Settings();
        var expected = settings.HostKeyFingerprint;

        settings.HostKeyFingerprint = null;
        var unknown = await Fails(server, settings);
        Assert.Equal((LinuxHostState.SshKeyUnknown, expected), (unknown.State, unknown.HostKey));
        Assert.Equal(expected, await SshLinuxHost.ReadHostKeyAsync(settings));

        settings.HostKeyFingerprint = "SHA256:" + new string('A', 43);
        var changed = await Fails(server, settings);
        Assert.Equal((LinuxHostState.SshKeyChanged, expected), (changed.State, changed.HostKey));
    }

    [Theory]
    [InlineData("ntladmin", "faux", LinuxHostState.SshRefused)]
    [InlineData("ntlsimple", PrivateSshServer.Password, LinuxHostState.RightsMissing)]
    public async Task Refused_accounts_are_explained(string user, string password, LinuxHostState state)
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        var settings = server.Settings(user);
        settings.Password = SecretValue.FromPlain(password);

        var error = await Fails(server, settings);

        output.WriteLine(error.Message);
        Assert.Equal(state, error.State);
        Assert.DoesNotContain(password, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("root")]
    [InlineData("ntladmin")]
    [InlineData("ntllibre")]
    public async Task Files_go_and_results_come_back(string user)
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        var big = server.Local + "/l'image.iso";
        File.WriteAllBytes(big, Content(40_000_000));
        Directory.CreateDirectory(server.Local + "/dossier d'été/sous");
        File.WriteAllText(server.Local + "/dossier d'été/sous/a.txt", "a\n");
        File.WriteAllText(server.Local + "/petit.txt", "petit\n");
        var result = server.Local + "/Output/copie.iso";
        await using var host = new SshLinuxHost(server.Settings(user), SecretResolver.Basic, server.Work);
        var lines = new List<string>();
        var script = new LinuxScript
        {
            Name = "001-essai",
            Place = LinuxPlace.Host,
            Body = "id -u\ncat \"$NTL_DIR/inputs/p\" \"$NTL_DIR/inputs/d/sous/a.txt\"\necho \"$PASSWORD\"\ncp \"$SOURCE\" \"$OUTPUT_ISO\"",
            Inputs = [new LinuxInput("p", server.Local + "/petit.txt"), new LinuxInput("d", server.Local + "/dossier d'été")],
            HostPaths = new Dictionary<string, string> { ["SOURCE"] = big, ["OUTPUT_ISO"] = result },
            Secrets = new Dictionary<string, string> { ["PASSWORD"] = "secret d'étape" },
        };

        await using (var session = await host.OpenAsync())
        {
            var code = await session.RunAsync(script, lines.Add);
            Assert.True(code == 0, string.Join('\n', lines));
        }

        Assert.Equal(["0", "petit", "a", "secret d'étape"], lines.Where(l => !l.StartsWith("##ntlike", StringComparison.Ordinal) && !l.Contains(" de ", StringComparison.Ordinal)));
        Assert.Contains(lines, l => l.StartsWith("Envoi de l'image.iso", StringComparison.Ordinal));
        Assert.Contains("##ntlike progress 100", lines);
        Assert.Equal(File.ReadAllBytes(big), File.ReadAllBytes(result));

        // Deuxième construction : l'image est déjà là-bas.
        lines.Clear();
        File.Delete(result);
        await using (var session = await host.OpenAsync())
        {
            Assert.Equal(0, await session.RunAsync(script, lines.Add));
        }

        Assert.DoesNotContain(lines, l => l.StartsWith("Envoi", StringComparison.Ordinal));
        Assert.True(File.Exists(result));

        // Envoi interrompu : seule la fin part.
        var sent = Directory.GetFiles(server.Work + "/cache/sent", "*", SearchOption.AllDirectories).Single();
        File.Move(sent, sent + ".part");
        using (var part = File.OpenWrite(sent + ".part"))
        {
            part.SetLength(30_000_000);
        }

        lines.Clear();
        await using (var session = await host.OpenAsync())
        {
            Assert.Equal(0, await session.RunAsync(script, lines.Add));
        }

        Assert.Equal("##ntlike progress 75", lines.First(l => l.StartsWith("##ntlike progress", StringComparison.Ordinal)));
        Assert.Equal(File.ReadAllBytes(big), File.ReadAllBytes(sent));
    }

    /// <summary>Un script finit de lui-même juste après sa réponse : une fin d'entrée envoyée au même moment ferait couper toute la liaison par le serveur.</summary>
    [Fact]
    public async Task Scripts_that_end_by_themselves_never_cut_the_connection()
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        await using var host = new SshLinuxHost(server.Settings("root"), SecretResolver.Basic, server.Work);
        await using var session = await host.OpenAsync();
        var answer = new byte[1];
        for (var i = 0; i < 60; i++)
        {
            await using var transport = await host.StreamAsync($"echo o\n: {i}\n", CancellationToken.None);
            Assert.Equal(1, await transport.Output.ReadAsync(answer));
            Assert.Equal((byte)'o', answer[0]);
            Thread.SpinWait(i % 20 * 4000);
        }

        var lines = new List<string>();
        Assert.Equal(0, await session.RunAsync(new LinuxScript { Name = "001-essai", Place = LinuxPlace.Host, Body = "echo encore là" }, lines.Add));
        Assert.Equal(["encore là"], lines);
    }

    [Fact]
    public async Task A_file_already_there_is_used_where_it_is()
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        var shared = _directory + "/remote/commun.iso";
        File.WriteAllBytes(shared, Content(20_000_000));
        await using var host = new SshLinuxHost(server.Settings(), SecretResolver.Basic, server.Work);
        var lines = new List<string>();
        await using var session = await host.OpenAsync();

        var script = new LinuxScript { Name = "x", Place = LinuxPlace.Host, Body = "echo \"$SOURCE\"", HostPaths = new Dictionary<string, string> { ["SOURCE"] = shared } };

        Assert.Equal(0, await session.RunAsync(script, lines.Add));
        Assert.Equal([shared], lines);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_link_ends_the_step_and_the_remote_session(bool closed)
    {
        if (!PrivateSshServer.IsUsable)
        {
            return;
        }

        using var server = new PrivateSshServer(_directory);
        await using var host = new SshLinuxHost(server.Settings(), SecretResolver.Basic, server.Work)
        {
            WatchInterval = TimeSpan.FromSeconds(1),
            WatchTimeout = TimeSpan.FromSeconds(10),
        };
        var session = await host.OpenAsync();
        var started = new TaskCompletionSource();
        var run = session.RunAsync(new LinuxScript { Name = "long", Place = LinuxPlace.Host, Body = "echo prêt; sleep 600" }, _ => started.TrySetResult());
        await started.Task;
        Assert.Single(Directory.GetDirectories(server.Work, "session-*"));

        if (closed)
        {
            server.Cut();
        }
        else
        {
            server.Unplugged = true;
        }

        var error = await Assert.ThrowsAsync<LinuxHostException>(() => run.WaitAsync(TimeSpan.FromMinutes(3)));
        output.WriteLine(error.Message);
        server.Unplugged = false;
        await session.DisposeAsync();

        for (var i = 0; Directory.GetDirectories(server.Work, "session-*").Length > 0; i++)
        {
            Assert.True(i < 300, "la session distante est restée");
            await Task.Delay(100);
        }
    }

    [Theory]
    [InlineData("srv", "root", "srv", 22)]
    [InlineData("admin@srv:2222", "admin", "srv", 2222)]
    [InlineData("a@b@srv", "a@b", "srv", 22)]
    [InlineData("[fd00::1]:2200", "root", "fd00::1", 2200)]
    [InlineData("fd00::1", "root", "fd00::1", 22)]
    public void Addresses_are_read(string address, string user, string host, int port)
    {
        var settings = new LinuxSshSettings { Host = "ancienne", HostKeyFingerprint = "SHA256:x" }.WithAddress(address)!;

        Assert.Equal((user, host, port, null), (settings.UserName, settings.Host, settings.Port, settings.HostKeyFingerprint));
    }

    [Theory]
    [InlineData("")]
    [InlineData("srv:0")]
    [InlineData("srv:x")]
    [InlineData("@srv")]
    [InlineData("a b")]
    public void Wrong_addresses_are_refused(string address) => Assert.Null(new LinuxSshSettings().WithAddress(address));

    [Theory]
    [InlineData("root@srv", @"D:\Scripts\l'été $(id) ; 1.sh", "scp -P 22 \"D:\\Scripts\\l'été $(id) ; 1.sh\" root@srv:/tmp/l--t----id----1.sh", "ssh -t -p 22 root@srv bash /tmp/l--t----id----1.sh")]
    [InlineData("admin@[fd00::1]:2200", "/home/a/-x.sh", "scp -P 2200 \"/home/a/-x.sh\" admin@[fd00::1]:/tmp/x.sh", "ssh -t -p 2200 admin@fd00::1 sudo bash /tmp/x.sh")]
    public void The_command_is_two_lines_for_any_shell(string address, string path, string copy, string run)
    {
        LinuxShellHost host = new SshLinuxHost(new LinuxSshSettings().WithAddress(address)!, SecretResolver.Basic);

        Assert.Equal([copy, run], host.ScriptCommand(path).Split('\n'));
        Assert.Equal([copy, run + " --secrets DOSSIER"], host.ScriptCommand(path, "/secrets").Split('\n'));
    }

    private static async Task<LinuxHostException> Fails(PrivateSshServer server, LinuxSshSettings settings)
    {
        await using var host = new SshLinuxHost(settings, SecretResolver.Basic, server.Work);
        return await Assert.ThrowsAsync<LinuxHostException>(() => host.OpenAsync());
    }

    private static byte[] Content(int size)
    {
        var bytes = new byte[size];
        new Random(1).NextBytes(bytes);
        return bytes;
    }
}
