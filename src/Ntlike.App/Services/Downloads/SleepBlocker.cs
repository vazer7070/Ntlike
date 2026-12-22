using System.Runtime.InteropServices;

namespace Ntlike.App.Services.Downloads;

/// <summary>Empêche la mise en veille du poste pendant un téléchargement.</summary>
public interface ISleepBlocker
{
    /// <summary>Retarde la veille jusqu'à la libération du résultat ; l'écran peut s'éteindre.</summary>
    IDisposable Begin();
}

/// <summary>Signale régulièrement à Windows que le poste est utilisé ; sans effet ailleurs.</summary>
public sealed class SleepBlocker : ISleepBlocker
{
    private const uint SystemRequired = 0x00000001;

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    public IDisposable Begin() => new Timer(static _ => KeepAwake(), null, TimeSpan.Zero, Interval);

    private static void KeepAwake()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = SetThreadExecutionState(SystemRequired);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetThreadExecutionState(uint flags);
}
