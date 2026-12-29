using System.Security.Cryptography;
using Ntlike.Cli.Planning;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Mcp;

/// <summary>Contenu à remettre dans un fichier preset.</summary>
/// <param name="Bytes">Fichier exact d'avant la modification ; null : il vient de l'historique, où aucun mot de passe n'est en clair.</param>
/// <param name="Preset">Preset.</param>
/// <param name="Secrets">Secrets que l'historique n'a pas gardés tels quels.</param>
internal sealed record PreviousPreset(byte[]? Bytes, Preset Preset, IReadOnlyList<PresetSecretReference> Secrets);

/// <summary>
/// Fichiers modifiés pendant la session. Une écriture à la fois, et seulement sur le contenu qui a été lu ; ce qu'elle remplace reste en
/// mémoire, pour que l'annulation rende le fichier exact, mots de passe et réglages inconnus compris.
/// </summary>
internal sealed class PresetEdits : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Edited> _files = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>Attend son tour ; à rendre par <see cref="Leave"/>.</summary>
    public Task EnterAsync(CancellationToken cancellationToken) => _gate.WaitAsync(cancellationToken);

    public void Leave() => _gate.Release();

    /// <summary>Remplace le contenu lu.</summary>
    /// <returns>Faux si le fichier n'est plus celui qui a été lu : rien n'est écrit.</returns>
    public bool TryWrite(string file, byte[] read, Preset preset, PresetWriter writer, PresetHistory history)
    {
        if (!Same(file, read))
        {
            return false;
        }

        if (_files.GetValueOrDefault(file)?.After is { } after && after != Digest(read))
        {
            // Modifié ailleurs depuis : ce qui a été écrit avant n'est plus à annuler, l'historique prend la suite.
            _files.Remove(file);
        }

        var edited = Track(file, history);
        writer.Save(file, preset);
        edited.Before.Push(read);
        edited.After = Digest(File.ReadAllBytes(file));
        return true;
    }

    /// <summary>Contenu d'avant la dernière modification, puis les versions de l'historique, de plus en plus anciennes.</summary>
    /// <param name="file">Fichier.</param>
    /// <param name="read">Contenu actuel.</param>
    /// <param name="current">Preset de ce contenu.</param>
    /// <param name="history">Historique.</param>
    /// <exception cref="CliException">Fichier modifié depuis, ou rien à annuler.</exception>
    public PreviousPreset Previous(string file, byte[] read, Preset current, PresetHistory history)
    {
        var edited = Track(file, history);
        if (edited.After is { } after && after != Digest(read))
        {
            throw new CliException(ExitCodes.InvalidArguments, "Ce preset a changé depuis la dernière modification de l'assistant ; rien n'a été annulé.");
        }

        if (edited.Before.TryPeek(out var bytes))
        {
            return new PreviousPreset(bytes, PresetSerializer.Load(bytes, file).Preset, []);
        }

        while (edited.Older.TryPeek(out var version))
        {
            if (Read(version) is { } preset && PresetComparison.Compare(current, preset).Count > 0)
            {
                return new PreviousPreset(null, preset, TakeSecrets(current, preset));
            }

            edited.Older.Dequeue();
        }

        throw new CliException(ExitCodes.InvalidArguments, "Aucune version précédente de ce preset.");
    }

    /// <summary>Écrit ce que <see cref="Previous"/> a rendu.</summary>
    /// <returns>Faux si le fichier n'est plus celui qui a été lu : rien n'est écrit.</returns>
    public bool TryRestore(string file, byte[] read, PreviousPreset previous, PresetWriter writer)
    {
        if (!Same(file, read))
        {
            return false;
        }

        var edited = _files[file];
        if (previous.Bytes is { } bytes)
        {
            writer.Restore(file, bytes, previous.Preset);
            edited.Before.Pop();
        }
        else
        {
            writer.Save(file, previous.Preset);
            edited.Older.Dequeue();
        }

        edited.After = Digest(File.ReadAllBytes(file));
        return true;
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// L'historique remplace un mot de passe en clair par une saisie ou par un chiffrement propre à cet ordinateur : le fichier actuel, s'il
    /// l'a encore, le rend.
    /// </summary>
    /// <returns>Secrets que rien ne rend tels qu'ils étaient.</returns>
    private static List<PresetSecretReference> TakeSecrets(Preset current, Preset restored)
    {
        var known = PresetSecrets.Find(current).ToLookup(s => (Place(s.Path), s.Purpose));
        var lost = new List<PresetSecretReference>();
        foreach (var same in PresetSecrets.Find(restored).GroupBy(s => (Place(s.Path), s.Purpose)))
        {
            var now = known[same.Key].ToList();
            foreach (var secret in same.Where(s => s.Secret.Storage is SecretStorage.Prompt or SecretStorage.Protected))
            {
                // Deux comptes sans nom se ressemblent : le mot de passe de l'un n'est jamais donné à l'autre.
                if (now is [{ Secret: var actual }] && same.Count() == 1)
                {
                    if (actual.Storage == SecretStorage.Plain)
                    {
                        (secret.Secret.Storage, secret.Secret.Data, secret.Secret.Protector) = (actual.Storage, actual.Data, actual.Protector);
                        continue;
                    }

                    if (actual.Storage == secret.Secret.Storage)
                    {
                        continue;
                    }
                }

                lost.Add(secret);
            }
        }

        return lost;

        // La place dans une liste change ; le libellé, lui, nomme l'élément.
        static string Place(string path) => string.Concat(path.Where(c => !char.IsAsciiDigit(c)));
    }

    private static Preset? Read(PresetVersion version)
    {
        try
        {
            return PresetHistory.Load(version);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PresetFormatException)
        {
            return null;
        }
    }

    private Edited Track(string file, PresetHistory history)
    {
        if (!_files.TryGetValue(file, out var edited))
        {
            _files[file] = edited = new Edited(new Queue<PresetVersion>(history.List(file)));
        }

        return edited;
    }

    private static bool Same(string file, byte[] read) => File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(read);

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <param name="Older">Versions d'avant la session, de la plus récente à la plus ancienne.</param>
    private sealed record Edited(Queue<PresetVersion> Older)
    {
        public Stack<byte[]> Before { get; } = new();

        /// <summary>Empreinte du fichier tel que l'assistant l'a laissé.</summary>
        public string? After { get; set; }
    }
}
