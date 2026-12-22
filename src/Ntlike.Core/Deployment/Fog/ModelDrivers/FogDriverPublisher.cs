using System.Text;
using Ntlike.Core.Deployment.Fog.Publishing;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Bilan d'un envoi de pilotes.</summary>
/// <param name="Sent">Fichiers envoyés.</param>
/// <param name="SentBytes">Octets envoyés.</param>
/// <param name="Unchanged">Fichiers déjà à jour.</param>
/// <param name="Removed">Fichiers retirés du serveur.</param>
/// <param name="ScriptsInstalled">Le script de FOS est en place ; sinon il reste à lancer <c>install.sh</c>.</param>
public sealed record FogDriverPublishResult(int Sent, long SentBytes, int Unchanged, int Removed, bool ScriptsInstalled);

/// <summary>
/// Dépose les pilotes sur le serveur FOG : seuls les fichiers nouveaux ou modifiés (taille, date) sont envoyés, et ceux qui ont
/// disparu du modèle sont retirés. Le script de FOS est ensuite installé avec les droits root.
/// </summary>
public sealed class FogDriverPublisher(FogDriverKit kit, IFogServerShell shell, string? sudoPassword = null)
{
    /// <summary>Dossier du compte SSH qui reçoit les scripts : jamais le partage, où un autre poste pourrait les modifier.</summary>
    internal string HomeFolder { get; init; } = ".ntlike-fog";

    /// <summary>Précision des dates de SFTP.</summary>
    private static readonly TimeSpan DatePrecision = TimeSpan.FromSeconds(2);

    /// <summary>Contrôle le dossier du serveur et sa place, sans rien y écrire.</summary>
    /// <param name="fail">Reçoit chaque problème.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task CheckAsync(Action<string> fail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fail);
        var target = "/" + kit.ServerDirectory.Trim('/');
        var quoted = FogDriverKit.ShellQuote(target);

        // Le dossier n'existe pas forcément : c'est alors son premier parent existant qui compte.
        var state = await shell.RunAsync(
            $"d={quoted}; while [ ! -e \"$d\" ]; do d=$(dirname \"$d\"); done; "
            + "if [ -w \"$d\" ]; then echo writable; elif sudo -n true 2>/dev/null; then echo sudo; else echo denied; fi; "
            + $"df -Pk \"$d\" | awk 'NR==2 {{print $4}}'; du -sk {quoted} 2>/dev/null | cut -f1",
            null,
            cancellationToken).ConfigureAwait(false);
        var lines = state.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.FirstOrDefault() == "denied"
            && (string.IsNullOrEmpty(sudoPassword)
                || (await shell.RunAsync("sudo -S -p '' true", sudoPassword, cancellationToken).ConfigureAwait(false)).ExitCode != 0))
        {
            fail($"{target} n'est pas inscriptible sur le serveur et sudo est refusé.");
        }

        // Ce qui est déjà sur le serveur est déduit en entier : l'estimation reste au plus bas.
        var stored = lines.Length > 2 && long.TryParse(lines[2], out var used) ? used * 1024 : 0;
        var needed = kit.Models.Where(m => Directory.Exists(m.Source)).Sum(m => LocalFiles(m).Values.Sum(f => f.Length)) - stored;
        if (lines.Length > 1 && long.TryParse(lines[1], out var free) && free * 1024 < needed)
        {
            fail($"Espace libre dans {target} : {FogPublisher.Megabytes(free * 1024)}, {FogPublisher.Megabytes(needed)} de pilotes à envoyer.");
        }
    }

    public async Task<FogDriverPublishResult> PublishAsync(Action<string>? report = null, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var target = "/" + kit.ServerDirectory.Trim('/');
        await shell.CreateDirectoryAsync(HomeFolder, cancellationToken).ConfigureAwait(false);
        await shell.RunAsync($"chmod 700 {FogDriverKit.ShellQuote(HomeFolder)}", null, cancellationToken).ConfigureAwait(false);
        await SendTextAsync(FogDriverKit.ScriptFileName, kit.FosScript(), cancellationToken).ConfigureAwait(false);
        await SendTextAsync(FogDriverKit.InstallFileName, kit.InstallScript(), cancellationToken).ConfigureAwait(false);

        // Le compte SSH écrit rarement sous /images : le dossier lui est ouvert une fois.
        var writable = await shell.RunAsync($"mkdir -p {FogDriverKit.ShellQuote(target)} 2>/dev/null; test -w {FogDriverKit.ShellQuote(target)}", null, cancellationToken).ConfigureAwait(false);
        if (writable.ExitCode != 0 && await AsRootAsync("--prepare \"$(id -un)\"", cancellationToken).ConfigureAwait(false) is { ExitCode: not 0 } refused)
        {
            throw new FogServerShellException($"{target} n'est pas inscriptible et sudo est refusé. {LastLine(refused.Output)}".TrimEnd());
        }

        var pending = new List<(string Local, string Remote, long Length, DateTime Modified)>();
        var stale = new List<string>();
        var unchanged = 0;
        foreach (var model in kit.Models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = $"{target}/{model.Folder}";
            var local = LocalFiles(model);
            var remote = (await shell.ListAsync(root, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.RelativePath, StringComparer.Ordinal);
            foreach (var (relative, file) in local)
            {
                if (remote.Remove(relative, out var known) && known.Length == file.Length && (known.ModifiedUtc - file.LastWriteTimeUtc).Duration() <= DatePrecision)
                {
                    unchanged++;
                }
                else
                {
                    pending.Add((file.FullName, $"{root}/{relative}", file.Length, file.LastWriteTimeUtc));
                }
            }

            stale.AddRange(remote.Keys.Select(path => $"{root}/{path}"));
            report?.Invoke($"{model.Model} : {local.Count} fichiers");
        }

        foreach (var directory in pending.Select(p => p.Remote[..p.Remote.LastIndexOf('/')]).Distinct(StringComparer.Ordinal))
        {
            await shell.CreateDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
        }

        // Les pilotes sont faits de nombreux petits fichiers : quelques envois en parallèle masquent la latence.
        var total = Math.Max(1, pending.Sum(p => p.Length));
        long done = 0;
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (file, token) =>
        {
            await using var stream = File.OpenRead(file.Local);
            long previous = 0;
            await shell.UploadAsync(stream, file.Remote, file.Modified, bytes =>
            {
                var delta = bytes - Interlocked.Exchange(ref previous, bytes);
                progress?.Invoke(100.0 * Interlocked.Add(ref done, delta) / total);
            }, token).ConfigureAwait(false);
        }).ConfigureAwait(false);

        foreach (var path in stale)
        {
            await shell.DeleteAsync(path, cancellationToken).ConfigureAwait(false);
        }

        var install = await AsRootAsync(string.Empty, cancellationToken).ConfigureAwait(false);
        if (install.ExitCode != 0)
        {
            report?.Invoke(LastLine(install.Output));
        }

        progress?.Invoke(100);
        return new FogDriverPublishResult(pending.Count, pending.Sum(p => p.Length), unchanged, stale.Count, install.ExitCode == 0);
    }

    /// <summary>Fichiers d'un modèle, par chemin relatif séparé par <c>/</c>.</summary>
    internal static Dictionary<string, FileInfo> LocalFiles(FogDriverModel model)
    {
        var root = new DirectoryInfo(model.Source);
        if (!root.Exists)
        {
            throw new DirectoryNotFoundException($"Dossier de pilotes introuvable : {model.Source}");
        }

        var excluded = model.Excluded.Select(e => Path.TrimEndingDirectorySeparator(Path.GetFullPath(e)) + Path.DirectorySeparatorChar).ToList();
        return root.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Where(f => !excluded.Any(e => f.FullName.StartsWith(e, StringComparison.OrdinalIgnoreCase)))
            .ToDictionary(f => Path.GetRelativePath(root.FullName, f.FullName).Replace(Path.DirectorySeparatorChar, '/'), StringComparer.Ordinal);
    }

    private async Task SendTextAsync(string name, string content, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        await shell.UploadAsync(stream, $"{HomeFolder}/{name}", null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lance <c>install.sh</c> en root : directement, par sudo sans mot de passe, sinon avec celui du compte sur l'entrée standard.</summary>
    private async Task<FogServerCommandResult> AsRootAsync(string arguments, CancellationToken cancellationToken)
    {
        var script = $"sh {FogDriverKit.ShellQuote(HomeFolder + "/" + FogDriverKit.InstallFileName)} {arguments}".TrimEnd();
        var probe = await shell.RunAsync("if [ \"$(id -u)\" = 0 ]; then echo root; elif sudo -n true 2>/dev/null; then echo sudo; else echo password; fi", null, cancellationToken).ConfigureAwait(false);
        return probe.Output switch
        {
            "root" => await shell.RunAsync(script, null, cancellationToken).ConfigureAwait(false),
            "sudo" => await shell.RunAsync("sudo -n " + script, null, cancellationToken).ConfigureAwait(false),
            _ when !string.IsNullOrEmpty(sudoPassword) => await shell.RunAsync("sudo -S -p '' " + script, sudoPassword, cancellationToken).ConfigureAwait(false),
            _ => new FogServerCommandResult(1, "sudo demande un mot de passe."),
        };
    }

    private static string LastLine(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
}
