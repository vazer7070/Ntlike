using System.Globalization;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Catalog;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Trials;

/// <summary>Marque d'une machine d'essai : dans ses notes Hyper-V, et dans <c>essai.json</c> de son dossier.</summary>
internal sealed record TrialMark
{
    public const string FileName = "essai.json";

    public string Name { get; init; } = string.Empty;

    public string Folder { get; init; } = string.Empty;

    /// <summary>Ordinateur et programme qui font l'essai.</summary>
    public string Computer { get; init; } = Environment.MachineName;

    public int ProcessId { get; init; } = BuildJournals.ThisProcess.Id;

    public DateTimeOffset? ProcessStarted { get; init; } = BuildJournals.ThisProcess.Started;

    public DateTimeOffset Created { get; init; } = DateTimeOffset.Now;

    public bool Kept { get; init; }

    public string ToJson() => NtlikeJson.Serialize(this, indented: false);

    public static TrialMark? Parse(string? text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : NtlikeJson.Deserialize<TrialMark>(text) is { Name.Length: > 0 } mark ? mark : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Machines d'essai d'Hyper-V, par Windows PowerShell (<c>Templates/Trials/HyperV.ps1</c>).</summary>
public sealed class HyperVTrialHost(IProcessRunner runner, IFileSystem files, IToolLocator tools) : ITrialHost
{
    private const string Library = "Trials/HyperV.ps1";

    /// <summary>Ce que le script de l'ordinateur a de plus que celui de la machine : ouvrir la session, copier, arrêter le script, effacer.</summary>
    private static readonly TimeSpan AroundJob = TimeSpan.FromMinutes(15);

    /// <summary>Le programme qui a créé cette machine travaille encore. Remplaçable dans les tests.</summary>
    internal Func<TrialMark, bool> IsAlive { get; init; } = mark => BuildJournals.Lives(mark.Computer, mark.ProcessId, mark.ProcessStarted, mark.Created);

    public async Task<TrialHostStatus> ReadStatusAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() && tools.PowerShellPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new TrialHostStatus { State = TrialHostState.NotSupported };
        }

        return await RunAsync<TrialHostStatus>(layout, "Status", [], cancellationToken, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
    }

    public async Task<bool> EnableAsync(WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default) =>
        (await RunAsync<EnableResult>(layout, "Enable", [], cancellationToken, TimeSpan.FromHours(1), output).ConfigureAwait(false)).Restart;

    public async Task<IReadOnlyList<string>> CreateAsync(TrialMachine machine, WorkspaceLayout layout, Action<string>? output = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(layout);
        TrialActivity.Begin(machine);
        files.RestrictDirectory(machine.Folder, contents: false);
        var mark = new TrialMark { Name = machine.Name, Folder = machine.Folder };
        files.WriteDurable(WinPath.Combine(machine.Folder, TrialMark.FileName), mark.ToJson());
        if (machine.Media == TrialMediaKind.Wim)
        {
            await ApplyAsync(machine, layout, output, cancellationToken).ConfigureAwait(false);
        }

        var hardware = machine.Hardware;
        var result = await RunAsync<CreateResult>(layout, "Create", new()
        {
            ["NtlName"] = machine.Name,
            ["NtlFolder"] = machine.Folder,
            ["NtlMark"] = mark.ToJson(),
            ["NtlMedia"] = machine.Media.ToString().ToLowerInvariant(),
            ["NtlMediaPath"] = machine.MediaPath,

            // Un disque enfant ne se lit pas seul : le système Linux est contrôlé sur son disque.
            ["NtlCopyDisk"] = machine.System == PresetSystem.Linux,
            ["NtlSystemDisk"] = machine.SystemDisk,
            ["NtlDiskGb"] = hardware.DiskSizeGb,
            ["NtlDataDisk"] = machine.DataDisk is null ? null : machine.DataDiskPath,
            ["NtlDataGb"] = machine.DataDisk?.SizeGb ?? 0,
            ["NtlDataFirst"] = machine.DataDisk?.First == true,
            ["NtlAnswerFile"] = machine.AnswerFile,
            ["NtlAnswerDisc"] = machine.AnswerDisc,
            ["NtlExtraIso"] = machine.ExtraIso,
            ["NtlSwitch"] = hardware.Switch.Length == 0 ? null : hardware.Switch,
            ["NtlMemoryMb"] = hardware.MemoryMb,
            ["NtlProcessors"] = hardware.Processors,
            ["NtlSecureBoot"] = hardware.SecureBoot switch
            {
                TrialSecureBoot.Off => null,
                TrialSecureBoot.MicrosoftUefiCa => "MicrosoftUEFICertificateAuthority",
                _ => "MicrosoftWindows",
            },
            ["NtlTpm"] = hardware.Tpm,
        }, cancellationToken, TimeSpan.FromHours(2), output).ConfigureAwait(false);
        return result.Notes ?? [];
    }

    public async Task<string?> StartAsync(TrialMachine machine, bool fromMedia, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var note = (await RunAsync<StartResult>(layout, "Start", new() { ["NtlName"] = machine.Name, ["NtlFromMedia"] = fromMedia, ["NtlKeys"] = machine.AsksForKey, ["NtlLeastMb"] = fromMedia ? machine.LeastMemoryMb : TrialMachine.LowestMemoryMb }, cancellationToken).ConfigureAwait(false)).Note;
        return string.IsNullOrEmpty(note) ? null : note;
    }

    public Task StopAsync(TrialMachine machine, bool cut, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return RunAsync<DoneResult>(layout, "Stop", new() { ["NtlName"] = machine.Name, ["NtlCut"] = cut }, cancellationToken);
    }

    public Task<TrialMachineState> ReadAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return RunAsync<TrialMachineState>(layout, "State", new() { ["NtlName"] = machine.Name, ["NtlLogs"] = machine.LogDirectory }, cancellationToken, TimeSpan.FromMinutes(5), environment: Accounts(accounts));
    }

    public async Task<byte[]?> CaptureAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        try
        {
            var image = (await RunAsync<ScreenResult>(layout, "Screen", new() { ["NtlName"] = machine.Name }, cancellationToken, TimeSpan.FromMinutes(2)).ConfigureAwait(false)).Image;
            return string.IsNullOrEmpty(image) ? null : Convert.FromBase64String(image);
        }
        catch (Exception ex) when (ex is TrialHostException or FormatException)
        {
            // Une capture manquée n'arrête pas un essai.
            return null;
        }
    }

    public async Task<string> RunAsync(TrialMachine machine, IReadOnlyList<TrialAccount> accounts, TrialGuestJob job, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(job);
        var folder = WinPath.Combine(machine.Folder, "travail-" + Guid.NewGuid().ToString("N")[..8]);
        files.CreateDirectory(folder);
        try
        {
            foreach (var (name, text) in job.Files)
            {
                files.WriteAllText(WinPath.Combine(folder, name), text, TextFileEncoding.Utf8Bom);
            }

            var environment = Accounts(accounts);
            var number = 0;
            foreach (var (name, value) in job.Secrets)
            {
                environment[$"NTL_SECRET_NAME_{number}"] = name;
                environment[$"NTL_SECRET_{number}"] = value;
                number++;
            }

            var result = await RunAsync<JsonElement?>(layout, "Job", new()
            {
                ["NtlName"] = machine.Name,
                ["NtlJob"] = folder,
                ["NtlMain"] = job.Main,
                ["NtlArguments"] = job.Arguments,
                ["NtlCopies"] = job.Copies.ToArray(),
                ["NtlLimitSeconds"] = (int)job.Timeout.TotalSeconds,
                ["NtlLimitText"] = TrialText.Duration((int)job.Timeout.TotalSeconds),
            }, cancellationToken, job.Timeout + AroundJob, environment: environment).ConfigureAwait(false);
            return result!.Value.GetRawText();
        }
        finally
        {
            if (files.DirectoryExists(folder))
            {
                files.Delete(folder, recurse: true);
            }
        }
    }

    public async Task<string> FingerprintAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        return (await RunAsync<TextResult>(layout, "Fingerprint", new() { ["NtlDataDisk"] = machine.DataDiskPath }, cancellationToken).ConfigureAwait(false)).Text ?? string.Empty;
    }

    public async Task KeepAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        TrialActivity.End(machine);
        var mark = (new TrialMark { Name = machine.Name, Folder = machine.Folder, Kept = true }).ToJson();
        await RunAsync<DoneResult>(layout, "Mark", new() { ["NtlName"] = machine.Name, ["NtlMark"] = mark, ["NtlAnswerDisc"] = machine.AnswerDisc }, cancellationToken).ConfigureAwait(false);

        // Le dossier n'est dit gardé qu'avec sa machine.
        files.WriteDurable(WinPath.Combine(machine.Folder, TrialMark.FileName), mark);
    }

    public Task RemoveAsync(TrialMachine machine, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        TrialActivity.End(machine);
        return RemoveAsync(new TrialLeftover { Name = machine.Name, Folder = machine.Folder }, layout, cancellationToken);
    }

    public async Task<IReadOnlyList<TrialLeftover>> FindAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var machines = (await RunAsync<ListResult>(layout, "List", [], cancellationToken, TimeSpan.FromMinutes(5)).ConfigureAwait(false)).Machines ?? [];
        var found = machines.Select(m => (Mark: TrialMark.Parse(m.Mark), m.MachineId)).Where(m => m.Mark is not null).Select(m => Describe(m.Mark!, m.MachineId)).ToList();
        return [.. found, .. TrialFolders.Find(files, layout).Where(m => !found.Exists(f => WinPath.EqualsPath(f.Folder, m.Folder))).Select(m => Describe(m with { Name = m.Name }, string.Empty))];
    }

    public async Task RemoveAsync(TrialLeftover leftover, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(leftover);
        if (TrialMark.Parse(files.FileExists(WinPath.Combine(leftover.Folder, TrialMark.FileName)) ? files.ReadAllText(WinPath.Combine(leftover.Folder, TrialMark.FileName)) : null) is null)
        {
            // Sans sa marque, le dossier n'est pas à nous ; la machine, si elle en a une, l'est encore.
            await RunAsync<DoneResult>(layout, "Remove", new() { ["NtlName"] = leftover.Name, ["NtlFolder"] = layout.TempDirectory }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await RunAsync<DoneResult>(layout, "Remove", new() { ["NtlName"] = leftover.Name, ["NtlFolder"] = leftover.Folder }, cancellationToken).ConfigureAwait(false);
        await TrialFolders.DeleteAsync(files, leftover.Folder, Task.Delay).ConfigureAwait(false);
    }

    private TrialLeftover Describe(TrialMark mark, string id) => new()
    {
        Name = mark.Name,
        MachineId = id,
        Folder = mark.Folder,
        Kept = mark.Kept,
        Busy = TrialActivity.IsBusy(mark, IsAlive),
        Bytes = TrialFolders.Size(files, mark.Folder),
    };

    /// <summary>Applique l'image à un disque neuf, comme <c>output.virtualDisk</c>.</summary>
    private async Task ApplyAsync(TrialMachine machine, WorkspaceLayout layout, Action<string>? output, CancellationToken cancellationToken)
    {
        var script = InstalledHost.ComposeText(
            EmbeddedTemplates.ReadText("Media/Common.ps1").TrimStart('\uFEFF') + "\r\n" + EmbeddedTemplates.ReadText("Media/CreateVirtualDisk.ps1").TrimStart('\uFEFF'),
            new Dictionary<string, object?>
            {
                ["NtlDiskPath"] = machine.SystemDisk,
                ["NtlWorkPath"] = WinPath.Combine(machine.Folder, "systeme.ntlike.vhdx"),
                ["NtlSizeMb"] = machine.Hardware.DiskSizeGb * 1024,
                ["NtlFixed"] = false,
                ["NtlRecoveryMb"] = 1024,
                ["NtlRecoverySizeFile"] = null,
                ["NtlImage"] = machine.MediaPath,
                ["NtlSwmPattern"] = null,
                ["NtlIndex"] = machine.MediaIndex,
                ["NtlAnswerFile"] = null,
                ["NtlDism"] = tools.DismPath,
                ["NtlLog"] = WinPath.Combine(machine.Folder, "dism.log"),
            },
            "\r\nWrite-NtlResult @{ done = $true }");
        await RunTextAsync<DoneResult>(layout, "image", script, cancellationToken, TimeSpan.FromHours(3), output).ConfigureAwait(false);
    }

    private static Dictionary<string, string> Accounts(IReadOnlyList<TrialAccount> accounts)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < accounts.Count; i++)
        {
            environment[string.Create(CultureInfo.InvariantCulture, $"NTL_TRIAL_USER_{i}")] = accounts[i].User;
            environment[string.Create(CultureInfo.InvariantCulture, $"NTL_TRIAL_PASSWORD_{i}")] = accounts[i].Password;
        }

        return environment;
    }

    /// <summary>Script complet d'une action.</summary>
    internal static string Script(string action, Dictionary<string, object?> variables)
    {
        // Une variable qu'aucune action n'a donnée vaut $null, même sous Set-StrictMode ou venue du profil.
        var all = new Dictionary<string, object?>(StringComparer.Ordinal) { ["NtlAction"] = action };
        foreach (var name in new[] { "NtlName", "NtlFolder", "NtlMark", "NtlMedia", "NtlMediaPath", "NtlCopyDisk", "NtlSystemDisk", "NtlDiskGb", "NtlDataDisk", "NtlDataGb", "NtlDataFirst", "NtlAnswerFile", "NtlAnswerDisc", "NtlExtraIso", "NtlSwitch", "NtlMemoryMb", "NtlProcessors", "NtlSecureBoot", "NtlTpm", "NtlFromMedia", "NtlKeys", "NtlLeastMb", "NtlCut", "NtlLogs", "NtlJob", "NtlMain", "NtlArguments", "NtlCopies", "NtlLimitSeconds", "NtlLimitText" })
        {
            all[name] = variables.GetValueOrDefault(name);
        }

        return InstalledHost.ComposeText(EmbeddedTemplates.ReadText(Library), all, string.Empty);
    }

    private Task<T> RunAsync<T>(WorkspaceLayout layout, string action, Dictionary<string, object?> variables, CancellationToken cancellationToken, TimeSpan? timeout = null, Action<string>? output = null, Dictionary<string, string>? environment = null) =>
        RunTextAsync<T>(layout, action.ToLowerInvariant(), Script(action, variables), cancellationToken, timeout, output, environment);

    private async Task<T> RunTextAsync<T>(WorkspaceLayout layout, string name, string script, CancellationToken cancellationToken, TimeSpan? timeout = null, Action<string>? output = null, Dictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var folder = WinPath.Combine(layout.TempDirectory, "Essais");
        var path = WinPath.Combine(folder, $"{name}-{Guid.NewGuid():N}.ps1");
        ProcessResult result;
        try
        {
            files.RestrictDirectory(layout.TempDirectory, contents: false);
            files.CreateDirectory(folder);
            using (files.WriteHeldText(path, script, TextFileEncoding.Utf8Bom))
            {
                result = await runner.RunAsync(
                    new ProcessRequest(tools.PowerShellPath, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(path)) { Timeout = timeout ?? TimeSpan.FromMinutes(20), Environment = environment },
                    output is null ? null : line =>
                    {
                        if (!line.StartsWith("##ntlike", StringComparison.Ordinal))
                        {
                            output(line);
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new TrialHostException("Windows PowerShell n'a pas pu être lancé.", ex.Message, ex);
        }
        finally
        {
            if (files.FileExists(path))
            {
                files.Delete(path, recurse: false);
            }
        }

        if (result.TimedOut)
        {
            throw new TrialHostException("Délai dépassé : Hyper-V ne répond pas.");
        }

        var line = result.StandardOutput.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(InstalledHost.ResultPrefix, StringComparison.Ordinal));
        try
        {
            if (line is not null && NtlikeJson.Deserialize<T>(Encoding.UTF8.GetString(Convert.FromBase64String(line[InstalledHost.ResultPrefix.Length..]))) is { } value)
            {
                return value;
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new TrialHostException("Réponse d'Hyper-V illisible.", ex.Message, ex);
        }

        var error = result.StandardError.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        var (message, detail) = ShortText.Fit(error ?? $"PowerShell n'a rien répondu (code {result.ExitCode}).");
        throw new TrialHostException(message, detail);
    }

    private sealed record DoneResult(bool Done);

    private sealed record EnableResult(bool Restart);

    private sealed record CreateResult(IReadOnlyList<string>? Notes);

    private sealed record StartResult(string? Note);

    private sealed record ScreenResult(string? Image);

    private sealed record TextResult(string? Text);

    private sealed record ListResult(IReadOnlyList<ListedMachine>? Machines);

    private sealed record ListedMachine(string Name, string MachineId, string Mark);
}

/// <summary>Machines dont ce programme fait l'essai en ce moment.</summary>
/// <remarks>Le programme vit plus longtemps qu'un essai : s'il n'a pas pu effacer une machine, il ne travaille plus pour autant.</remarks>
internal static class TrialActivity
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Names = new(StringComparer.OrdinalIgnoreCase);

    public static void Begin(TrialMachine machine) => Names[Key(machine.Name, machine.Folder)] = 0;

    public static void End(TrialMachine machine) => Names.TryRemove(Key(machine.Name, machine.Folder), out _);

    /// <summary>L'essai de cette machine tourne, ici ou dans un autre programme.</summary>
    public static bool IsBusy(TrialMark mark, Func<TrialMark, bool> isAlive) => !mark.Kept && isAlive(mark)
        && (mark.ProcessId != BuildJournals.ThisProcess.Id || !mark.Computer.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) || Names.ContainsKey(Key(mark.Name, mark.Folder)));

    private static string Key(string name, string folder) => name + "|" + WinPath.TrimTrailingSeparator(WinPath.Normalize(folder));
}

/// <summary>Dossiers des machines d'essai dans l'espace de travail ; un dossier sans marque n'est pas à NTLike.</summary>
internal static class TrialFolders
{
    /// <summary>Essais d'effacement, deux secondes entre deux.</summary>
    private const int DeleteTries = 6;

    public static IReadOnlyList<TrialMark> Find(IFileSystem files, WorkspaceLayout layout)
    {
        try
        {
            return [.. files.EnumerateFiles(WinPath.Combine(layout.Root, TrialPlanner.FolderName), TrialMark.FileName, recurse: true)
                .Select(f => (Folder: WinPath.GetDirectoryName(WinPath.Normalize(f)) ?? string.Empty, Mark: TrialMark.Parse(files.ReadAllText(f))))
                .Where(f => f.Mark is not null && f.Folder.Length > 0)
                .Select(f => f.Mark! with { Folder = f.Folder })];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Efface le dossier d'une machine, puis celui de l'essai s'il est vide.</summary>
    /// <param name="files">Système de fichiers.</param>
    /// <param name="folder">Dossier de la machine.</param>
    /// <param name="delay">Attente entre deux essais : Hyper-V ou un antivirus peut tenir un disque un instant après la machine.</param>
    public static async Task DeleteAsync(IFileSystem files, string folder, Func<TimeSpan, Task> delay)
    {
        if (!files.FileExists(WinPath.Combine(folder, TrialMark.FileName)))
        {
            return;
        }

        for (var tries = 1; Refusal(files, folder) is { } refusal; tries++)
        {
            if (tries == DeleteTries)
            {
                throw new TrialHostException($"Dossier d'essai non effacé : {ShortText.Path(folder)}", refusal.Message, refusal);
            }

            await delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    /// <summary>Efface ce qui peut l'être ; rend le premier refus. La marque part la dernière : sans elle, un disque resté là ne serait plus retrouvé.</summary>
    private static Exception? Refusal(IFileSystem files, string folder)
    {
        Exception? refusal = null;
        try
        {
            var mark = WinPath.Combine(folder, TrialMark.FileName);
            foreach (var file in files.EnumerateFiles(folder, "*", recurse: true).Where(f => !WinPath.EqualsPath(f, mark)).ToList())
            {
                try
                {
                    files.Delete(file, recurse: false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    refusal ??= ex;
                }
            }

            if (refusal is not null)
            {
                return refusal;
            }

            files.Delete(folder, recurse: true);
            var parent = WinPath.GetDirectoryName(folder);
            if (parent is not null && WinPath.GetFileName(WinPath.GetDirectoryName(parent) ?? string.Empty) == TrialPlanner.FolderName && !files.EnumerateFiles(parent, "*", recurse: true).Any())
            {
                files.Delete(parent, recurse: true);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
    }

    /// <summary>Efface le dossier d'une machine qui n'existe pas, ou plus : celui que l'essai vient de préparer.</summary>
    public static void Forget(IFileSystem files, string folder)
    {
        try
        {
            if (files.DirectoryExists(folder))
            {
                files.Delete(folder, recurse: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sans machine ni marque, un reste ne gêne pas l'essai suivant.
        }
    }

    public static long Size(IFileSystem files, string folder)
    {
        try
        {
            return files.DirectoryExists(folder) ? files.EnumerateFiles(folder, "*", recurse: true).Sum(f => files.GetStamp(f)?.Bytes ?? 0) : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
