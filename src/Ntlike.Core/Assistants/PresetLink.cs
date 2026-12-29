using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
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

/// <summary>Fenêtre de NTLike ouverte par cet utilisateur.</summary>
/// <param name="Pipe">Son canal, à donner à <see cref="PresetLink.SendAsync"/>.</param>
/// <param name="Answer">Sa réponse ; null si elle refuse la connexion (lancée en administrateur, et pas ce programme) ou se tait.</param>
public sealed record PresetLinkWindow(string Pipe, PresetLinkAnswer? Answer);

/// <summary>
/// Canal nommé entre une fenêtre de NTLike et <c>ntlike mcp</c>, ouvert au même utilisateur seulement (et, sous Windows, au même niveau de
/// droits). Une demande et une réponse par connexion.
/// </summary>
public static class PresetLink
{
    private const int MaxLength = 4 * PresetSerializer.MaxFileSizeBytes;

    private static int _served;

    /// <summary>Début du nom des canaux d'un utilisateur ; chaque fenêtre y ajoute le sien.</summary>
    public static string DefaultName { get; } =
        "NTLike-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];

    /// <summary>Répond aux demandes jusqu'à l'annulation.</summary>
    /// <param name="answer">Traite une demande ; appelé hors du fil de l'interface, une demande à la fois.</param>
    /// <param name="name">Début du nom du canal ; null : <see cref="DefaultName"/>.</param>
    /// <param name="cancellationToken">Fermeture de la fenêtre.</param>
    public static async Task ServeAsync(Func<PresetLinkRequest, Task<PresetLinkAnswer>> answer, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var own = $"{name ?? DefaultName}-{Environment.ProcessId}-{Interlocked.Increment(ref _served)}";
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // Le même canal sert toutes les connexions : entre deux, la fenêtre ne paraît jamais fermée.
                await using var pipe = new NamedPipeServerStream(own, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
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
                // Canal rompu : un nouveau dans un instant.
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

    /// <summary>Pose une demande à toutes les fenêtres ouvertes de cet utilisateur.</summary>
    /// <param name="request">Demande.</param>
    /// <param name="name">Début du nom des canaux ; null : <see cref="DefaultName"/>.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<IReadOnlyList<PresetLinkWindow>> SendToAllAsync(PresetLinkRequest request, string? name = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var windows = await Task.WhenAll(Find(name ?? DefaultName).Select(async pipe => new PresetLinkWindow(pipe, await SendAsync(request, pipe, cancellationToken).ConfigureAwait(false)))).ConfigureAwait(false);

        // Une fenêtre fermée entre-temps n'est pas une fenêtre qui refuse.
        var open = windows.All(w => w.Answer is not null) ? [] : Find(name ?? DefaultName);
        return [.. windows.Where(w => w.Answer is not null || open.Contains(w.Pipe))];
    }

    /// <summary>Envoie une demande à une fenêtre.</summary>
    /// <param name="request">Demande.</param>
    /// <param name="pipe"><see cref="PresetLinkWindow.Pipe"/>.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Null si elle est fermée, refuse la connexion ou se tait.</returns>
    public static async Task<PresetLinkAnswer?> SendAsync(PresetLinkRequest request, string pipe, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrEmpty(pipe);
        try
        {
            await using var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await stream.ConnectAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            await WriteAsync(stream, request, limit.Token).ConfigureAwait(false);
            return await ReadAsync<PresetLinkAnswer>(stream, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Canaux ouverts. Les lister n'en ouvre aucun, et montre aussi ceux qui refuseraient la connexion.</summary>
    private static List<string> Find(string name)
    {
        // Ailleurs que sous Windows, .NET en fait un fichier du dossier temporaire, qui reste si le programme est tué.
        const string unixPrefix = "CoreFxPipe_";
        try
        {
            return OperatingSystem.IsWindows()
                ? [.. Directory.EnumerateFiles(@"\\.\pipe\", name + "-*").Select(p => Path.GetFileName(p))]
                : [.. Directory.EnumerateFiles(Path.GetTempPath(), $"{unixPrefix}{name}-*").Select(p => Path.GetFileName(p)[unixPrefix.Length..]).Where(p => IsRunning(p[(name.Length + 1)..].Split('-')[0]))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsRunning(string id)
    {
        try
        {
            using var process = Process.GetProcessById(int.Parse(id, CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            return false;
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
