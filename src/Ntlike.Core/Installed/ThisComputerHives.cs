using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Installed;

/// <summary>Copies des ruches de cet ordinateur, faites par <c>reg save</c> et gardées quelques minutes.</summary>
public sealed class ThisComputerHives(IProcessRunner runner) : ILiveHives, IDisposable
{
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"Windows\System32\config\SOFTWARE"] = @"HKLM\SOFTWARE",
        [@"Windows\System32\config\SYSTEM"] = @"HKLM\SYSTEM",
        [@"Windows\System32\config\SAM"] = @"HKLM\SAM",
        [@"Windows\System32\config\SECURITY"] = @"HKLM\SECURITY",
        [@"Windows\System32\config\DEFAULT"] = @"HKU\.DEFAULT",
    };

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Path, DateTime Written)> _copies = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _old = [];
    private string? _folder;

    /// <summary>Racine du Windows démarré ; remplaçable dans les tests.</summary>
    internal string? SystemRoot { get; init; } = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) : null;

    /// <exception cref="IOException">Windows refuse la copie (compte sans élévation).</exception>
    public string? Find(string imageRoot, string relativePath)
    {
        if (SystemRoot is null || !WinPath.EqualsPath(imageRoot, SystemRoot) || !Keys.TryGetValue(relativePath, out var key))
        {
            return null;
        }

        lock (_gate)
        {
            if (_copies.TryGetValue(key, out var copy) && DateTime.UtcNow - copy.Written < Fresh && File.Exists(copy.Path))
            {
                return copy.Path;
            }

            _folder ??= Directory.CreateTempSubdirectory("ntlike-ruches-").FullName;
            if (copy.Path is not null)
            {
                _old.Add(copy.Path);
            }

            _old.RemoveAll(TryDelete);
            var path = Path.Combine(_folder, Guid.NewGuid().ToString("N"));
            var result = Task.Run(() => runner.RunAsync(new ProcessRequest(@"C:\Windows\System32\reg.exe", $"save {CommandLine.QuoteAlways(key)} {CommandLine.QuoteAlways(path)} /y") { Timeout = TimeSpan.FromMinutes(5) })).GetAwaiter().GetResult();
            if (result.ExitCode != 0 || !File.Exists(path))
            {
                throw new IOException($"Registre de cet ordinateur illisible ({key}). {(result.StandardError + result.StandardOutput).Trim()}".TrimEnd());
            }

            _copies[key] = (path, DateTime.UtcNow);
            return path;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _copies.Clear();
            if (_folder is not null)
            {
                try
                {
                    Directory.Delete(_folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Encore lue ; le dossier temporaire de Windows est nettoyé plus tard.
                }

                _folder = null;
            }
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
