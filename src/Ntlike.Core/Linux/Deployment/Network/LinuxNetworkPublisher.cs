using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Deployment.Network;

/// <summary>
/// Envoie un dossier à servir, par SSH. La version en place reste servie jusqu'à la fin, et ses fichiers inchangés ne repartent pas.
/// </summary>
/// <param name="shell">Accès au serveur.</param>
/// <param name="sudoPassword">Mot de passe de <c>sudo</c> ; null = sans mot de passe.</param>
public sealed class LinuxNetworkPublisher(IFogServerShell shell, string? sudoPassword = null)
{
    private readonly FogServerAdministrator _administrator = new(shell, sudoPassword);

    /// <summary>Racine web du serveur : celle de l'installation de FOG, sinon la première qui existe.</summary>
    /// <exception cref="FogServerShellException">Aucune racine trouvée.</exception>
    public async Task<string> WebRootAsync(CancellationToken cancellationToken = default)
    {
        const string command =
            "for f in /opt/fog/.fogsettings; do for k in WEB_docroot docroot; do d=$(sed -n \"s/^$k=[\\\"']*\\([^\\\"']*\\).*/\\1/p\" \"$f\" 2>/dev/null | tail -n 1); [ -z \"$d\" ] || [ ! -d \"$d\" ] || { echo \"$d\"; exit 0; }; done; done; "
            + "for d in /var/www/html /srv/http /srv/www/htdocs /usr/share/nginx/html /var/www; do [ ! -d \"$d\" ] || { echo \"$d\"; exit 0; }; done; exit 1";
        string output;
        try
        {
            output = await _administrator.RunAsync(command, "Racine web", cancellationToken).ConfigureAwait(false);
        }
        catch (FogServerShellException)
        {
            output = string.Empty;
        }

        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith('/'))?.TrimEnd('/')
            ?? throw new FogServerShellException("Racine web du serveur introuvable : indiquez deployment.pxe.linux.serverFolder.");
    }

    /// <summary>Contrôle les droits et la place pour ce que <see cref="PublishAsync"/> enverrait.</summary>
    /// <param name="target">Dossier du serveur.</param>
    /// <param name="folder">Fichiers à envoyer ; vide s'ils ne sont pas encore connus.</param>
    /// <param name="isRebuilt">Vrai si l'image sera refaite avant l'envoi : rien de ce qui est en place ne servira.</param>
    /// <param name="fail">Reçoit chaque problème.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public async Task CheckAsync(string target, LinuxNetworkFolder folder, bool isRebuilt, Action<string> fail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(fail);
        target = Clean(target);
        if (!await _administrator.IsAllowedAsync(cancellationToken).ConfigureAwait(false))
        {
            fail($"{target} : sudo est refusé au compte SSH.");
            return;
        }

        var output = await _administrator.RunAsync(
            $"d={Quote(target)}; while [ ! -d \"$d\" ]; do d=$(dirname \"$d\"); done; df -Pk \"$d\" | awk 'NR==2 {{print $4}}'", target, cancellationToken).ConfigureAwait(false);
        if (!long.TryParse(output.Trim(), out var free) || free * 1024 >= folder.Length)
        {
            return;
        }

        // Un envoi interrompu garde son dossier d'attente ; sinon, l'envoi part de la version en place, par des liens.
        var present = await FogServerUpload.ReadAsync(shell, target, cancellationToken).ConfigureAwait(false);
        var waiting = await FogServerUpload.ReadAsync(shell, Staging(target), cancellationToken).ConfigureAwait(false);
        var known = waiting.Count > 0 ? waiting : present;
        var bytes = folder.Files.Where(f => isRebuilt || !FogServerUpload.Has(known, f.Path, f.Length, f.ModifiedUtc)).Sum(f => f.Length);
        var wanted = folder.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var freed = waiting.Values.Where(w => !wanted.Contains(w.RelativePath) && !FogServerUpload.Has(present, w.RelativePath, w.Length, w.ModifiedUtc)).Sum(w => w.Length);
        if ((free * 1024) + freed < bytes)
        {
            fail($"Espace libre sous {target} : {FrenchFormat.Size(free * 1024.0)}, {FrenchFormat.Size(bytes)} à envoyer.");
        }
    }

    /// <summary>Envoie le dossier et le met en place.</summary>
    /// <returns>Octets envoyés.</returns>
    /// <exception cref="FogServerShellException">Droits, place ou connexion.</exception>
    public async Task<long> PublishAsync(LinuxNetworkFolder folder, string target, Action<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        target = Clean(target);
        var staging = Staging(target);

        // Copie par liens de la version en place : un envoi interrompu, puis repris, garde ce qui est arrivé.
        await _administrator.RunAsync(
            $"mkdir -p {Quote(target[..Math.Max(1, target.LastIndexOf('/'))])} && {{ [ -d {Quote(staging)} ] || {{ [ -d {Quote(target)} ] && cp -al {Quote(target)} {Quote(staging)}; }} || mkdir -p {Quote(staging)}; }}"
            + $" && find {Quote(staging)} -type l -delete && find {Quote(staging)} -type d -exec chown \"$OWNER\" {{}} + && find {Quote(staging)} -type d -exec chmod u+rwx {{}} +",
            target,
            cancellationToken).ConfigureAwait(false);

        var known = await FogServerUpload.ReadAsync(shell, staging, cancellationToken).ConfigureAwait(false);
        var pending = folder.Files.Where(f => !FogServerUpload.Has(known, f.Path, f.Length, f.ModifiedUtc)).ToList();
        var wanted = folder.Files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var path in known.Keys.Where(k => !wanted.Contains(k)))
        {
            await shell.DeleteAsync($"{staging}/{path}", cancellationToken).ConfigureAwait(false);
        }

        foreach (var directory in pending.Where(f => f.Path.Contains('/')).Select(f => f.Path[..f.Path.LastIndexOf('/')]).Distinct(StringComparer.Ordinal))
        {
            await shell.CreateDirectoryAsync($"{staging}/{directory}", cancellationToken).ConfigureAwait(false);
        }

        var total = Math.Max(1, pending.Sum(f => f.Length));
        long done = 0;
        foreach (var file in pending)
        {
            var before = done;
            await using var stream = file.Open();
            await shell.UploadAsync(stream, $"{staging}/{file.Path}", file.ModifiedUtc, sent => progress?.Invoke(100.0 * (before + sent) / total), cancellationToken).ConfigureAwait(false);
            done += file.Length;
        }

        // Le serveur web et NFS lisent sous leur propre compte.
        var previous = target + ".ntlike-old";
        var links = string.Concat(folder.Links.Select(l => $"mkdir -p {Quote(Parent($"{staging}/{l.Path}"))} && ln -sfn {Quote(l.Target)} {Quote($"{staging}/{l.Path}")} && "));
        await _administrator.RunAsync(
            $"{links}find {Quote(staging)} -depth -type d -empty -delete; chmod -R u+rwX,go+rX {Quote(staging)} && {{ chown -R 0:0 {Quote(staging)} 2>/dev/null || true; }} && rm -rf {Quote(previous)}"
            + $" && {{ [ ! -e {Quote(target)} ] || mv {Quote(target)} {Quote(previous)}; }} && mv {Quote(staging)} {Quote(target)} && rm -rf {Quote(previous)}"
            + $" && {{ command -v restorecon >/dev/null && restorecon -R {Quote(target)} 2>/dev/null || true; }}",
            target,
            cancellationToken).ConfigureAwait(false);
        progress?.Invoke(100);
        return done;
    }

    private static string Clean(string target) => "/" + target.Trim().Trim('/');

    /// <summary>Dossier d'attente, gardé par un envoi interrompu.</summary>
    private static string Staging(string target) => target + ".ntlike-new";

    private static string Parent(string path) => path[..path.LastIndexOf('/')];

    private static string Quote(string value) => FogDriverKit.ShellQuote(value);
}
