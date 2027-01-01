using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ntlike.App.Services;

/// <summary>État de la machine hôte utile à l'interface (système, droits d'administrateur).</summary>
public interface IHostEnvironment
{
    /// <summary>Vrai sous Windows (seul système où les images peuvent être modifiées).</summary>
    bool IsWindows { get; }

    /// <summary>Vrai si le processus s'exécute avec les droits d'administrateur (requis par DISM).</summary>
    bool IsElevated { get; }

    /// <summary>Description du système (ex. « Microsoft Windows 10.0.26100 »).</summary>
    string OsDescription { get; }

    /// <summary>Architecture de la machine hôte (ex. <c>X64</c>, <c>Arm64</c>).</summary>
    Architecture OsArchitecture { get; }
}

/// <summary>
/// Implémentation par défaut : l'élévation est fournie par un délégué (l'hôte WPF passe celui de la plateforme Windows),
/// et vaut faux si le délégué échoue.
/// </summary>
public sealed class HostEnvironment : IHostEnvironment
{
    private readonly Func<bool> _isElevated;

    public HostEnvironment(Func<bool>? isElevated = null)
    {
        _isElevated = isElevated ?? (() => false);
    }

    public bool IsWindows => OperatingSystem.IsWindows();

    public bool IsElevated
    {
        get
        {
            try
            {
                return _isElevated();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
        }
    }

    public string OsDescription => RuntimeInformation.OSDescription;

    public Architecture OsArchitecture => RuntimeInformation.OSArchitecture;
}

/// <summary>Ouverture de dossiers, de fichiers et de liens avec l'Explorateur ou le navigateur.</summary>
public interface IShellService
{
    /// <summary>Ouvre un dossier dans l'Explorateur.</summary>
    void OpenFolder(string path);

    /// <summary>Ouvre l'Explorateur en sélectionnant le fichier.</summary>
    void ShowInFolder(string filePath);

    /// <summary>Ouvre un fichier avec l'application associée.</summary>
    void OpenFile(string path);

    /// <summary>Ouvre une adresse http(s) dans le navigateur.</summary>
    void OpenUrl(string url);
}

/// <summary>
/// Implémentation par <see cref="Process.Start(ProcessStartInfo)"/> (Explorateur Windows). Les erreurs sont levées en
/// <see cref="InvalidOperationException"/> avec un message français ; les pages les affichent via <c>IDialogService</c>.
/// </summary>
public sealed class ShellService : IShellService
{
    private readonly Action<ProcessStartInfo> _start;

    public ShellService(Action<ProcessStartInfo>? start = null)
    {
        _start = start ?? (info => Process.Start(info)?.Dispose());
    }

    public void OpenFolder(string path) => Start(Explorer(QuoteForExplorer(Require(path, nameof(path)))), $"Impossible d'ouvrir le dossier {path}");

    public void ShowInFolder(string filePath) =>
        Start(Explorer("/select," + QuoteForExplorer(Require(filePath, nameof(filePath)))), $"Impossible d'afficher {filePath} dans l'Explorateur");

    public void OpenFile(string path) =>
        Start(new ProcessStartInfo(Require(path, nameof(path))) { UseShellExecute = true }, $"Impossible d'ouvrir {path}");

    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(Require(url, nameof(url)), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Adresse non valide (http ou https attendu) : {url}");
        }

        Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }, $"Impossible d'ouvrir {url}");
    }

    private static ProcessStartInfo Explorer(string arguments) => new("explorer.exe", arguments) { UseShellExecute = true };

    /// <summary>Chemin entre guillemets pour explorer.exe ; une racine de lecteur (<c>C:\</c>) est passée telle quelle (un <c>\"</c> final serait mal interprété).</summary>
    internal static string QuoteForExplorer(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + "\\" : "\"" + trimmed + "\"";
    }

    private static string Require(string value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException("Chemin ou adresse vide.", name) : value.Trim();

    private void Start(ProcessStartInfo info, string error)
    {
        try
        {
            _start(info);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            throw new InvalidOperationException($"{error} : {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Cycle de vie de l'application : gardes de fermeture (ex. confirmer le démontage d'une image) et tâches de nettoyage
/// exécutées à la fermeture (démonter les ISO montées, l'image en consultation...). L'hôte WPF appelle
/// <see cref="CanClose"/> puis <see cref="ShutdownAsync"/> à la fermeture de la fenêtre principale.
/// </summary>
public sealed class AppLifetime
{
    /// <summary>Temps laissé à une tâche quand une autre, comme le démontage d'une image, a déjà pris tout le délai.</summary>
    private static readonly TimeSpan LastChance = TimeSpan.FromSeconds(20);

    private readonly List<Func<bool>> _guards = new();
    private readonly List<(string Name, Func<CancellationToken, Task> Task)> _shutdownTasks = new();
    private readonly ActivityLog? _log;

    public AppLifetime(ActivityLog? log = null)
    {
        _log = log;
    }

    /// <summary>Ajoute une garde : elle retourne faux pour annuler la fermeture (après avoir demandé à l'utilisateur).</summary>
    public void AddCloseGuard(Func<bool> guard)
    {
        ArgumentNullException.ThrowIfNull(guard);
        lock (_guards)
        {
            _guards.Add(guard);
        }
    }

    /// <summary>Ajoute une tâche de nettoyage exécutée à la fermeture (dans l'ordre d'ajout ; une erreur n'empêche pas les suivantes).</summary>
    public void AddShutdownTask(string name, Func<CancellationToken, Task> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        lock (_shutdownTasks)
        {
            _shutdownTasks.Add((name, task));
        }
    }

    /// <summary>Interroge les gardes ; s'arrête à la première qui refuse.</summary>
    public bool CanClose()
    {
        List<Func<bool>> guards;
        lock (_guards)
        {
            guards = _guards.ToList();
        }

        return guards.All(guard => guard());
    }

    /// <summary>
    /// Exécute les tâches de nettoyage, avec un délai global. Une fois ce délai passé, chaque tâche restante garde un court moment : une longue
    /// tâche n'empêche pas les suivantes.
    /// </summary>
    /// <returns>Noms des tâches en échec ou annulées.</returns>
    public async Task<IReadOnlyList<string>> ShutdownAsync(TimeSpan timeout)
    {
        List<(string Name, Func<CancellationToken, Task> Task)> tasks;
        lock (_shutdownTasks)
        {
            tasks = _shutdownTasks.ToList();
        }

        var least = timeout < LastChance ? timeout : LastChance;
        var clock = Stopwatch.StartNew();
        var failed = new List<string>();
        foreach (var (name, task) in tasks)
        {
            var left = timeout - clock.Elapsed;
            using var cancellation = new CancellationTokenSource(left > least ? left : least);
            try
            {
                await task(cancellation.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed.Add(name);
                _log?.Error($"Nettoyage « {name} » : {ex.Message}");
            }
        }

        return failed;
    }
}
