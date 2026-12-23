using System.Globalization;
using System.Runtime.InteropServices;
using Ntlike.Core.Downloads;
using Ntlike.Core.Linux.Hosts.Wsl;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Avancement d'une installation : ce qui se fait, et son pourcentage quand il est connu.</summary>
public sealed record LinuxHostProgress(string Text, double? Percent = null);

/// <summary>Fichiers déjà téléchargés, pour un ordinateur sans Internet.</summary>
public sealed record LinuxInstallFiles
{
    /// <summary>Paquet <c>wsl.…msi</c> ; null : <c>wsl --install</c>.</summary>
    public string? WslPackage { get; init; }

    /// <summary>Distribution exportée par <see cref="LinuxHostManager.ExportAsync"/>, ou racine Ubuntu ; null : téléchargée.</summary>
    public string? Distribution { get; init; }
}

/// <summary>Racine de la distribution NTLike : Ubuntu Base, telle que publiée.</summary>
public sealed record LinuxBaseImage(string Address, long Size, string Sha256)
{
    /// <summary>Racine de l'architecture de cet ordinateur.</summary>
    public static LinuxBaseImage ForThisComputer() => RuntimeInformation.OSArchitecture == Architecture.Arm64
        ? new(Folder + "ubuntu-base-26.04.1-base-arm64.tar.gz", 0, "5a1906794ced63a71a8119c3f211ef5f0bbe0a243001b4bbd41fdf80c5b219fd")
        : new(Folder + "ubuntu-base-26.04.1-base-amd64.tar.gz", 34_931_253, "a496a960472ce474a59590b8987d3a1135d3cbef1991f3b1abe8cacfea8bf85a");

    private const string Folder = "https://cdimage.ubuntu.com/ubuntu-base/releases/26.04/release/";
}

/// <summary>État, installation, réparation, retrait et ménage du système Linux qui construit.</summary>
public interface ILinuxHostManager
{
    /// <summary>État complet ; démarre la distribution ou se connecte à la machine pour lire ses programmes et son cache.</summary>
    Task<LinuxHostStatus> StatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Installe ce qui manque : WSL, la distribution et ses programmes ; sur une autre machine, les programmes seulement.</summary>
    /// <returns>État après l'installation ; <see cref="LinuxHostState.RestartPending"/> demande un redémarrage, puis de recommencer.</returns>
    /// <exception cref="LinuxHostException">Installation impossible.</exception>
    Task<LinuxHostStatus> InstallAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Refait la distribution, ou réinstalle les programmes d'une autre machine.</summary>
    Task<LinuxHostStatus> RepairAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Retire la distribution et son disque ; ailleurs, le dossier de travail et le cache. WSL et les programmes restent.</summary>
    Task RemoveAsync(IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Vide le cache et efface ce qu'ont laissé des constructions tuées ; rend la place libérée.</summary>
    /// <exception cref="LinuxHostException">Une construction est en cours.</exception>
    Task<long> CleanAsync(CancellationToken cancellationToken = default);

    /// <summary>Enregistre la distribution, prête à installer sur un ordinateur sans Internet. Le cache n'y est pas : il est vidé avant.</summary>
    Task ExportAsync(string file, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ILinuxHostManager" />
public sealed class LinuxHostManager(LinuxHostSelector hosts, FileDownloader downloads) : ILinuxHostManager
{
    /// <summary>Place demandée par la distribution et ses programmes, sans les constructions.</summary>
    private const long DistributionSpace = 3L * 1024 * 1024 * 1024;

    private static readonly TimeSpan Short = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(45);

    public LinuxHostSelector Hosts { get; } = hosts;

    internal LinuxBaseImage BaseImage { get; init; } = LinuxBaseImage.ForThisComputer();

    private IWslMachine Machine => Hosts.Machine;

    public async Task<LinuxHostStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        var kind = Hosts.Kind;
        var host = Hosts.Current;
        LinuxHostStatus status = new(kind, host.Name, LinuxHostState.Ready);
        if (kind == LinuxHostKind.Wsl)
        {
            var facts = Machine.Read();
            if (facts.Program is null && !OperatingSystem.IsWindows())
            {
                return status with { State = LinuxHostState.WrongSystem, Message = "WSL demande Windows.", Action = LinuxHostAction.Configure };
            }

            var virtualization = await Machine.ReadVirtualizationAsync(cancellationToken).ConfigureAwait(false);
            var state = WslStates.Resolve(facts, virtualization, WslLinuxHost.DefaultDistribution);
            status = new LinuxHostStatus(kind, host.Name, state) { WslVersion = facts.PackageVersion, Detail = state == LinuxHostState.VirtualizationOff ? virtualization.Machine : null };
            if (!status.IsReady)
            {
                return status;
            }
        }
        else if (kind == LinuxHostKind.Local && host.Problem is not null)
        {
            var state = OperatingSystem.IsLinux() ? LinuxHostState.RightsMissing : LinuxHostState.WrongSystem;
            return new LinuxHostStatus(kind, host.Name, state) { Message = state == LinuxHostState.WrongSystem ? "« Cet ordinateur » demande Linux." : LinuxHostStates.Message(state) };
        }

        try
        {
            var result = await host.ExecuteAsync(StatusScript(host.WorkDirectory), cancellationToken).ConfigureAwait(false);
            return Read(status, result.Output, host.DiskFreeSpace);
        }
        catch (LinuxHostException ex)
        {
            return new LinuxHostStatus(kind, host.Name, ex.State) { WslVersion = status.WslVersion, Detail = ex.Message, HostKey = ex.HostKey };
        }
    }

    public async Task<LinuxHostStatus> InstallAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        files ??= new LinuxInstallFiles();
        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.Kind == LinuxHostKind.Wsl && status.State is LinuxHostState.WslMissing or LinuxHostState.PlatformOff)
        {
            await InstallWslAsync(status.State, files.WslPackage, progress, cancellationToken).ConfigureAwait(false);
            status = await StatusAsync(cancellationToken).ConfigureAwait(false);
            if (status.State is LinuxHostState.WslMissing or LinuxHostState.PlatformOff && Machine.Read().RestartPending)
            {
                status = new LinuxHostStatus(status.Kind, status.Name, LinuxHostState.RestartPending);
            }
        }

        if (status.State == LinuxHostState.DistributionMissing)
        {
            await ImportAsync(files.Distribution, progress, cancellationToken).ConfigureAwait(false);
            status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        }

        if (status.State is LinuxHostState.DistributionOutdated or LinuxHostState.ToolsMissing)
        {
            await SetupAsync(status, progress, cancellationToken).ConfigureAwait(false);
            status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        }

        return status.State is LinuxHostState.Ready or LinuxHostState.RestartPending or LinuxHostState.ToolsMissing ? status : throw Refused(status);
    }

    public async Task<LinuxHostStatus> RepairAsync(LinuxInstallFiles? files = null, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Hosts.Kind == LinuxHostKind.Wsl)
        {
            await UnregisterAsync(progress, cancellationToken).ConfigureAwait(false);
            return await InstallAsync(files, progress, cancellationToken).ConfigureAwait(false);
        }

        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.State is not (LinuxHostState.Ready or LinuxHostState.ToolsMissing))
        {
            throw Refused(status);
        }

        await SetupAsync(status, progress, cancellationToken).ConfigureAwait(false);
        return await StatusAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Hosts.Kind == LinuxHostKind.Wsl)
        {
            await UnregisterAsync(progress, cancellationToken).ConfigureAwait(false);
            return;
        }

        await CleanAsync(cancellationToken).ConfigureAwait(false);
        var host = Hosts.Current;

        // Le cache et les restes de NTLike, puis son dossier s'il est vide : le reste n'est pas à lui.
        await host.ExecuteAsync(
            $$"""
            work={{LinuxShell.Quote(host.WorkDirectory)}}
            {{LinuxShell.Template("loops.sh")}}
            [ -d "$work" ] && exec 9<"$work" && flock -n 9 || exit 0
            detach_loops "$work"
            {{Leftovers}} -exec rm -rf --one-file-system -- {} +
            rm -rf --one-file-system -- "$work/cache"
            rmdir -- "$work" 2>/dev/null || true
            """.ReplaceLineEndings("\n"),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<long> CleanAsync(CancellationToken cancellationToken = default)
    {
        var host = Hosts.Current;
        var before = await UsedAsync(host, cancellationToken).ConfigureAwait(false);
        using var busy = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            // L'ouverture d'une session range déjà ce que les autres ont laissé, sous le verrou du dossier.
            await using var session = await host.OpenShellAsync(_ => busy.Cancel(), busy.Token).ConfigureAwait(false);
            var script = new LinuxScript { Name = "clean", Place = LinuxPlace.Host, Body = "ntl_trim_cache 0" };
            var lines = new List<string>();
            if (await session.RunAsync(script, lines.Add, cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new LinuxHostException("Cache impossible à vider : " + string.Join(' ', lines));
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LinuxHostException("Une construction est en cours : le cache lui sert.");
        }

        return Math.Max(0, before - await UsedAsync(host, cancellationToken).ConfigureAwait(false));
    }

    public async Task ExportAsync(string file, IProgress<LinuxHostProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        if (Hosts.Kind != LinuxHostKind.Wsl)
        {
            throw new LinuxHostException("Seule la distribution WSL s'exporte.");
        }

        var status = await StatusAsync(cancellationToken).ConfigureAwait(false);
        if (!status.IsReady)
        {
            throw Refused(status);
        }

        await CleanAsync(cancellationToken).ConfigureAwait(false);
        await RunWslAsync(["--terminate", WslLinuxHost.DefaultDistribution], Short, cancellationToken).ConfigureAwait(false);
        progress?.Report(new LinuxHostProgress("Export de la distribution"));
        var folder = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        string[] format = file.EndsWith("gz", StringComparison.OrdinalIgnoreCase) ? ["--format", "tar.gz"] : [];
        Check(await RunWslAsync(["--export", WslLinuxHost.DefaultDistribution, file, .. format], Long, cancellationToken).ConfigureAwait(false), "Export impossible");
    }

    private static LinuxHostException Refused(LinuxHostStatus status) =>
        new(status.Detail is { } detail && !detail.StartsWith(status.Message, StringComparison.Ordinal) ? $"{status.Message} {detail}" : status.Detail ?? status.Message) { State = status.State, HostKey = status.HostKey };

    private static void Check(WslResult result, string failure)
    {
        if (result.ExitCode != 0)
        {
            throw new LinuxHostException($"{failure} : {result.Describe()}") { State = WslStates.FromCode(result.ErrorCode) ?? LinuxHostState.Failed };
        }
    }

    /// <summary>Dossiers de sessions et de scripts exportés tués, à leur nom exact ; les mêmes que dans <c>session.sh</c> et <c>export.sh</c>.</summary>
    private const string Leftovers = """find "$work" -regextype posix-extended -mindepth 1 -maxdepth 1 -type d -regex '.*/(session-n[0-9a-f]{12}|export\.[0-9]+)'""";

    private static string StatusScript(string workDirectory) => $$"""
        work={{LinuxShell.Quote(workDirectory)}}
        [ ! -r /etc/os-release ] || . /etc/os-release
        printf 'system=%s\nkernel=%s\narchitecture=%s\nversion=%s\n' "${PRETTY_NAME:-Linux}" "$(uname -r)" "$(uname -m)" "$(cat /etc/ntlike-version 2>/dev/null)"
        command -v apt-get >/dev/null && echo apt=1
        folder=$work; while [ ! -d "$folder" ]; do folder=$(dirname -- "$folder"); done
        printf 'free=%s\n' "$(df --output=avail -B1 -- "$folder" | tail -n 1 | tr -d ' ')"
        if [ -d "$work/cache" ]; then printf 'cache=%s\n' "$(du -sx -B1 -- "$work/cache" | cut -f1)"; fi
        if [ -d "$work" ] && exec 9<"$work" && flock -n 9; then
          printf 'left=%s\n' "$({{Leftovers}} -print0 | du -scx -B1 --files0-from=- | tail -n 1 | cut -f1)"
        fi
        for name in {{string.Join(' ', LinuxTools.Programs)}}; do command -v "$name" >/dev/null || printf 'missing=%s\n' "$name"; done
        """.ReplaceLineEndings("\n");

    private static LinuxHostStatus Read(LinuxHostStatus status, string output, long? diskFreeSpace)
    {
        var values = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToLookup(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
        var missing = values["missing"].ToList();
        var outdated = status.Kind == LinuxHostKind.Wsl && values["version"].FirstOrDefault() != LinuxTools.Stamp;
        var state = outdated ? LinuxHostState.DistributionOutdated : missing.Count > 0 ? LinuxHostState.ToolsMissing : LinuxHostState.Ready;
        var canInstall = values["apt"].Any();
        var free = Number("free");
        return new LinuxHostStatus(status.Kind, status.Name, state)
        {
            Message = state != LinuxHostState.ToolsMissing ? LinuxHostStates.Message(state)
                : missing.Count == 1 ? "Un programme manque." : $"{missing.Count.ToString(CultureInfo.InvariantCulture)} programmes manquent.",
            Action = state == LinuxHostState.ToolsMissing && !canInstall ? LinuxHostAction.None : LinuxHostStates.Action(state),
            System = values["system"].FirstOrDefault(),
            Kernel = values["kernel"].FirstOrDefault(),
            Architecture = values["architecture"].FirstOrDefault(),
            WslVersion = status.WslVersion,
            FreeSpace = free is { } inside && diskFreeSpace is { } outside ? Math.Min(inside, outside) : free ?? diskFreeSpace,
            CacheSize = Number("cache") ?? 0,
            LeftoverSize = Number("left"),
            MissingPrograms = missing,
            CanInstallTools = canInstall,
        };

        long? Number(string name) => long.TryParse(values[name].FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static async Task<long> UsedAsync(LinuxShellHost host, CancellationToken cancellationToken)
    {
        var work = LinuxShell.Quote(host.WorkDirectory);
        var result = await host.ExecuteAsync($"[ ! -d {work} ] || du -sx -B1 -- {work} | cut -f1", cancellationToken).ConfigureAwait(false);
        return long.TryParse(result.Output.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0;
    }

    private async Task<WslResult> RunWslAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        Machine.Read().Program is { } program
            ? await new WslCommand(program).RunAsync(arguments, timeout, cancellationToken).ConfigureAwait(false)
            : throw new LinuxHostException(LinuxHostStates.Message(LinuxHostState.WslMissing)) { State = LinuxHostState.WslMissing };

    private async Task InstallWslAsync(LinuxHostState state, string? package, IProgress<LinuxHostProgress>? progress, CancellationToken cancellationToken)
    {
        var facts = Machine.Read();
        progress?.Report(new LinuxHostProgress("Installation de WSL"));
        if (package is null && state == LinuxHostState.WslMissing && facts.Program is { } program)
        {
            // Son code de sortie n'est pas documenté quand un redémarrage est nécessaire : l'état est relu ensuite.
            var code = await Machine.RunElevatedAsync(program, ["--install", "--no-distribution"], cancellationToken).ConfigureAwait(false);
            if (code is not (0 or 3010) && Machine.Read() is { PackageVersion: null, RestartPending: false })
            {
                throw Failed("wsl --install", code);
            }

            return;
        }

        // Sans Internet, ou composant seul : les deux moitiés de « wsl --install ».
        await RunAsync("dism.exe", ["/Online", "/Enable-Feature", "/FeatureName:VirtualMachinePlatform", "/All", "/NoRestart", "/Quiet"], 0, 3010).ConfigureAwait(false);
        if (package is not null)
        {
            await RunAsync("msiexec.exe", ["/i", Path.GetFullPath(package), "/qn", "/norestart"], 0, 1638, 1641, 3010).ConfigureAwait(false);
        }

        async Task RunAsync(string name, string[] arguments, params int[] accepted)
        {
            var code = await Machine.RunElevatedAsync(name, arguments, cancellationToken).ConfigureAwait(false);
            if (!accepted.Contains(code))
            {
                throw Failed(name, code);
            }
        }

        static LinuxHostException Failed(string name, int code) =>
            new($"WSL ne s'est pas installé : {name}, code {code.ToString(CultureInfo.InvariantCulture)}.") { State = LinuxHostState.WslMissing };
    }

    private async Task ImportAsync(string? archive, IProgress<LinuxHostProgress>? progress, CancellationToken cancellationToken)
    {
        var folder = Hosts.Settings.WslDirectoryOrDefault;
        Directory.CreateDirectory(folder);
        if (DiskSpace.Free(folder) is { } free and < DistributionSpace)
        {
            throw new LinuxHostException($"Place insuffisante dans {folder} : {DownloadText.Size(free)} libres, {DownloadText.Size(DistributionSpace)} nécessaires.");
        }

        string? downloaded = null;
        if (archive is null)
        {
            archive = downloaded = Path.Combine(folder, BaseImage.Address.Split('/')[^1]);
            var received = progress is null ? null : new Relay<DownloadProgress>(p => progress.Report(new LinuxHostProgress("Téléchargement d'Ubuntu", p.Percent)));
            await downloads.DownloadAsync(
                new DownloadRequest { Address = BaseImage.Address, Destination = archive, Sha256 = BaseImage.Sha256, Size = BaseImage.Size > 0 ? BaseImage.Size : null },
                received, cancellationToken).ConfigureAwait(false);
        }
        else if (!File.Exists(archive))
        {
            throw new LinuxHostException($"Fichier introuvable : {archive}");
        }

        progress?.Report(new LinuxHostProgress("Création de la distribution"));
        var result = await RunWslAsync(["--import", WslLinuxHost.DefaultDistribution, folder, archive, "--version", "2"], Long, cancellationToken).ConfigureAwait(false);
        Check(result, "Distribution impossible à créer");
        if (downloaded is not null)
        {
            File.Delete(downloaded);
        }
    }

    /// <summary>Installe les programmes par apt, dans une session : ses étapes s'annulent proprement.</summary>
    private async Task SetupAsync(LinuxHostStatus status, IProgress<LinuxHostProgress>? progress, CancellationToken cancellationToken)
    {
        if (!status.CanInstallTools)
        {
            throw new LinuxHostException($"{status.System ?? status.Name} n'a pas apt ; programmes à y installer : {string.Join(", ", status.MissingPrograms)}.") { State = LinuxHostState.ToolsMissing };
        }

        var isWsl = status.Kind == LinuxHostKind.Wsl;
        var text = "Installation des programmes";
        progress?.Report(new LinuxHostProgress(text));
        string? last = null, error = null;
        await using (var session = await Hosts.Current.OpenShellAsync(line => progress?.Report(new LinuxHostProgress(line)), cancellationToken).ConfigureAwait(false))
        {
            var script = new LinuxScript
            {
                Name = "setup",
                Place = LinuxPlace.Host,
                Body = LinuxShell.Template("setup.sh"),
                Arguments = [isWsl ? LinuxTools.Stamp : string.Empty, Hosts.Settings.Mirror?.Trim() ?? string.Empty, .. LinuxTools.Packages.Select(p => p.Package)],
            };
            var code = await session.RunAsync(script, Show, cancellationToken).ConfigureAwait(false);
            if (code != 0)
            {
                throw new LinuxHostException($"Programmes impossibles à installer : {error ?? last ?? "code " + code.ToString(CultureInfo.InvariantCulture)}") { State = status.State };
            }
        }

        if (isWsl)
        {
            // Les réglages de /etc/wsl.conf ne sont lus qu'au démarrage.
            await RunWslAsync(["--terminate", WslLinuxHost.DefaultDistribution], Short, cancellationToken).ConfigureAwait(false);
        }

        void Show(string line)
        {
            const string mark = "##ntlike progress ";
            if (!line.StartsWith(mark, StringComparison.Ordinal))
            {
                // La première erreur est la cause ; les suivantes la répètent en moins précis.
                last = string.IsNullOrWhiteSpace(line) ? last : line.Trim();
                error ??= line.StartsWith("dpkg: error", StringComparison.Ordinal) || line.StartsWith("E: ", StringComparison.Ordinal) ? line.Trim() : null;
            }
            else if (double.TryParse(line[mark.Length..], CultureInfo.InvariantCulture, out var percent))
            {
                progress?.Report(new LinuxHostProgress(text, percent));
            }
        }
    }

    private async Task UnregisterAsync(IProgress<LinuxHostProgress>? progress, CancellationToken cancellationToken)
    {
        var name = WslLinuxHost.DefaultDistribution;
        if (WslStates.Find(Machine.Read(), name) is not { } distribution)
        {
            return;
        }

        progress?.Report(new LinuxHostProgress("Retrait de la distribution"));
        await RunWslAsync(["--terminate", name], Short, cancellationToken).ConfigureAwait(false);
        Check(await RunWslAsync(["--unregister", name], Long, cancellationToken).ConfigureAwait(false), "Distribution impossible à retirer");
        if (distribution.Directory is { } folder && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }
    }

    /// <summary><see cref="Progress{T}"/> passerait par une autre file : l'ordre des avancements serait perdu.</summary>
    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
