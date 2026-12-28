using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog.Capture;

/// <summary>
/// Envoie un dossier d'image FOG (<c>d1.*</c>) sur le serveur, par SSH : les fichiers arrivent dans le dossier de travail des captures,
/// puis remplacent l'image précédente. Si le déplacement échoue, l'ancienne image est remise en place si possible.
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
        if (!IsImagePath(path))
        {
            fail(InvalidPath);
            return;
        }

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
            var used = await shell.RunAsync($"du -ck {Replaced(path)} 2>/dev/null | tail -n 1 | cut -f 1", null, cancellationToken).ConfigureAwait(false);
            if (long.TryParse(used.Output, out var replaced))
            {
                freed += replaced * 1024;
            }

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
    /// <param name="warn">Reçoit ce qui reste à faire sur le serveur, l'image étant en place.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Octets envoyés.</returns>
    /// <exception cref="FogServerShellException">Droits, place ou connexion.</exception>
    public async Task<long> PublishAsync(string folder, string path, Action<double>? progress = null, Action<string>? warn = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!IsImagePath(path))
        {
            throw new ArgumentException(InvalidPath, nameof(path));
        }

        var files = Files(folder);
        if (files.Count == 0)
        {
            throw new FileNotFoundException($"Aucune image FOG dans {folder}.");
        }

        var target = $"{Root}/{path.Trim('/')}";
        var staging = Staging(path);
        var previous = staging + ".previous";

        // Une coupure SSH a pu laisser l’ancienne image dans le dossier de secours.
        // Si les deux existent, ne jamais décider lequel peut être jeté. Une image déjà remplacée a un autre nom : elle s'efface.
        await _administrator.RunAsync(
            $$"""
            target={{Quote(target)}}
            previous={{Quote(previous)}}
            staging={{Quote(staging)}}
            if [ -e "$previous" ] || [ -L "$previous" ]; then
                if [ -e "$target" ] || [ -L "$target" ] || [ ! -d "$previous" ] || [ -L "$previous" ]; then
                    echo "Vérifiez les deux dossiers avant de relancer, $target et $previous." >&2
                    exit 1
                fi
                mv -T -- "$previous" "$target" || exit 1
            fi
            rm -rf -- {{Replaced(path)}} || true
            mkdir -p "$staging" && chmod 775 "$staging" && chown "$OWNER" "$staging"
            """,
            "Dossier de travail",
            cancellationToken).ConfigureAwait(false);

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
        // Une fois la nouvelle image en place, l'ancienne change de nom : « .previous » ne désigne qu'un remplacement inachevé.
        await _administrator.RunAsync(
            $$"""
            target={{Quote(target)}}
            previous={{Quote(previous)}}
            staging={{Quote(staging)}}
            chmod -R u+rwX,g+rwX,o+rX "$staging" || exit 1
            chown -R --reference={{Quote(Root)}} "$staging" 2>/dev/null || true
            mkdir -p {{Quote(target[..target.LastIndexOf('/')])}} || exit 1
            if [ -e "$previous" ] || [ -L "$previous" ]; then
                echo "Dossier de secours déjà présent, vérifiez $previous." >&2
                exit 1
            fi
            saved=0
            if [ -e "$target" ] || [ -L "$target" ]; then
                mv -T -- "$target" "$previous" || exit 1
                saved=1
            fi
            if ! mv -T -- "$staging" "$target"; then
                if [ "$saved" = 1 ]; then
                    if [ -e "$target" ] || [ -L "$target" ] || ! mv -T -- "$previous" "$target"; then
                        echo "Restauration impossible. Ancienne image conservée dans $previous." >&2
                    else
                        echo "Remplacement impossible. Ancienne image restaurée." >&2
                    fi
                fi
                exit 1
            fi
            if [ "$saved" = 1 ]; then
                old=$(mktemp -d "$staging.old.XXXXXX") && mv -T -- "$previous" "$old" || true
            fi
            """,
            target,
            cancellationToken).ConfigureAwait(false);
        try
        {
            await _administrator.RunAsync(
                $"rm -rf -- {Replaced(path)} || true; for f in {Replaced(path)} {Quote(previous)}; do [ ! -e \"$f\" ] || {{ echo \"$f\"; exit 1; }}; done",
                "Ancienne image à supprimer sur le serveur",
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // L'envoi a réussi : l'image doit encore être inscrite dans FOG.
            warn?.Invoke(ex.Message);
        }

        progress?.Invoke(100);
        return done;
    }

    private string Root { get; } = "/" + (string.IsNullOrWhiteSpace(root) ? DefaultRoot : root).Trim().Trim('/');

    private const string InvalidPath = "Le dossier de l’image FOG est invalide ou réservé aux transferts NTLike.";

    private static bool IsImagePath(string path) => FogImageDefinition.IsValidPath(path)
        && path.Trim('/') != "dev" && !path.Trim('/').StartsWith("dev/ntlike-", StringComparison.Ordinal);

    /// <summary>Conserve le dossier des noms simples. Deux chemins tels que site/A et site-A doivent rester distincts.</summary>
    private string Staging(string path)
    {
        var relative = path.Trim('/');
        var name = FogImageDefinition.SuggestPath(relative);
        if (name != relative || name.Length > 160)
        {
            var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)));
            name = name[..Math.Min(name.Length, 160)] + "." + suffix;
        }

        return $"{Root}/dev/ntlike-{name}";
    }

    /// <summary>Images déjà remplacées, qui restent à effacer : motif du shell.</summary>
    private string Replaced(string path) => Quote(Staging(path) + ".old.") + "*";

    private static string Quote(string value) => FogDriverKit.ShellQuote(value);
}
