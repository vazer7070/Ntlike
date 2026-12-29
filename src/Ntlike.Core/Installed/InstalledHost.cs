using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;
using PowerShellLiteral = Ntlike.Core.PostSetup.PowerShellLiteral;

namespace Ntlike.Core.Installed;

/// <summary>Un Windows installé n'a pas pu être lu ou modifié ; le message est destiné à l'utilisateur.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Toujours créée avec un message.")]
public sealed class InstalledHostException(string message, string? detail = null, Exception? inner = null) : Exception(message, inner)
{
    public string? Detail { get; } = detail;
}

/// <summary>Windows ouvert par <see cref="InstalledHost.OpenAsync"/>.</summary>
/// <param name="Windows">Ce Windows.</param>
/// <param name="Disk">Disque virtuel que NTLike a attaché, à détacher ensuite ; null sinon.</param>
public sealed record OpenedWindows(InstalledWindows Windows, OpenedDisk? Disk);

/// <summary>Disque virtuel attaché par NTLike.</summary>
/// <param name="Path">Fichier .vhd ou .vhdx choisi.</param>
/// <param name="Root">Racine de son Windows.</param>
/// <param name="Copy">Disque enfant temporaire attaché à sa place pour lire ; null quand le disque lui-même est ouvert en écriture.</param>
public sealed record OpenedDisk(string Path, string Root, string? Copy)
{
    /// <summary>Points de contrôle et disques enfants trouvés à côté.</summary>
    public IReadOnlyList<string> Children { get; init; } = [];

    /// <summary>Ce qu'une modification casserait ; null si rien ne dépend de ce disque.</summary>
    public string? Warning => Children.Count == 0 ? null
        : $"Modifier {ShortText.Cut(WinPath.GetFileName(Path), 40)} rend inutilisable : {ShortText.Cut(Children[0], 40)}{(Children.Count > 1 ? $" et {Children.Count - 1} autre(s)" : string.Empty)}.";
}

/// <summary>Opérations sur un Windows installé, vues des pages et des commandes.</summary>
public interface IInstalledHost
{
    InstalledWindows ThisComputer();

    IReadOnlyList<string> OtherVolumes();

    Task<OpenedWindows> OpenAsync(string? target, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task CloseAsync(OpenedDisk disk, WorkspaceLayout layout);

    Task<OpenedDisk> ReopenAsync(OpenedDisk disk, bool write, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<InstalledComparison> CompareAsync(Preset preset, InstalledRequest options, WorkspaceLayout layout, IPlanInputs? inputs = null, CancellationToken cancellationToken = default);

    Task<RepairResult> InspectAsync(RepairKind kind, InstalledWindows windows, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<UpgradeCheck> CheckUpgradeAsync(UpgradeOptions options, bool scan, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<UpgradeResult> ReadUpgradeAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AvailableUpdate>> SearchUpdatesAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UpdateHistoryEntry>> ReadUpdateHistoryAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);

    Task<KeepState> ReadKeepAsync(Preset preset, WorkspaceLayout layout, CancellationToken cancellationToken = default);

    /// <summary>Secure Boot de cet ordinateur ; null sans UEFI.</summary>
    Task<ComputerSecureBoot?> ReadSecureBootAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default);
}

/// <summary>
/// Accès aux Windows installés : celui de cet ordinateur, celui d'une autre partition ou d'un disque externe, celui d'un disque virtuel.
/// Ouvrir et comparer ne modifient rien.
/// </summary>
public sealed class InstalledHost(IProcessRunner runner, IFileSystem files, IToolLocator tools, IRegistryEditor registry, IImageInventory inventory) : IInstalledHost
{
    internal const string ResultPrefix = "##ntlike result ";

    private const string SoftwareHive = @"Windows\System32\config\SOFTWARE";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(30);

    public static bool IsDiskFile(string? path) =>
        path?.Trim() is { Length: > 0 } text && WinPath.GetExtension(text).ToUpperInvariant() is ".VHD" or ".VHDX";

    /// <summary>Le Windows démarré.</summary>
    /// <exception cref="PlatformNotSupportedException">Pas sous Windows.</exception>
    public InstalledWindows ThisComputer() => InstalledWindowsReader.ReadThisComputer(registry);

    /// <summary>Racines des autres volumes de cet ordinateur qui contiennent un Windows.</summary>
    public IReadOnlyList<string> OtherVolumes()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory);
        return [.. DriveInfo.GetDrives()
            .Where(d => d is { IsReady: true, DriveType: DriveType.Fixed or DriveType.Removable } && !d.Name.Equals(system, StringComparison.OrdinalIgnoreCase))
            .Select(d => d.Name)
            .Where(r => files.FileExists(WinPath.Combine(r, SoftwareHive)))];
    }

    /// <summary>
    /// Ouvre un Windows pour le lire. <paramref name="target"/> vide : cet ordinateur ; sinon un volume, un dossier ou un .vhd/.vhdx, qui n'est
    /// pas modifié : <see cref="ReopenAsync"/> l'ouvre en écriture.
    /// </summary>
    /// <exception cref="InstalledHostException">Pas de Windows, ou disque refusé.</exception>
    public async Task<OpenedWindows> OpenAsync(string? target, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (string.IsNullOrWhiteSpace(target))
        {
            return new OpenedWindows(ThisComputer(), null);
        }

        var path = target.Trim();
        OpenedDisk? disk = null;
        if (IsDiskFile(path))
        {
            (disk, path) = await AttachAsync(path, write: false, letter: null, layout, cancellationToken).ConfigureAwait(false);
        }
        else if (path.Length == 2 && path[1] == ':')
        {
            path += "\\";
        }

        try
        {
            if (WinPath.EqualsPath(path, Path.GetPathRoot(Environment.SystemDirectory)))
            {
                return new OpenedWindows(ThisComputer(), null);
            }

            if (!files.FileExists(WinPath.Combine(path, SoftwareHive)))
            {
                throw new InstalledHostException($"Pas de Windows dans {ShortText.Path(path)}");
            }

            return new OpenedWindows(await InstalledWindowsReader.ReadFolderAsync(path, inventory, cancellationToken).ConfigureAwait(false), disk);
        }
        catch (Exception ex)
        {
            if (disk is not null)
            {
                await CloseAsync(disk, layout).ConfigureAwait(false);
            }

            if (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                throw new InstalledHostException($"Windows illisible dans {ShortText.Path(path)}", ex.Message, ex);
            }

            throw;
        }
    }

    /// <summary>Détache un disque que <see cref="OpenAsync"/> ou <see cref="ReopenAsync"/> avait attaché.</summary>
    public Task CloseAsync(OpenedDisk disk, WorkspaceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(disk);
        return RunAsync<DiskResult>(layout, "Disk", DiskVariables(disk.Path, disk.Copy, null, attach: false));
    }

    /// <summary>Attache de nouveau un disque, à la même lettre : en écriture le temps de le modifier, puis en lecture.</summary>
    /// <exception cref="InstalledHostException">Disque ou lettre pris entre-temps ; le disque est alors détaché.</exception>
    public async Task<OpenedDisk> ReopenAsync(OpenedDisk disk, bool write, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disk);
        ArgumentNullException.ThrowIfNull(layout);
        await CloseAsync(disk, layout).ConfigureAwait(false);
        var (opened, root) = await AttachAsync(disk.Path, write, disk.Root[..1], layout, cancellationToken).ConfigureAwait(false);
        return opened ?? new OpenedDisk(disk.Path, root, null);
    }

    private async Task<(OpenedDisk? Disk, string Root)> AttachAsync(string path, bool write, string? letter, WorkspaceLayout layout, CancellationToken cancellationToken)
    {
        // Même extension : elle donne le format.
        var copy = write ? null : WinPath.Combine(Folder(layout), $"lecture-{Guid.NewGuid():N}{WinPath.GetExtension(path)}");
        var attached = await RunAsync<DiskResult>(layout, "Disk", DiskVariables(path, copy, letter, attach: true), cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = attached.Root ?? throw new InstalledHostException("Pas de Windows sur ce disque.", path);
        return (attached.Attached ? new OpenedDisk(path, root, copy) { Children = attached.Children ?? [] } : null, root);
    }

    internal static Dictionary<string, object?> DiskVariables(string path, string? copy, string? letter, bool attach) => new()
    {
        ["NtlDisk"] = path,
        ["NtlCopy"] = copy,
        ["NtlLetter"] = letter,
        ["NtlAttach"] = attach,
    };

    /// <summary>Compare un Windows à un preset.</summary>
    /// <exception cref="InstalledHostException">Le script n'a pas rendu de résultat.</exception>
    public async Task<InstalledComparison> CompareAsync(Preset preset, InstalledRequest options, WorkspaceLayout layout, IPlanInputs? inputs = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(layout);
        var windows = options.Windows;
        var folder = Folder(layout);
        var output = WinPath.Combine(folder, "comparaison-" + Guid.NewGuid().ToString("N") + ".json");
        var arguments = "-Action Check -Output " + CommandLine.QuoteAlways(output)
            + (options.Users && windows.Online ? " -Users" : string.Empty)
            + (windows.Online ? string.Empty : " -Mount " + CommandLine.QuoteAlways(windows.Root));
        try
        {
            var result = await RunFileAsync(layout, "comparer", InstalledScript.Generate(preset, inputs, windows), arguments, null, cancellationToken).ConfigureAwait(false);
            return (files.FileExists(output) ? InstalledComparison.Parse(files.ReadAllText(output)) : null)
                ?? throw new InstalledHostException("La comparaison n'a pas abouti.", Tail(result));
        }
        finally
        {
            if (files.FileExists(output))
            {
                files.Delete(output, recurse: false);
            }
        }
    }

    /// <summary>Vérifie une partie de Windows, sans rien réparer.</summary>
    public Task<RepairResult> InspectAsync(RepairKind kind, InstalledWindows windows, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(windows);
        ArgumentNullException.ThrowIfNull(layout);
        var variables = InstalledRepair.Variables(windows, new RepairOptions(), layout.ScratchDirectory);
        variables["NtlRepair"] = InstalledRepair.Id(kind);
        variables["NtlFix"] = false;
        return RunAsync<RepairResult>(layout, "Repair", variables, "\r\nWrite-NtlResult (Invoke-NtlRepair)", timeout: TimeSpan.FromHours(4), cancellationToken: cancellationToken);
    }

    /// <summary>Contrôle un support pour cet ordinateur ; avec <paramref name="scan"/>, Setup fait ensuite sa propre analyse.</summary>
    /// <exception cref="InstalledHostException">Support illisible.</exception>
    public Task<UpgradeCheck> CheckUpgradeAsync(UpgradeOptions options, bool scan, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(layout);
        const string scanning = "\r\nif (@($script:NtlFindings | Where-Object { $_.severity -eq 'error' }).Count -eq 0) { Invoke-NtlScan }";
        return RunAsync<UpgradeCheck>(layout, "Upgrade", InstalledUpgrade.Variables(options), $"\r\nTest-NtlUpgrade{(scan ? scanning : string.Empty)}\r\nWrite-NtlResult (Get-NtlUpgradeCheck)", timeout: TimeSpan.FromHours(2), cancellationToken: cancellationToken);
    }

    /// <summary>Ce qu'est devenue la dernière mise à niveau lancée par NTLike sur cet ordinateur.</summary>
    public Task<UpgradeResult> ReadUpgradeAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return RunAsync<UpgradeResult>(layout, "Upgrade", InstalledUpgrade.Variables(new UpgradeOptions()), "\r\nWrite-NtlResult (Get-NtlUpgradeResult)", cancellationToken: cancellationToken);
    }

    /// <summary>Mises à jour que l'agent Windows Update propose à cet ordinateur.</summary>
    public async Task<IReadOnlyList<AvailableUpdate>> SearchUpdatesAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return (await RunAsync<UpdateList<AvailableUpdate>>(layout, "Updates", null, "\r\nWrite-NtlResult @{ items = @(Get-NtlAvailable) }", cancellationToken: cancellationToken).ConfigureAwait(false)).Items;
    }

    /// <summary>Historique de l'agent Windows Update, le plus récent d'abord.</summary>
    public async Task<IReadOnlyList<UpdateHistoryEntry>> ReadUpdateHistoryAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return (await RunAsync<UpdateList<UpdateHistoryEntry>>(layout, "Updates", null, "\r\nWrite-NtlResult @{ items = @(Get-NtlHistory) }", cancellationToken: cancellationToken).ConfigureAwait(false)).Items;
    }

    /// <summary>État de la tâche qui refait les retraits sur cet ordinateur.</summary>
    public Task<KeepState> ReadKeepAsync(Preset preset, WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(layout);
        return RunAsync<KeepState>(layout, "Keep", null, "\r\n" + InstalledScript.LogsLine(preset, "NtlKeepLogs") + "\r\nWrite-NtlResult (Get-NtlKeep)", cancellationToken: cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ComputerSecureBoot?> ReadSecureBootAsync(WorkspaceLayout layout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var script = ComposeText(ComputerSecureBoot.Script, null, "\r\nWrite-NtlResult @{ state = (Get-NtlikeSecureBoot) }");
        var result = await RunFileAsync(layout, "secureboot", script, string.Empty, null, cancellationToken, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
        return (ParseResult<SecureBootResult>(result.StandardOutput) ?? throw new InstalledHostException(FirstLine(result) ?? $"PowerShell n'a rien répondu (code {result.ExitCode}).", Tail(result))).State?.Normalized();
    }

    private sealed record SecureBootResult(ComputerSecureBoot? State);

    /// <summary>
    /// Lance un script de <c>Templates/Installed</c> avec ses variables et relit l'objet qu'il rend par <c>Write-NtlResult</c>.
    /// </summary>
    internal async Task<T> RunAsync<T>(WorkspaceLayout layout, string template, IReadOnlyDictionary<string, object?>? variables = null, string tail = "", Action<string>? outputLine = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        where T : class
    {
        var result = await RunFileAsync(layout, template.ToLowerInvariant(), Compose(template, variables, tail), string.Empty, Filter(outputLine), cancellationToken, timeout).ConfigureAwait(false);
        return ParseResult<T>(result.StandardOutput) ?? throw new InstalledHostException(FirstLine(result) ?? $"PowerShell n'a rien répondu (code {result.ExitCode}).", Tail(result));
    }

    /// <summary>Script complet : variables, fonctions communes, modèle, et une erreur sur une seule ligne.</summary>
    internal static string Compose(string template, IReadOnlyDictionary<string, object?>? variables = null, string tail = "") =>
        ComposeText(InstalledScript.Template(template), variables, tail);

    /// <summary>Le même, autour d'un texte quelconque.</summary>
    internal static string ComposeText(string text, IReadOnlyDictionary<string, object?>? variables, string tail)
    {
        var s = new StringBuilder("$ErrorActionPreference = 'Stop'\r\n$ProgressPreference = 'SilentlyContinue'\r\ntry { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { $null = $_ }\r\n");
        foreach (var (name, value) in variables ?? new Dictionary<string, object?>())
        {
            s.Append('$').Append(name).Append(" = ").Append(Literal(value)).Append("\r\n");
        }

        return s.Append("""
            function Write-NtlResult {
                param($Value)
                [Console]::Out.WriteLine('##ntlike result ' + [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $Value -Depth 6 -Compress))))
            }
            try {

            """).Append(text.TrimStart('\uFEFF')).Append(tail).Append("""

            }
            catch {
                [Console]::Error.WriteLine((($_.Exception.GetBaseException().Message) -replace '\s+', ' ').Trim())
                exit 1
            }
            """).ToString();
    }

    internal static T? ParseResult<T>(string output)
        where T : class
    {
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(ResultPrefix, StringComparison.Ordinal));
        if (line is null)
        {
            return null;
        }

        try
        {
            return NtlikeJson.Deserialize<T>(Encoding.UTF8.GetString(Convert.FromBase64String(line[ResultPrefix.Length..])));
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    private static Action<string>? Filter(Action<string>? outputLine) =>
        outputLine is null ? null : line =>
        {
            if (!line.StartsWith(ResultPrefix, StringComparison.Ordinal))
            {
                outputLine(line);
            }
        };

    internal static string Literal(object? value) => value switch
    {
        null => "$null",
        bool flag => flag ? "$true" : "$false",
        int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        string text => PowerShellLiteral.Quote(text),
        IEnumerable<string> list => "@(" + string.Join(", ", list.Select(i => PowerShellLiteral.Quote(i))) + ")",
        _ => throw new ArgumentException($"Type non pris en charge : {value.GetType().Name}", nameof(value)),
    };

    private static string Folder(WorkspaceLayout layout) => WinPath.Combine(layout.TempDirectory, "Installed");

    private async Task<ProcessResult> RunFileAsync(WorkspaceLayout layout, string name, string script, string arguments, Action<string>? outputLine, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var folder = Folder(layout);
        files.RestrictDirectory(layout.TempDirectory, contents: false);
        files.CreateDirectory(folder);
        var path = WinPath.Combine(folder, $"{name}-{Guid.NewGuid():N}.ps1");
        try
        {
            using (files.WriteHeldText(path, script, TextFileEncoding.Utf8Bom))
            {
                var request = new ProcessRequest(
                    tools.PowerShellPath,
                    ("-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + CommandLine.QuoteAlways(path) + " " + arguments).TrimEnd())
                {
                    Timeout = timeout ?? DefaultTimeout,
                };
                var result = await runner.RunAsync(request, outputLine, cancellationToken).ConfigureAwait(false);
                return result.TimedOut ? throw new InstalledHostException("Délai dépassé : Windows ne répond pas.") : result;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new InstalledHostException("Windows PowerShell n'a pas pu être lancé.", ex.Message, ex);
        }
        finally
        {
            if (files.FileExists(path))
            {
                files.Delete(path, recurse: false);
            }
        }
    }

    private static string? FirstLine(ProcessResult result) =>
        result.StandardError.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } line ? ShortText.Cut(line, 120) : null;

    private static string? Tail(ProcessResult result)
    {
        var lines = (result.StandardError + "\n" + result.StandardOutput).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("##ntlike", StringComparison.Ordinal)).TakeLast(8).ToList();
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private sealed record DiskResult(string? Root, bool Attached, IReadOnlyList<string>? Children);

    private sealed record UpdateList<T>(IReadOnlyList<T> Items);
}
