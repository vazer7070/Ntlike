using System.Formats.Tar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>
/// Session sur une autre machine : avant une étape, ses fichiers y sont envoyés ; après elle, ses résultats en reviennent. Un gros fichier
/// n'est envoyé qu'une fois, l'envoi interrompu reprend, et un fichier déjà présent au même chemin sert où il est.
/// </summary>
internal sealed class SshLinuxSession(LinuxShellHost host, LinuxShellSession shell) : ILinuxSession
{
    /// <summary>En dessous, le fichier part à chaque construction et disparaît avec la session.</summary>
    private const long KeepSize = 16 * 1024 * 1024;

    /// <summary>Marque des réponses ; ce que le compte affiche à la connexion est ignoré.</summary>
    private const string Mark = "##ntlike:file ";

    private const int BufferSize = 128 * 1024;

    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);

    public async Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(output);
        var results = new List<(string Local, string Remote)>();
        var known = _paths.Count;
        var changed = false;
        var wanted = script.HostPaths.Select(p => (p.Value, LinuxScript.IsOutput(p.Key))).Concat(script.Inputs.Select(i => (i.HostPath, false)));
        foreach (var (path, isOutput) in wanted.Distinct())
        {
            if (isOutput || (!_paths.ContainsKey(path) && !File.Exists(Local(path)) && !Directory.Exists(Local(path)) && !await ExistsAsync(path, cancellationToken).ConfigureAwait(false)))
            {
                var remote = $"{shell.Directory}/results/{results.Count + known}-{script.Name}/{FileName(path)}";
                await RunAsync($"mkdir -p -- \"$(dirname -- {LinuxShell.Quote(remote)})\"", "Dossier des résultats impossible à créer", cancellationToken).ConfigureAwait(false);
                results.Add((path, remote));
                _paths[path] = remote;
                changed = true;
            }
            else if (!_paths.ContainsKey(path) && await SendAsync(Local(path), output, cancellationToken).ConfigureAwait(false) is { } sent)
            {
                _paths[path] = sent;
                changed = true;
            }
        }

        if (changed)
        {
            await shell.SetPathsAsync(_paths, cancellationToken).ConfigureAwait(false);
        }

        var code = await shell.RunAsync(script, output, cancellationToken).ConfigureAwait(false);
        if (code == 0)
        {
            foreach (var (local, remote) in results)
            {
                await FetchAsync(remote, Local(local), output, cancellationToken).ConfigureAwait(false);
            }
        }

        return code;
    }

    /// <summary>Chemin tel que ce système l'ouvre : le moteur écrit <c>\home\x</c> même sous Linux.</summary>
    private static string Local(string path) => OperatingSystem.IsWindows() ? path : path.Replace('\\', '/');

    public ValueTask DisposeAsync() => shell.DisposeAsync();

    private static string FileName(string path) => path.TrimEnd('/', '\\').Split('/', '\\')[^1] is { Length: > 0 } name && name is not ("." or "..") ? name : "sortie";

    private async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
        path is ['/' or '\\', not ('/' or '\\'), ..] && (await host.ExecuteAsync($"[ -e {LinuxShell.Quote(path.Replace('\\', '/'))} ]", cancellationToken).ConfigureAwait(false)).ExitCode == 0;

    private async Task RunAsync(string script, string failure, CancellationToken cancellationToken)
    {
        var result = await host.ExecuteAsync(script, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new LinuxHostException($"{failure} : {result.AllText}");
        }
    }

    /// <summary>Envoie un fichier ou un dossier ; rend son chemin là-bas, ou null s'il y est déjà au même endroit.</summary>
    private async Task<string?> SendAsync(string path, Action<string> output, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            var file = new FileInfo(path);
            await using var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await SendAsync(path, content, file.LastWriteTimeUtc, output, cancellationToken).ConfigureAwait(false);
        }

        // Un dossier part en une archive, dépliée là-bas.
        var temporary = Path.GetTempFileName();
        try
        {
            await using var archive = new FileStream(temporary, FileMode.Create, FileAccess.ReadWrite, FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await TarFile.CreateFromDirectoryAsync(path, archive, includeBaseDirectory: false, cancellationToken).ConfigureAwait(false);
            archive.Position = 0;
            var sent = await SendAsync(path + ".tar", archive, DateTime.UtcNow, output, cancellationToken).ConfigureAwait(false)
                ?? throw new LinuxHostException($"Dossier impossible à envoyer : {path}");
            var folder = $"{Path.GetDirectoryName(sent)!.Replace('\\', '/')}/{FileName(path)}";
            await RunAsync(
                $"mkdir -p -- {LinuxShell.Quote(folder)} && tar -xf {LinuxShell.Quote(sent)} -C {LinuxShell.Quote(folder)} && rm -f -- {LinuxShell.Quote(sent)}",
                $"Dossier impossible à envoyer : {path}", cancellationToken).ConfigureAwait(false);
            return folder;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private async Task<string?> SendAsync(string path, FileStream content, DateTime modified, Action<string> output, CancellationToken cancellationToken)
    {
        var name = FileName(path);
        var size = content.Length;
        var date = new DateTimeOffset(modified).ToUnixTimeSeconds();
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{name}|{size}|{date}")))[..24];
        var keep = size >= KeepSize && !name.EndsWith(".tar", StringComparison.Ordinal);
        var target = $"{(keep ? host.WorkDirectory + "/cache/sent" : shell.Directory + "/sent")}/{key}/{name}";
        var script = $$"""
            size={{size}} when={{date}} file={{LinuxShell.Quote(target)}} here={{LinuxShell.Quote(path)}}
            if [ -f "$here" ] && read -r s w < <(stat -L -c '%s %Y' -- "$here") && [ "$s" = "$size" ] && [ $((w - when)) -ge -2 ] && [ $((w - when)) -le 2 ]; then echo '{{Mark}}here'; exit 0; fi
            if [ -f "$file" ]; then touch -a -- "$file"; echo '{{Mark}}have'; exit 0; fi
            mkdir -p -- "$(dirname -- "$file")" || exit 1
            part=$(stat -c %s -- "$file.part" 2>/dev/null || echo 0)
            if [ "$part" -gt "$size" ]; then rm -f -- "$file.part"; part=0; fi
            free=$(df --output=avail -B1 -- "$(dirname -- "$file")" | tail -n 1)
            if [ "$free" -lt $((size - part)) ]; then echo "Place insuffisante : il manque $(((size - part - free) / 1048576 + 1)) Mo." >&2; exit 1; fi
            echo "{{Mark}}part $part"
            head -c $((size - part)) >>"$file.part" || exit 1
            if [ "$(stat -c %s -- "$file.part")" != "$size" ]; then echo 'Envoi interrompu.' >&2; exit 1; fi
            touch -d "@$when" -- "$file.part" && mv -f -- "$file.part" "$file" && echo '{{Mark}}done'
            """;
        var failure = $"Envoi impossible vers {host.Name} : {name}";
        await using var transport = await host.StreamAsync(script.ReplaceLineEndings("\n"), cancellationToken).ConfigureAwait(false);
        var answer = await AnswerAsync(transport, failure, cancellationToken).ConfigureAwait(false);
        switch (answer)
        {
            case "here":
                return null;
            case "have":
                return target;
        }

        var position = long.Parse(answer["part ".Length..], CultureInfo.InvariantCulture);
        content.Position = position;
        if (size >= KeepSize)
        {
            output($"Envoi de {name} vers {host.Name}");
        }

        try
        {
            // Le script compte les octets : il n'attend pas la fin de l'entrée.
            if (await CopyAsync(content, transport.Input, position, size, size >= KeepSize ? output : null, cancellationToken).ConfigureAwait(false) < size)
            {
                throw new LinuxHostException($"{failure} (fichier raccourci pendant l'envoi)");
            }

            await transport.Input.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or Renci.SshNet.Common.SshException)
        {
            // La raison vient du script, qui s'est arrêté.
        }

        return await AnswerAsync(transport, failure, cancellationToken).ConfigureAwait(false) == "done" ? target : throw new LinuxHostException(failure);
    }

    /// <summary>Rapporte un fichier ou un dossier ; il n'apparaît sous son nom que complet.</summary>
    private async Task FetchAsync(string remote, string local, Action<string> output, CancellationToken cancellationToken)
    {
        var name = FileName(local);
        var failure = $"Résultat impossible à rapporter : {name}";
        var script = $$"""
            file={{LinuxShell.Quote(remote)}}
            if [ -d "$file" ]; then echo '{{Mark}}directory'; exec tar -C "$file" -cf - .
            elif [ -f "$file" ]; then echo "{{Mark}}file $(stat -c %s -- "$file")"; exec cat -- "$file"
            else echo '{{Mark}}none'; fi
            """;
        await using var transport = await host.StreamAsync(script.ReplaceLineEndings("\n"), cancellationToken).ConfigureAwait(false);
        var answer = await AnswerAsync(transport, failure, cancellationToken).ConfigureAwait(false);
        if (answer == "none")
        {
            return;
        }

        if (answer == "directory")
        {
            Directory.CreateDirectory(local);
            await TarFile.ExtractToDirectoryAsync(transport.Output, local, overwriteFiles: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        var size = long.Parse(answer["file ".Length..], CultureInfo.InvariantCulture);
        if (Path.GetDirectoryName(Path.GetFullPath(local)) is { } directory)
        {
            Directory.CreateDirectory(directory);
        }

        if (size >= KeepSize)
        {
            output($"Réception de {name}");
        }

        var temporary = local + ".partiel";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                if (await CopyAsync(transport.Output, file, 0, size, size >= KeepSize ? output : null, cancellationToken).ConfigureAwait(false) != size)
                {
                    throw new LinuxHostException(failure);
                }
            }

            FileTree.Replace(temporary, local);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<long> CopyAsync(Stream source, Stream target, long position, long size, Action<string>? output, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var shown = -1L;
        while (position < size)
        {
            var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, size - position)), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            position += read;
            var percent = position * 100 / size;
            if (output is not null && percent != shown)
            {
                shown = percent;
                output("##ntlike progress " + percent.ToString(CultureInfo.InvariantCulture));
            }
        }

        return position;
    }

    private static async Task<string> AnswerAsync(ILinuxTransport transport, string failure, CancellationToken cancellationToken)
    {
        // Octet par octet : le contenu du fichier peut suivre la réponse.
        var line = new List<byte>();
        var one = new byte[1];
        while (await transport.Output.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 1)
        {
            if (one[0] != (byte)'\n')
            {
                line.Add(one[0]);
                continue;
            }

            var text = Encoding.UTF8.GetString(line.ToArray());
            if (text.StartsWith(Mark, StringComparison.Ordinal))
            {
                return text[Mark.Length..].Trim();
            }

            line.Clear();
        }

        await transport.Exit.WaitAsync(cancellationToken).ConfigureAwait(false);
        throw new LinuxHostException($"{failure}. {transport.Errors.Trim()}".TrimEnd());
    }
}
