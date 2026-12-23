using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Envoie un dossier d'image FOG (<c>d1.*</c>) sur le serveur, par SSH : les fichiers arrivent dans le dossier de travail des captures,
/// puis remplacent d'un coup l'image précédente, comme à la fin d'une capture par FOS. Un envoi interrompu reprend où il en était.
/// </summary>
/// <param name="shell">Accès au serveur.</param>
/// <param name="root">Racine des images du serveur (<c>/images</c>).</param>
/// <param name="sudoPassword">Mot de passe de <c>sudo</c>, donné par l'entrée standard ; null = sans mot de passe.</param>
public sealed class FogImagePublisher(IFogServerShell shell, string root, string? sudoPassword = null)
{
    private readonly FogServerAdministrator _administrator = new(shell, sudoPassword);

    /// <summary>Racine des images d'un serveur FOG.</summary>
    public const string DefaultRoot = "/images";

    /// <summary>Fichiers du dossier que le serveur reçoit.</summary>
    public static IReadOnlyList<FileInfo> Files(string folder) => new DirectoryInfo(folder) is { Exists: true } directory
        ? directory.GetFiles("d1*").OrderBy(f => f.Name, StringComparer.Ordinal).ToList()
        : [];

    /// <summary>Contrôle les droits et la place pour ce que <see cref="PublishAsync"/> enverrait.</summary>
    /// <param name="folder">Dossier de l'image sur l'ordinateur ; vide si elle n'est pas encore faite.</param>
    /// <param name="path">Dossier de l'image sous la racine du serveur.</param>
    /// <param name="isRebuilt">Vrai si l'image sera refaite avant l'envoi : rien de ce qui est arrivé ne servira.</param>
    /// <param name="fail">Reçoit chaque problème.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task CheckAsync(string folder, string path, bool isRebuilt, Action<string> fail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fail);
        var images = Quote(Root);
        var state = await shell.RunAsync(
            $"if [ ! -d {images} ]; then echo missing; elif [ -w {images} ]; then echo writable; else echo closed; fi; df -Pk {images} 2>/dev/null | awk 'NR==2 {{print $4}}'",
            null,
            cancellationToken).ConfigureAwait(false);
        var lines = state.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.FirstOrDefault() == "missing")
        {
            fail($"{Root} n'existe pas sur le serveur FOG.");
            return;
        }

        if (lines.FirstOrDefault() == "closed" && !await _administrator.IsAllowedAsync(cancellationToken).ConfigureAwait(false))
        {
            fail($"{Root} n'est pas inscriptible sur le serveur et sudo est refusé.");
        }

        var files = Files(folder);
        if (lines.Length > 1 && long.TryParse(lines[1], out var free) && free * 1024 < files.Sum(f => f.Length))
        {
            var known = await FogServerUpload.ReadAsync(shell, Staging(path), cancellationToken).ConfigureAwait(false);
            var bytes = files.Where(f => isRebuilt || !FogServerUpload.Has(known, f.Name, f.Length, f.LastWriteTimeUtc)).Sum(f => f.Length);
            var freed = known.Values.Where(k => files.All(f => f.Name != k.RelativePath)).Sum(k => k.Length);
            if ((free * 1024) + freed < bytes)
            {
                fail($"Espace libre dans {Root} : {FrenchFormat.Size(free * 1024.0)}, {FrenchFormat.Size(bytes)} à envoyer.");
            }
        }
    }

    /// <summary>Envoie l'image et la met en place.</summary>
    /// <param name="folder">Dossier de l'image sur l'ordinateur.</param>
    /// <param name="path">Dossier de l'image sous la racine du serveur.</param>
    /// <param name="progress">Avancement, de 0 à 100.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Octets envoyés.</returns>
    /// <exception cref="FogServerShellException">Droits, place ou connexion.</exception>
    public async Task<long> PublishAsync(string folder, string path, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var files = Files(folder);
        if (files.Count == 0)
        {
            throw new FileNotFoundException($"Aucune image FOG dans {folder}.");
        }

        var target = $"{Root}/{path.Trim('/')}";
        var staging = Staging(path);
        await _administrator.RunAsync($"mkdir -p {Quote(staging)} && chmod 775 {Quote(staging)} && chown \"$OWNER\" {Quote(staging)}", "Dossier de travail", cancellationToken).ConfigureAwait(false);

        var known = await FogServerUpload.ReadAsync(shell, staging, cancellationToken).ConfigureAwait(false);
        var pending = files.Where(f => !FogServerUpload.Has(known, f.Name, f.Length, f.LastWriteTimeUtc)).ToList();
        foreach (var name in known.Keys.Except(files.Select(f => f.Name)).ToList())
        {
            await shell.DeleteAsync($"{staging}/{name}", cancellationToken).ConfigureAwait(false);
        }

        var total = Math.Max(1, pending.Sum(f => f.Length));
        long done = 0;
        foreach (var file in pending)
        {
            var before = done;
            await using var stream = file.OpenRead();
            await shell.UploadAsync(stream, $"{staging}/{file.Name}", file.LastWriteTimeUtc, sent => progress?.Invoke(100.0 * (before + sent) / total), cancellationToken).ConfigureAwait(false);
            done += file.Length;
        }

        var arrived = (await shell.ListAsync(staging, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.RelativePath, f => f.Length, StringComparer.Ordinal);
        if (files.FirstOrDefault(f => arrived.GetValueOrDefault(f.Name, -1) != f.Length) is { } broken)
        {
            throw new FogServerShellException($"{broken.Name} est arrivé incomplet sur le serveur.");
        }

        // Le compte de stockage de FOG, propriétaire de la racine, garde la main sur ses images.
        var previous = staging + ".previous";
        await _administrator.RunAsync(
            $"chmod -R u+rwX,g+rwX,o+rX {Quote(staging)} && {{ chown -R --reference={Quote(Root)} {Quote(staging)} 2>/dev/null || true; }} && rm -rf {Quote(previous)}"
            + $" && mkdir -p {Quote(target[..target.LastIndexOf('/')])} && {{ [ ! -e {Quote(target)} ] || mv {Quote(target)} {Quote(previous)}; }} && mv {Quote(staging)} {Quote(target)} && rm -rf {Quote(previous)}",
            target,
            cancellationToken).ConfigureAwait(false);
        progress?.Invoke(100);
        return done;
    }

    private string Root { get; } = "/" + (string.IsNullOrWhiteSpace(root) ? DefaultRoot : root).Trim().Trim('/');

    /// <summary>Dossier d'attente, gardé par un envoi interrompu.</summary>
    private string Staging(string path) => $"{Root}/dev/ntlike-{FogImageDefinition.SuggestPath(path)}";

    private static string Quote(string value) => FogDriverKit.ShellQuote(value);
}
