using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>
/// Machines d'essai de QEMU, quand NTLike tourne lui-même sous Linux : images Linux, sans droits d'administrateur. Personne n'entre dans
/// la machine ; son disque est lu une fois qu'elle est éteinte.
/// </summary>
public sealed class QemuTrialHost(IProcessRunner runner, IFileSystem files) : ITrialHost
{
    private const string Program = "qemu-system-x86_64";

    /// <summary>Réseau interne de QEMU, vers l'extérieur seulement.</summary>
    private const string Nat = "user";

    private static readonly TimeSpan PowerDown = TimeSpan.FromMinutes(3);

    /// <summary>Firmware avec et sans Secure Boot : Debian et Ubuntu, Fedora, openSUSE.</summary>
    private static readonly (string Code, string Variables, bool IsSecure)[] KnownFirmwares =
    [
        ("/usr/share/OVMF/OVMF_CODE_4M.ms.fd", "/usr/share/OVMF/OVMF_VARS_4M.ms.fd", true),
        ("/usr/share/OVMF/OVMF_CODE.ms.fd", "/usr/share/OVMF/OVMF_VARS.ms.fd", true),
        ("/usr/share/edk2/ovmf/OVMF_CODE.secboot.fd", "/usr/share/edk2/ovmf/OVMF_VARS.secboot.fd", true),
        ("/usr/share/qemu/ovmf-x86_64-smm-ms-code.bin", "/usr/share/qemu/ovmf-x86_64-smm-ms-vars.bin", true),
        ("/usr/share/OVMF/OVMF_CODE_4M.fd", "/usr/share/OVMF/OVMF_VARS_4M.fd", false),
        ("/usr/share/OVMF/OVMF_CODE.fd", "/usr/share/OVMF/OVMF_VARS.fd", false),
        ("/usr/share/edk2/ovmf/OVMF_CODE.fd", "/usr/share/edk2/ovmf/OVMF_VARS.fd", false),
        ("/usr/share/edk2/x64/OVMF_CODE.4m.fd", "/usr/share/edk2/x64/OVMF_VARS.4m.fd", false),
        ("/usr/share/qemu/ovmf-x86_64-code.bin", "/usr/share/qemu/ovmf-x86_64-vars.bin", false),
    ];

    private readonly Dictionary<string, Running> _running = new(StringComparer.Ordinal);

    public TrialEngine Engine => TrialEngine.Qemu;

    /// <summary>Firmware cherché. Remplaçable dans les tests.</summary>
    internal IReadOnlyList<(string Code, string Variables, bool IsSecure)> Firmwares { get; init; } = KnownFirmwares;

    /// <summary>Le programme qui a créé cette machine travaille encore. Remplaçable dans les tests.</summary>
    internal Func<TrialMark, bool> IsAlive { get; init; } = mark => BuildJournals.Lives(mark.Computer, mark.ProcessId, mark.ProcessStarted, mark.Created);

    private static bool HasKvm
    {
        get
        {
            try
            {
                using var device = new FileStream("/dev/kvm", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, bufferSize: 0);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public Task<TrialHostStatus> ReadStatusAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) => Task.FromResult(new TrialHostStatus
    {
        Engine = TrialEngine.Qemu,
        State = OperatingSystem.IsLinux() && Find(Program) && Find("qemu-img") && Firmware(secure: false) is not null ? TrialHostState.Ready : TrialHostState.NotSupported,
        Edition = "Linux",
        Processors = Environment.ProcessorCount,
        FreeMemoryMb = FreeMemory(),
        Switches = [new TrialSwitch(Nat, "NAT"), .. Bridges().Select(b => new TrialSwitch(b, "Bridge"))],
        Detail = HasKvm ? null : "Sans accès à /dev/kvm, l'essai est dix fois plus lent.",
    });

    public Task<bool> EnableAsync(WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default) =>
        throw new TrialHostException("QEMU s'installe avec le gestionnaire de paquets de cet ordinateur.", "Debian et Ubuntu : apt install qemu-system-x86 ovmf");

    public async Task<IReadOnlyList<string>> CreateAsync(TrialMachine machine, WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        TrialActivity.Begin(machine);
        var notes = new List<string>();
        files.RestrictDirectory(machine.Folder, contents: false);
        files.WriteDurable(WinPath.Combine(machine.Folder, TrialMark.FileName), new TrialMark { Name = machine.Name, Folder = machine.Folder }.ToJson());
        var disk = Local(machine.SystemDisk);
        if (machine.Media == TrialMediaKind.Disk)
        {
            // L'image n'est jamais ouverte en écriture : la machine a sa copie.
            output?.Invoke("Copie du disque");
            await ToolAsync("qemu-img", ["convert", "-O", "qcow2", Local(machine.MediaPath), disk], cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await ToolAsync("qemu-img", ["create", "-q", "-f", "qcow2", disk, string.Create(CultureInfo.InvariantCulture, $"{machine.Hardware.DiskSizeGb}G")], cancellationToken).ConfigureAwait(false);
        }

        var secure = machine.Hardware.SecureBoot != TrialSecureBoot.Off;
        var firmware = Firmware(secure) ?? throw new TrialHostException("OVMF manque sur cet ordinateur : paquet ovmf.");
        if (secure && !firmware.IsSecure)
        {
            notes.Add("Sans Secure Boot : ce firmware n'a pas les clés de Microsoft");
        }

        File.Copy(firmware.Variables, VariablesOf(machine), overwrite: true);
        if (!HasKvm)
        {
            notes.Add("Sans accélération : /dev/kvm n'est pas accessible");
        }

        return notes;
    }

    public async Task<string?> StartAsync(TrialMachine machine, bool fromMedia, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var memory = Math.Min(machine.Hardware.MemoryMb, Math.Max(1024, (FreeMemory() - 512) / 2 * 2));
        Release(machine.Name);

        // Un chemin de socket a cent caractères au plus : il n'est pas dans l'espace de travail. Son dossier n'est ouvert qu'à ce compte.
        var running = new Running(Directory.CreateTempSubdirectory("ntlike-essai-").FullName, Stopwatch.GetTimestamp());
        try
        {
            File.Delete(PidOf(machine));
            await ToolAsync(
                Program,
                [
                    .. Hardware(machine, memory, fromMedia && machine.Media != TrialMediaKind.Disk),
                    "-display", "none",
                    "-serial", "file:" + Escape(SerialOf(machine)),
                    "-qmp", "unix:" + Escape(running.Socket) + ",server=on,wait=off",
                    "-pidfile", PidOf(machine),
                    "-daemonize",
                ],
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            running.Delete();
            throw;
        }

        _running[machine.Name] = running;
        return memory < machine.Hardware.MemoryMb ? $"{memory} Mo de mémoire au lieu de {machine.Hardware.MemoryMb}" : null;
    }

    public async Task StopAsync(TrialMachine machine, bool cut, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (!cut && ProcessOf(machine.Folder) is not null && _running.TryGetValue(machine.Name, out var running))
        {
            await TryQmpAsync(running.Socket, "system_powerdown", null, cancellationToken).ConfigureAwait(false);
            for (var waited = Stopwatch.StartNew(); waited.Elapsed < PowerDown && ProcessOf(machine.Folder) is not null;)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }

        await KillAsync(machine.Folder).ConfigureAwait(false);
        Release(machine.Name);
    }

    public Task<TrialMachineState> ReadAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (!File.Exists(Local(machine.SystemDisk)))
        {
            return Task.FromResult(new TrialMachineState { Exists = false });
        }

        if (ProcessOf(machine.Folder) is not { } process || !_running.TryGetValue(machine.Name, out var running))
        {
            return Task.FromResult(new TrialMachineState { Running = false });
        }

        // Aucun agent n'est exigé du système : passé quelques minutes, un processeur au repos dit que la machine n'a plus rien à faire.
        var uptime = (int)Stopwatch.GetElapsedTime(running.Started).TotalSeconds;
        return Task.FromResult(new TrialMachineState { Running = true, Uptime = uptime, Heartbeat = uptime >= 300, Cpu = running.Cpu(process, machine.Hardware.Processors), Answer = TrialGuestAnswer.NoAccount });
    }

    public async Task<byte[]?> CaptureAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (!_running.TryGetValue(machine.Name, out var running))
        {
            return null;
        }

        var file = Path.Combine(running.Folder, "ecran.png");
        try
        {
            return await TryQmpAsync(running.Socket, "screendump", new JsonObject { ["filename"] = file, ["format"] = "png" }, cancellationToken).ConfigureAwait(false) && File.Exists(file)
                ? await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false) is { Length: > 0 } screen ? screen : null
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public bool HasLogin(TrialMachine machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        try
        {
            // Le fichier repart de zéro à chaque démarrage.
            using var stream = new FileStream(SerialOf(machine), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.TrimEnd().EndsWith(" login:", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    public Task<string> RunAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, TrialGuestJob job, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        throw new TrialHostException("QEMU ne lance rien dans la machine.");

    public Task<string> FingerprintAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        throw new TrialHostException("QEMU n'essaie pas de second disque.");

    public async Task KeepAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        TrialActivity.End(machine);
        await StopAsync(machine, cut: false, layout, cancellationToken).ConfigureAwait(false);

        // Rien ne liste une machine de QEMU : son démarrage reste avec elle.
        var script = Path.Combine(Local(machine.Folder), "demarrer.sh");
        await File.WriteAllTextAsync(script, $"#!/bin/sh\nexec {Program} {string.Join(' ', Hardware(machine, machine.Hardware.MemoryMb, fromMedia: false).Select(Quote))}\n", cancellationToken).ConfigureAwait(false);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        files.WriteDurable(WinPath.Combine(machine.Folder, TrialMark.FileName), new TrialMark { Name = machine.Name, Folder = machine.Folder, Kept = true }.ToJson());
    }

    public Task RemoveAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        TrialActivity.End(machine);
        return RemoveAsync(new TrialLeftover { Name = machine.Name, Folder = machine.Folder }, layout, cancellationToken);
    }

    public Task<IReadOnlyList<TrialLeftover>> FindAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TrialLeftover>>([.. TrialFolders.Find(files, layout).Select(m => new TrialLeftover
        {
            Name = m.Name,
            Folder = m.Folder,
            Kept = m.Kept,
            Busy = TrialActivity.IsBusy(m, IsAlive),
            Bytes = TrialFolders.Size(files, m.Folder),
        })]);

    public async Task RemoveAsync(TrialLeftover leftover, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftover);
        if (files.FileExists(WinPath.Combine(leftover.Folder, TrialMark.FileName)))
        {
            await KillAsync(leftover.Folder).ConfigureAwait(false);
            TrialFolders.Delete(files, leftover.Folder);
        }

        Release(leftover.Name);
    }

    /// <summary>Machine : même matériel à chaque démarrage, le support en premier la première fois.</summary>
    internal IReadOnlyList<string> Hardware(TrialMachine machine, int memoryMb, bool fromMedia)
    {
        var hardware = machine.Hardware;
        var firmware = Firmware(hardware.SecureBoot != TrialSecureBoot.Off) ?? throw new TrialHostException("OVMF manque sur cet ordinateur : paquet ovmf.");
        var arguments = new List<string>
        {
            "-name", machine.Name,
            "-machine", "q35" + (firmware.IsSecure ? ",smm=on" : string.Empty),
        };
        if (firmware.IsSecure)
        {
            arguments.AddRange(["-global", "driver=cfi.pflash01,property=secure,value=on"]);
        }

        arguments.AddRange(HasKvm ? ["-accel", "kvm", "-cpu", "host"] : ["-accel", "tcg,thread=multi", "-cpu", "max"]);
        arguments.AddRange(
        [
            "-m", memoryMb.ToString(CultureInfo.InvariantCulture),
            "-smp", Math.Min(hardware.Processors, Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture),
            "-drive", $"if=pflash,format=raw,unit=0,readonly=on,file={Escape(firmware.Code)}",
            "-drive", $"if=pflash,format=raw,unit=1,file={Escape(VariablesOf(machine))}",
            "-drive", $"file={Escape(Local(machine.SystemDisk))},if=none,id=disque,format=qcow2,cache=unsafe,discard=unmap",
            "-device", "virtio-blk-pci,drive=disque,bootindex=2",
            "-device", "virtio-rng-pci",
            "-vga", "std",
        ]);
        if (fromMedia)
        {
            // Redémarrer éteint la machine : elle repart sur son disque, sans le support.
            arguments.AddRange(["-drive", $"file={Escape(Local(machine.MediaPath))},if=none,id=support,format=raw,media=cdrom,readonly=on", "-device", "ide-cd,drive=support,bootindex=1", "-no-reboot"]);
        }

        arguments.AddRange(["-nic", hardware.Switch.Length == 0 ? "none" : hardware.Switch.Equals(Nat, StringComparison.OrdinalIgnoreCase) ? "user,model=virtio-net-pci" : $"bridge,br={Escape(hardware.Switch)},model=virtio-net-pci"]);
        return arguments;
    }

    private static string Local(string path) => LocalPathFileSystem.PathForThisComputer(path);

    private static string VariablesOf(TrialMachine machine) => Path.Combine(Local(machine.Folder), "uefi.fd");

    private static string SerialOf(TrialMachine machine) => Path.Combine(Local(machine.Folder), "serie.log");

    private static string PidOf(TrialMachine machine) => Path.Combine(Local(machine.Folder), "qemu.pid");

    /// <summary>Une virgule sépare les options de QEMU ; doublée, elle fait partie de la valeur.</summary>
    private static string Escape(string value) => value.Replace(",", ",,", StringComparison.Ordinal);

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private (string Code, string Variables, bool IsSecure)? Firmware(bool secure)
    {
        var found = Firmwares.Where(f => File.Exists(f.Code) && File.Exists(f.Variables)).ToList();
        return found.Count == 0 ? null : found.OrderBy(f => f.IsSecure == secure ? 0 : 1).First();
    }

    private static bool Find(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(folder => File.Exists(Path.Combine(folder, program)));

    private static int FreeMemory()
    {
        try
        {
            var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal));
            return line is not null && long.TryParse(line.AsSpan(13).ToString().Replace("kB", string.Empty, StringComparison.Ordinal), NumberStyles.Any, CultureInfo.InvariantCulture, out var kilobytes) ? (int)(kilobytes / 1024) : int.MaxValue;
        }
        catch (IOException)
        {
            return int.MaxValue;
        }
    }

    private static IEnumerable<string> Bridges() =>
        Directory.Exists("/sys/class/net") ? Directory.GetDirectories("/sys/class/net").Where(d => Directory.Exists(Path.Combine(d, "bridge"))).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal) : [];

    /// <summary>Processus de cette machine ; null si elle est éteinte. Un numéro réemployé par un autre programme n'est pas le sien.</summary>
    private static int? ProcessOf(string folder)
    {
        try
        {
            var local = Local(folder);
            var process = int.Parse(File.ReadAllText(Path.Combine(local, "qemu.pid")).Trim(), CultureInfo.InvariantCulture);
            var command = Encoding.UTF8.GetString(File.ReadAllBytes($"/proc/{process}/cmdline")).Split('\0');
            return command[0].EndsWith(Program, StringComparison.Ordinal) && command.Contains(Path.Combine(local, "qemu.pid")) ? process : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    private static async Task KillAsync(string folder)
    {
        if (ProcessOf(folder) is not { } id)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(id);
            process.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return;
        }

        for (var tries = 0; tries < 100 && ProcessOf(folder) is not null; tries++)
        {
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    /// <summary>Donne un ordre à la machine ; faux si elle ne répond pas.</summary>
    private static async Task<bool> TryQmpAsync(string socket, string command, JsonObject? arguments, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await client.ConnectAsync(new UnixDomainSocketEndPoint(socket), limit.Token).ConfigureAwait(false);
            await using var stream = new NetworkStream(client);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await reader.ReadLineAsync(limit.Token).ConfigureAwait(false);
            foreach (var (name, values) in new[] { ("qmp_capabilities", null), (command, arguments) })
            {
                var order = new JsonObject { ["execute"] = name };
                if (values is not null)
                {
                    order["arguments"] = values;
                }

                await stream.WriteAsync(Encoding.UTF8.GetBytes(order.ToJsonString() + "\n"), limit.Token).ConfigureAwait(false);
                if (!await AnswerAsync(reader, limit.Token).ConfigureAwait(false))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is SocketException or IOException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary>Réponse à l'ordre ; les événements qui la précèdent sont passés.</summary>
    private static async Task<bool> AnswerAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            var answer = JsonNode.Parse(line)?.AsObject();
            if (answer?.ContainsKey("return") == true)
            {
                return true;
            }

            if (answer?.ContainsKey("error") == true)
            {
                return false;
            }
        }

        return false;
    }

    private async Task ToolAsync(string program, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(new ProcessRequest(program, string.Join(' ', arguments.Select(CommandLine.QuoteAlways))), null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            throw new TrialHostException($"{program} ne se lance pas.", ex.Message, ex);
        }

        if (result.ExitCode != 0)
        {
            throw new TrialHostException($"{program} s'est arrêté avec le code {result.ExitCode}.", ShortText.Cut((result.StandardError + result.StandardOutput).Trim(), 600));
        }
    }

    private void Release(string name)
    {
        if (_running.Remove(name, out var running))
        {
            running.Delete();
        }
    }

    /// <summary>Machine démarrée par ce programme.</summary>
    private sealed class Running(string folder, long started)
    {
        private long _ticks = -1, _at;

        public string Folder { get; } = folder;

        public string Socket => Path.Combine(Folder, "qmp");

        public long Started { get; } = started;

        /// <summary>Processeur employé depuis la lecture précédente, en pour cent des processeurs de la machine.</summary>
        public int Cpu(int process, int processors)
        {
            try
            {
                var stat = File.ReadAllText($"/proc/{process}/stat");
                var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                var ticks = long.Parse(fields[11], CultureInfo.InvariantCulture) + long.Parse(fields[12], CultureInfo.InvariantCulture);
                var now = Stopwatch.GetTimestamp();
                var seconds = Stopwatch.GetElapsedTime(_at, now).TotalSeconds;
                var used = _ticks < 0 ? 100 : (ticks - _ticks) / Math.Max(0.1, seconds) / Math.Max(1, Math.Min(processors, Environment.ProcessorCount));
                (_ticks, _at) = (ticks, now);
                return (int)Math.Clamp(used, 0, 100);
            }
            catch (Exception ex) when (ex is IOException or FormatException)
            {
                return 100;
            }
        }

        public void Delete()
        {
            try
            {
                Directory.Delete(Folder, recursive: true);
            }
            catch (IOException)
            {
                // Déjà effacé.
            }
        }
    }
}
