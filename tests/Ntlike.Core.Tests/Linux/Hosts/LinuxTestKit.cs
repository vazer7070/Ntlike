using System.Diagnostics;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Linux.Hosts;

/// <summary>Essais réels de session : Linux et root seulement, dans des espaces de montage privés.</summary>
internal static class LinuxMachine
{
    public static bool IsUsable { get; } = OperatingSystem.IsLinux() && Environment.IsPrivilegedProcess
        && Run("unshare --mount --propagation private -- mount -t tmpfs essai /mnt").Code == 0;

    /// <summary>Dossier d'un essai, sur un autre disque que la racine : une superposition ne peut pas s'écrire dans ce qu'elle montre.</summary>
    public static string CreateDirectory()
    {
        var parent = Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath();
        var directory = Path.Combine(parent, "ntlike-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>Contenu du leurre posé sur <c>/etc/resolv.conf</c> : un essai ne peut pas changer celui de cette machine.</summary>
    public const string Names = "nameserver 192.0.2.53\n";

    public static string DecoyOf(string directory)
    {
        var decoy = directory + "/resolv.conf";
        if (!File.Exists(decoy))
        {
            File.WriteAllText(decoy, Names);
        }

        return decoy;
    }

    /// <summary>Commande qui lance ce script bash dans un espace de montage privé, avec le leurre.</summary>
    public static string Isolated(string directory, string script) =>
        $"unshare --mount --propagation private -- /bin/bash -c 'mount --bind {DecoyOf(directory)} /etc/resolv.conf && exec bash \"$@\"' - {script}";

    /// <summary>Couche que NTLike a ajoutée à ce système dans l'ISO produite, copiée dans ce dossier.</summary>
    public static string AddedLayer(string iso, string system, string folder)
    {
        var layer = Path.Combine(folder, system + ".squashfs");
        var (code, text) = Run($"xorriso -osirrox on -indev '{iso}' -extract '/casper/{system}.ntlike.squashfs' '{layer}'");
        Assert.True(code == 0 && File.Exists(layer), text);
        return layer;
    }

    public static (int Code, string Text) Run(string command, string? input = null)
    {
        using var process = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", command + " 2>&1"]) { RedirectStandardOutput = true, RedirectStandardInput = true })!;
        process.StandardInput.Write(input ?? string.Empty);
        process.StandardInput.Close();
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, text);
    }
}

/// <summary>Cette machine, avec un <c>/run/ntlike</c> propre à l'essai.</summary>
internal sealed class PrivateLinuxHost(string directory) : LinuxShellHost("Essai", directory + "/work")
{
    public int Terminated { get; private set; }

    /// <summary>Dernière liaison ouverte.</summary>
    public ILinuxTransport? Last { get; private set; }

    public override string? Problem => null;

    public override string ScriptCommand(string path) => "bash " + path;

    /// <summary>Remplace <c>bash</c> par ce programme : l'hôte ne répond pas comme prévu.</summary>
    public string? Instead { get; set; }

    /// <summary>Le programme est déjà fini quand la session lui parle.</summary>
    public bool EndsEarly { get; set; }

    /// <summary>Durée de l'effacement du dossier d'une session, en secondes ; une étape qui ne s'arrête pas n'a alors qu'une seconde.</summary>
    public int? CleaningSeconds { get; set; }

    protected override Task<ILinuxTransport> ConnectAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory + "/run");
        LinuxMachine.DecoyOf(directory);
        const string isolate = "mkdir -p /run/ntlike; mount --bind \"$0\" /run/ntlike; mount --bind \"$0/../resolv.conf\" /etc/resolv.conf || exit 70; "
            + "if [ -f \"$0/../rm\" ]; then export NTLIKE_STOP_DELAY=1; mount --bind \"$0/../rm\" /usr/bin/rm; fi; exec /bin/bash \"$@\"";
        if (CleaningSeconds is { } seconds && !File.Exists(directory + "/rm"))
        {
            File.Copy("/usr/bin/rm", directory + "/rm.real");
            File.WriteAllText(directory + "/rm", $"#!/bin/bash\nif [[ ${{*: -1}} =~ /session-n[0-9a-f]+$ ]]; then sleep {seconds}; fi\nexec {directory}/rm.real \"$@\"\n");
            LinuxMachine.Run($"chmod 755 {directory}/rm {directory}/rm.real");
        }

        string[] line = Instead is null
            ? ["--mount", "--propagation", "private", "--", "/bin/bash", "-c", isolate, directory + "/run", .. arguments]
            : ["--mount", "--", "/bin/bash", "-c", Instead];
        Last = ProcessTransport.Start(new ProcessRequest("unshare", CommandLine.Join(line)));
        if (EndsEarly)
        {
            Last = new EndedTransport(Last);
        }

        return Task.FromResult(Last);
    }

    protected internal override Task TerminateAsync()
    {
        Terminated++;
        return Task.CompletedTask;
    }
}

/// <summary>Liaison dont l'entrée ne rend la main, après le premier envoi, qu'une fois le programme fini.</summary>
internal sealed class EndedTransport(ILinuxTransport inner) : ILinuxTransport
{
    public Stream Input { get; } = new Late(inner.Input, inner.Exit);

    public Stream Output => inner.Output;

    public Task<int?> Exit => inner.Exit;

    public string Errors => inner.Errors;

    public void Kill() => inner.Kill();

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    private sealed class Late(Stream stream, Task end) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);

        public override void Flush()
        {
            stream.Flush();
            end.Wait(TimeSpan.FromSeconds(30));
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

/// <summary>Windows et WSL simulés : registre et CIM ici, <c>wsl.exe</c> par <c>TestData/Linux/fake-wsl.sh</c>.</summary>
internal sealed class FakeWslMachine : IWslMachine
{
    private readonly string _state;

    public FakeWslMachine(string state)
    {
        _state = state;
        Directory.CreateDirectory(state);
        Program = Path.Combine(state, "wsl.exe");
        File.WriteAllText(Program, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "fake-wsl.sh")).ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    public string Program { get; }

    /// <summary>Le paquet WSL ; <c>wsl --install</c> l'apporte.</summary>
    public bool HasPackage { get; set; } = true;

    /// <summary>La plateforme vient d'être activée : l'hyperviseur attend un redémarrage.</summary>
    public bool NeedsRestart { get; set; }

    public IReadOnlyList<string> Calls => File.Exists(_state + "/calls") ? File.ReadAllLines(_state + "/calls") : [];

    public WslFacts Read() => new()
    {
        Program = Program,
        IsElevated = true,
        Build = 26100,
        PackageVersion = HasPackage || File.Exists(_state + "/installed") ? "2.6.3.0" : null,
        Distributions = Directory.Exists(_state + "/distributions")
            ? Directory.GetFiles(_state + "/distributions").Select(f => new WslDistribution(Path.GetFileName(f), File.ReadAllText(f), 2)).ToList()
            : [],
    };

    public Task<WslVirtualization> ReadVirtualizationAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new WslVirtualization(true, !NeedsRestart, true, "Ordinateur d'essai"));

    /// <summary>Réponse à la demande de droits d'administrateur.</summary>
    public bool RefusesElevation { get; set; }

    public async Task<int> RunElevatedAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken) => RefusesElevation
        ? throw new LinuxHostException("Droits refusés.") { State = LinuxHostState.RightsMissing }
        : program == Program ? (await new WslCommand(program).RunAsync(arguments, TimeSpan.FromMinutes(1), cancellationToken)).ExitCode
        : Elevated(program, arguments);

    /// <summary>Programmes de Windows lancés en administrateur.</summary>
    public List<string> WindowsCalls { get; } = [];

    private int Elevated(string program, IReadOnlyList<string> arguments)
    {
        WindowsCalls.Add(program + " " + string.Join(' ', arguments));
        if (program == "msiexec.exe")
        {
            File.WriteAllText(_state + "/installed", string.Empty);
        }

        return 3010;
    }

    /// <summary>Le prochain appel échoue avec ce code.</summary>
    public void Break(string? code)
    {
        File.Delete(_state + "/broken");
        if (code is not null)
        {
            File.WriteAllText(_state + "/broken", code);
        }
    }
}
