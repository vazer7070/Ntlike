using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Presets;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Assistants;

public enum PresetLinkAction
{
    /// <summary>Lit le preset ouvert.</summary>
    Read,

    /// <summary>Remplace les réglages du preset ouvert ; la personne peut annuler.</summary>
    Replace,

    /// <summary>Annule la dernière modification faite par <see cref="Replace"/>.</summary>
    Undo,
}

/// <summary>Demande faite à la fenêtre de NTLike.</summary>
public sealed record PresetLinkRequest(PresetLinkAction Action)
{
    /// <summary>Nouveau preset, au format des fichiers.</summary>
    public string? Content { get; init; }

    /// <summary><see cref="PresetLinkAnswer.Version"/> lue avant la modification : elle est refusée si la personne a changé le preset depuis.</summary>
    public string? Version { get; init; }

    /// <summary>Nom de la modification dans « Annuler ».</summary>
    public string? Name { get; init; }
}

/// <summary>Réponse de la fenêtre.</summary>
public sealed record PresetLinkAnswer
{
    /// <summary>Ce qui empêche la demande, en français ; null si elle est faite.</summary>
    public string? Error { get; init; }

    /// <summary>Preset ouvert, au format des fichiers.</summary>
    public string? Content { get; init; }

    public string? Version { get; init; }

    /// <summary>Fichier du preset ; null s'il n'a jamais été enregistré.</summary>
    public string? File { get; init; }

    public bool IsModified { get; init; }

    /// <summary>Réponse qui porte ce preset.</summary>
    public static PresetLinkAnswer Of(Preset preset, string? file, bool isModified)
    {
        var content = PresetSerializer.Save(preset);
        return new() { Content = content, Version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))), File = file, IsModified = isModified };
    }
}

/// <summary>
/// Canal nommé entre la fenêtre de NTLike et <c>ntlike mcp</c>, ouvert au même utilisateur seulement (et, sous Windows, au même niveau de
/// droits). Une demande et une réponse par connexion.
/// </summary>
public static class PresetLink
{
    private const int MaxLength = 4 * PresetSerializer.MaxFileSizeBytes;

    /// <summary>Un canal par utilisateur.</summary>
    public static string DefaultName { get; } =
        "NTLike-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];

    /// <summary>Répond aux demandes jusqu'à l'annulation.</summary>
    /// <param name="answer">Traite une demande ; appelé hors du fil de l'interface, une demande à la fois.</param>
    /// <param name="name">Nom du canal.</param>
    /// <param name="cancellationToken">Fermeture de la fenêtre.</param>
    public static async Task ServeAsync(Func<PresetLinkRequest, Task<PresetLinkAnswer>> answer, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // Le même canal sert toutes les connexions : entre deux, la fenêtre ne paraît jamais fermée.
                await using var pipe = new NamedPipeServerStream(name ?? DefaultName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                while (true)
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                    await AnswerAsync(pipe, answer, cancellationToken).ConfigureAwait(false);
                    pipe.Disconnect();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // Une autre fenêtre tient le canal.
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private static async Task AnswerAsync(NamedPipeServerStream pipe, Func<PresetLinkRequest, Task<PresetLinkAnswer>> answer, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await WriteAsync(pipe, await answer(await ReadAsync<PresetLinkRequest>(pipe, limit.Token).ConfigureAwait(false)).ConfigureAwait(false), limit.Token).ConfigureAwait(false);

            // Se déconnecter perdrait ce qui n'est pas lu : le programme en face ferme quand il a tout.
            await pipe.ReadAsync(new byte[1], limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Le programme en face a disparu, se tait ou ne parle pas ce langage : au suivant.
        }
    }

    /// <summary>Envoie une demande à la fenêtre ouverte.</summary>
    /// <returns>Null si aucune fenêtre de cet utilisateur n'est ouverte.</returns>
    public static async Task<PresetLinkAnswer?> SendAsync(PresetLinkRequest request, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsOpen(name ?? DefaultName))
        {
            return null;
        }

        try
        {
            await using var pipe = new NamedPipeClientStream(".", name ?? DefaultName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await pipe.ConnectAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await WriteAsync(pipe, request, limit.Token).ConfigureAwait(false);
            return await ReadAsync<PresetLinkAnswer>(pipe, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Le canal existe ; s'y connecter pour le savoir attendrait jusqu'au délai.</summary>
    private static bool IsOpen(string name)
    {
        try
        {
            // Lister les canaux n'en ouvre aucun, contrairement à File.Exists ; ailleurs, .NET en fait un fichier du dossier temporaire.
            return OperatingSystem.IsWindows() ? Directory.EnumerateFiles(@"\\.\pipe\", name).Any() : File.Exists(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, NtlikeJson.Options);
        var data = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, body.Length);
        body.CopyTo(data, 4);
        await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var length = new byte[4];
        await stream.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32LittleEndian(length);
        if (size is < 0 or > MaxLength)
        {
            throw new IOException("Message trop long.");
        }

        var body = new byte[size];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, NtlikeJson.Options) ?? throw new JsonException();
    }
}
