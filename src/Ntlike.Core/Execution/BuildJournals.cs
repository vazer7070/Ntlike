using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>Constructions d'un espace de travail : un dossier chacune sous <c>Constructions</c>, avec son journal, ses inventaires et son rapport.</summary>
public sealed class BuildJournals(IFileSystem files)
{
    /// <summary>Dossier des constructions dans l'espace de travail.</summary>
    public const string FolderName = "Constructions";

    private const string FileName = "journal.json", PreviousName = "journal.precedent.json";

    private readonly IFileSystem _files = files ?? throw new ArgumentNullException(nameof(files));
    private (string Id, string Text)? _last;

    /// <summary>Le programme qui construit existe-t-il encore ? Remplaçable dans les tests.</summary>
    internal Func<BuildJournal, bool> IsAlive { get; init; } = IsProcessAlive;

    /// <summary>Dossier d'une construction.</summary>
    public static string FolderOf(string workspace, string id) => WinPath.Combine(workspace, FolderName, id);

    /// <summary>Écrit le journal ; l'écriture précédente reste à côté, pour un disque qui perdrait la dernière.</summary>
    public void Save(BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var path = WinPath.Combine(journal.Folder, FileName);
        var text = NtlikeJson.Serialize(journal);
        if (_files.FileExists(path) && _last?.Id == journal.Id)
        {
            _files.WriteDurable(WinPath.Combine(journal.Folder, PreviousName), _last.Value.Text);
        }

        _files.WriteDurable(path, text);
        _last = (journal.Id, text);
    }

    /// <summary>Lit un journal ; null s'il est absent ou illisible.</summary>
    public BuildJournal? Read(string workspace, string id)
    {
        var folder = FolderOf(workspace, id);
        return Read(WinPath.Combine(folder, FileName)) ?? Read(WinPath.Combine(folder, PreviousName));
    }

    /// <summary>Constructions de l'espace de travail, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<BuildJournal> List(string workspace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspace);
        try
        {
            return [.. _files.EnumerateFiles(WinPath.Combine(workspace, FolderName), "journal*.json", recurse: true)
                .Select(f => WinPath.GetFileName(WinPath.GetDirectoryName(WinPath.Normalize(f)) ?? string.Empty))
                .Where(id => id.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(id => Read(workspace, id))
                .OfType<BuildJournal>()
                .OrderByDescending(j => j.Updated)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>La construction travaille encore.</summary>
    public bool IsRunning(BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return journal.State == BuildState.Running && IsAlive(journal);
    }

    /// <summary>
    /// La construction a peut-être laissé des images montées : son programme a disparu, ou son retour arrière n'a pas pu les démonter.
    /// </summary>
    public bool IsInterrupted(BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        return !journal.Installed && (journal.State == BuildState.Running ? !IsAlive(journal) : journal is { CanResume: true, OpenScopes.Count: > 0 });
    }

    /// <summary>Dernière construction à reprendre ou à abandonner avant d'en commencer une autre (<see cref="IsInterrupted"/>), ou null.</summary>
    public BuildJournal? Interrupted(string workspace) => List(workspace).FirstOrDefault(IsInterrupted);

    /// <summary>Construction que « Reprendre » continuerait : l'interrompue, sinon la dernière si elle a échoué ou a été annulée.</summary>
    public BuildJournal? Resumable(string workspace) => Resumable(List(workspace));

    /// <summary>La même, dans une liste déjà lue (<see cref="List"/>).</summary>
    public BuildJournal? Resumable(IReadOnlyList<BuildJournal> all)
    {
        ArgumentNullException.ThrowIfNull(all);
        return all.FirstOrDefault(IsInterrupted) ?? all.Take(1).FirstOrDefault(j => j.CanResume && j.State != BuildState.Running);
    }

    /// <summary>Dernière construction de ce preset (nom ou fichier) depuis cette source, si elle ne travaille plus ; null sinon.</summary>
    public BuildJournal? LastOf(string workspace, string preset, string? presetFile, string source) =>
        List(workspace).FirstOrDefault(j => (string.Equals(j.Preset, preset, StringComparison.Ordinal) || (presetFile is not null && WinPath.EqualsPath(j.PresetFile, presetFile)))
            && WinPath.EqualsPath(j.Sources.FirstOrDefault()?.Path, source)) is { } last && !IsRunning(last) ? last : null;

    /// <summary>
    /// Abandonne une construction : images démontées sans enregistrer, ruches déchargées, fichiers temporaires effacés. Si l'ordinateur ne
    /// peut pas être remis en état, elle reste à reprendre ou à abandonner.
    /// </summary>
    public async Task<ExecutionResult> AbandonAsync(BuildJournal journal, PlanExecutor executor, IToolLocator tools, ExecutionOptions? options = null, IExecutionObserver? observer = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(executor);
        var hasMounts = journal.System == PresetSystem.Windows && journal.OpenScopes.Exists(s => s.MountDirectory is not null);
        var mounted = hasMounts ? await executor.GetMountedImagesAsync().ConfigureAwait(false) : null;
        var result = await executor.ExecuteAsync(BuildResume.AbandonPlan(journal, tools, mounted), options, observer, cancellationToken).ConfigureAwait(false);
        if (result.Success && hasMounts && await executor.GetMountedImagesAsync().ConfigureAwait(false) is { } left && journal.OpenScopes.Find(s => s.FindIn(left) is not null) is { } scope)
        {
            (result.Success, result.Error) = (false, $"L'image est restée montée : {scope.MountDirectory}.");
        }

        if (result.Success)
        {
            (journal.State, journal.Updated, journal.OpenScopes) = (BuildState.Abandoned, DateTimeOffset.Now, []);
            Save(journal);
        }

        return result;
    }

    /// <summary>Efface une construction de la liste, avec son journal et son rapport ; les images produites restent.</summary>
    public void Delete(BuildJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        _files.Delete(journal.Folder, recurse: true);
    }

    private BuildJournal? Read(string path)
    {
        try
        {
            return _files.FileExists(path) && NtlikeJson.Deserialize<BuildJournal>(_files.ReadAllText(path)) is { } journal ? journal : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsProcessAlive(BuildJournal journal) => Lives(journal.Machine, journal.ProcessId, journal.ProcessStarted, journal.Updated);

    /// <summary>Sous Linux, un processus tué garde son numéro tant que celui qui l'a lancé n'a pas lu sa fin : il ne travaille plus.</summary>
    private static bool IsDefunct(int processId)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            var text = File.ReadAllText($"/proc/{processId}/stat");
            return text.LastIndexOf(')') is var end and > 0 && end + 2 < text.Length && text[end + 2] is 'Z' or 'X';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Le programme qui a écrit cette trace existe-t-il encore ?</summary>
    /// <param name="machine">Son ordinateur.</param>
    /// <param name="processId">Son numéro de processus.</param>
    /// <param name="started">Départ de ce processus.</param>
    /// <param name="updated">Dernière trace.</param>
    internal static bool Lives(string? machine, int processId, DateTimeOffset? started, DateTimeOffset updated)
    {
        if (!string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            // Espace de travail partagé : l'autre ordinateur travaille peut-être encore.
            return DateTimeOffset.Now - updated < TimeSpan.FromHours(12);
        }

        if (processId <= 0)
        {
            return false;
        }

        if (processId == Environment.ProcessId)
        {
            return started == ThisProcess.Started;
        }

        try
        {
            using var process = Process.GetProcessById(processId);

            // Un numéro de processus est réemployé : la date de départ tranche.
            return !process.HasExited && !IsDefunct(processId) && (started is not { } date || (process.StartTime.ToUniversalTime() - date.UtcDateTime).Duration() < TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Processus absent ; ou d'un autre compte : alors il existe.
            return ex is Win32Exception;
        }
    }

    internal static (int Id, DateTimeOffset? Started) ThisProcess { get; } = Current();

    private static (int, DateTimeOffset?) Current()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            return (process.Id, new DateTimeOffset(process.StartTime.ToUniversalTime()));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return (Environment.ProcessId, null);
        }
    }
}
