namespace Ntlike.Core.Downloads;

/// <summary>Débit lissé sur les dernières secondes et temps restant.</summary>
internal sealed class TransferRate(TimeProvider time)
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Minimum = TimeSpan.FromSeconds(1);

    private readonly Queue<(long Time, long Bytes)> _samples = new();
    private long _lastSample;

    /// <summary>Enregistre la quantité totale reçue à cet instant.</summary>
    public void Add(long bytes)
    {
        var now = time.GetTimestamp();
        if (_samples.Count > 0 && time.GetElapsedTime(_lastSample, now) < SampleInterval)
        {
            return;
        }

        _samples.Enqueue((now, bytes));
        _lastSample = now;
        while (_samples.Count > 2 && time.GetElapsedTime(_samples.Peek().Time, now) > Window)
        {
            _samples.Dequeue();
        }
    }

    /// <summary>Oublie le passé (reprise, nouvelle tentative).</summary>
    public void Reset() => _samples.Clear();

    /// <summary>Octets par seconde ; null avant une seconde de mesure.</summary>
    public double? BytesPerSecond(long bytes)
    {
        if (_samples.Count == 0)
        {
            return null;
        }

        var (start, from) = _samples.Peek();
        var elapsed = time.GetElapsedTime(start);
        return elapsed < Minimum ? null : Math.Max(0, bytes - from) / elapsed.TotalSeconds;
    }

    /// <summary>Temps restant ; null tant que le débit est inconnu ou nul.</summary>
    public static TimeSpan? Remaining(long bytes, long? total, double? bytesPerSecond) =>
        total is { } t && bytesPerSecond is > 0 && (t - bytes) / bytesPerSecond.Value is var seconds and < 1e7
            ? TimeSpan.FromSeconds(Math.Max(0, seconds))
            : null;
}
