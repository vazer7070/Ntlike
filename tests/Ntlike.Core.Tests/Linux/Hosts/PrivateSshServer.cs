using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Linux.Hosts;

/// <summary>
/// Serveur SSH d'essai : 127.0.0.1, clés et comptes à lui, dans des espaces de montage et de processus privés. Il ne voit pas le dossier
/// « local », comme une autre machine. Un relais permet de couper la liaison.
/// </summary>
internal sealed class PrivateSshServer : IDisposable
{
    public const string Password = "mot de p@sse d'été";

    private const string Start = """
        set -e
        d=$1 port=$2
        mkdir -p "$d/etc/upper" "$d/etc/work" "$d/run" "$d/local" "$d/remote"
        mount -t overlay etc -o "lowerdir=/etc,upperdir=$d/etc/upper,workdir=$d/etc/work" /etc
        mount --bind "$d/run" /run
        mount -t tmpfs vide "$d/local"
        mkdir -p /run/sshd "$d/etc/sudoers"
        for user in admin libre simple; do useradd -M -s /bin/bash "ntl$user"; usermod -p "$3" "ntl$user"; done
        printf 'ntladmin ALL=(ALL) ALL\n' >/etc/sudoers.d/ntlike-essai
        printf 'ntllibre ALL=(ALL) NOPASSWD: ALL\n' >>/etc/sudoers.d/ntlike-essai
        chmod 440 /etc/sudoers.d/ntlike-essai
        rm -f /etc/nologin
        exec /usr/sbin/sshd -D -e -f "$d/sshd_config"
        """;

    private readonly Process _process;
    private readonly TcpListener _relay = new(IPAddress.Loopback, 0);
    private readonly List<Socket> _links = [];
    private readonly int _port;

    public PrivateSshServer(string directory)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(Local);
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        var (code, text) = LinuxMachine.Run($"cd {directory} && ssh-keygen -q -t ed25519 -N '' -f host && ssh-keygen -q -t ed25519 -N 'phrase' -f client && cp client.pub keys && chmod 755 . && openssl passwd -6 -stdin", Password + "\n");
        Assert.True(code == 0, text);
        File.WriteAllText(directory + "/sshd_config", $"""
            Port {_port}
            ListenAddress 127.0.0.1
            HostKey {directory}/host
            PidFile none
            PermitRootLogin prohibit-password
            PasswordAuthentication yes
            UsePAM no
            StrictModes no
            AuthorizedKeysFile {directory}/keys
            MaxStartups 50
            """.ReplaceLineEndings("\n") + "\n");
        _process = System.Diagnostics.Process.Start(new ProcessStartInfo(
            "unshare", ["--mount", "--pid", "--fork", "--kill-child", "--mount-proc", "--propagation", "private", "--", "/bin/bash", "-c", Start, "ssh", directory, _port.ToString(), text.Trim().Split('\n')[^1]])
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
        })!;
        var log = new System.Text.StringBuilder();
        _process.ErrorDataReceived += (_, e) => { lock (log) { log.AppendLine(e.Data); } };
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();
        for (var i = 0; !Answers(); i++)
        {
            Assert.True(i < 300 && !_process.HasExited, "sshd : " + log);
            Thread.Sleep(100);
        }

        _relay.Start();
        _ = AcceptAsync();
    }

    public static bool IsUsable { get; } = LinuxMachine.IsUsable && File.Exists("/usr/sbin/sshd") && File.Exists("/usr/bin/sudo") && File.Exists("/usr/sbin/useradd");

    public string Directory { get; }

    /// <summary>Dossier que le serveur ne voit pas.</summary>
    public string Local => Directory + "/local";

    public string Work => Directory + "/remote/ntlike";

    public int Port => ((IPEndPoint)_relay.LocalEndpoint).Port;

    /// <summary>Les liaisons ne transmettent plus rien, sans se fermer : câble débranché.</summary>
    public bool Unplugged { get; set; }

    public LinuxSshSettings Settings(string user = "root") => new()
    {
        Host = "127.0.0.1",
        Port = Port,
        UserName = user,
        HostKeyFingerprint = LinuxMachine.Run($"ssh-keygen -lf {Directory}/host.pub | cut -d' ' -f2").Text.Trim(),
        KeyFile = user == "root" ? Directory + "/client" : null,
        KeyPassphrase = user == "root" ? SecretValue.FromPlain("phrase") : null,
        Password = user == "root" ? null : SecretValue.FromPlain(Password),
    };

    /// <summary>Ferme les liaisons ouvertes.</summary>
    public void Cut()
    {
        lock (_links)
        {
            _links.ForEach(l => l.Dispose());
            _links.Clear();
        }
    }

    public void Dispose()
    {
        _relay.Stop();
        Cut();
        _process.Kill(entireProcessTree: true);
        _process.WaitForExit();
        _process.Dispose();
    }

    private bool Answers()
    {
        try
        {
            using var client = new TcpClient();
            client.Connect(IPAddress.Loopback, _port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var near = await _relay.AcceptSocketAsync();
                var far = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await far.ConnectAsync(IPAddress.Loopback, _port);
                lock (_links)
                {
                    _links.AddRange([near, far]);
                }

                _ = PipeAsync(near, far);
                _ = PipeAsync(far, near);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Relais arrêté.
        }
    }

    private async Task PipeAsync(Socket from, Socket to)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            int read;
            while ((read = await from.ReceiveAsync(buffer)) > 0)
            {
                while (Unplugged)
                {
                    await Task.Delay(50);
                }

                for (var sent = 0; sent < read;)
                {
                    sent += await to.SendAsync(buffer.AsMemory(sent, read - sent));
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // Liaison coupée.
        }

        from.Dispose();
        to.Dispose();
    }
}
