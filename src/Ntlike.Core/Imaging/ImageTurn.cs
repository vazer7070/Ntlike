using System.Collections.Concurrent;

namespace Ntlike.Core.Imaging;

/// <summary>
/// Tour de rôle sur une image montée. DISM charge ses ruches pendant qu'il la lit : elles ne peuvent pas être ouvertes en même temps, et l'image ne
/// peut pas être démontée. DISM et la lecture du registre de l'image par NTLike passent donc l'un après l'autre.
/// </summary>
internal static class ImageTurn
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Turns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Attend son tour ; disposer le résultat le rend.</summary>
    /// <param name="mountDirectory">Dossier de montage.</param>
    /// <param name="cancellationToken">Arrête l'attente.</param>
    public static async Task<IDisposable> TakeAsync(string mountDirectory, CancellationToken cancellationToken)
    {
        var turn = Of(mountDirectory);
        await turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Held(turn);
    }

    /// <inheritdoc cref="TakeAsync"/>
    public static IDisposable Take(string mountDirectory, CancellationToken cancellationToken)
    {
        var turn = Of(mountDirectory);
        turn.Wait(cancellationToken);
        return new Held(turn);
    }

    private static SemaphoreSlim Of(string mountDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mountDirectory);
        return Turns.GetOrAdd(mountDirectory.Replace('/', '\\').TrimEnd('\\'), _ => new SemaphoreSlim(1, 1));
    }

    private sealed class Held(SemaphoreSlim turn) : IDisposable
    {
        private SemaphoreSlim? _turn = turn;

        public void Dispose() => Interlocked.Exchange(ref _turn, null)?.Release();
    }
}
