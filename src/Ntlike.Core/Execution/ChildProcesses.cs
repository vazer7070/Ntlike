using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ntlike.Core.Execution;

/// <summary>
/// Sous Windows, un programme lancé et ses descendants s'arrêtent avec NTLike, même tué : un dism.exe resté seul continuerait à modifier
/// l'image que la reprise va examiner.
/// </summary>
/// <remarks>
/// Un objet « Job » par programme, dont l'unique descripteur appartient à ce processus : Windows le ferme avec lui
/// (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>). Un programme fini peut en laisser un autre en marche : <c>dism /Mount-Image</c> laisse
/// <c>wimserv.exe</c>, sans lequel l'image montée n'est plus lisible, alors que <c>ntlike image mount</c> finit bien avant le démontage.
/// </remarks>
internal sealed class ChildProcesses : IDisposable
{
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;
    private const uint LimitAffinity = 0x10;

    private nint _job;

    private ChildProcesses(nint job)
    {
        _job = job;
    }

    /// <summary>Rattache un programme jusqu'à <see cref="Dispose"/> ; sans effet hors de Windows, ou si Windows le refuse.</summary>
    /// <param name="process">Programme lancé.</param>
    /// <param name="processors">Processeurs qui lui sont laissés, ainsi qu'à ses descendants ; null : tous.</param>
    public static ChildProcesses Attach(Process process, int? processors = null)
    {
        var affinity = Affinity(process, processors);
        var job = OperatingSystem.IsWindows() ? CreateJobObjectW(0, null) : 0;
        if (job != 0 && ((affinity != 0 && Limit(job, KillOnJobClose | LimitAffinity, affinity)) || Limit(job, KillOnJobClose)))
        {
            try
            {
                AssignProcessToJobObject(job, process.Handle);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // Déjà terminé.
            }
        }

        return new ChildProcesses(job);
    }

    /// <summary>Le programme a fini de lui-même : ce qu'il laisse en marche ne dépend plus de NTLike.</summary>
    public void Release()
    {
        if (_job != 0)
        {
            Limit(_job, 0);
        }
    }

    /// <summary>Arrête tout ce qui est encore rattaché.</summary>
    public void Dispose()
    {
        if (_job != 0)
        {
            CloseHandle(_job);
            _job = 0;
        }
    }

    /// <summary>
    /// Masque des premiers processeurs que le programme peut utiliser ; 0 s'il les garde tous. Le programme le reçoit aussitôt et le transmet à ceux qu'il lance
    /// ensuite. Sous Windows, son « job » le fixe aussi, pour qu'aucun ne reprenne les autres ; seul, il laissait tous les processeurs à dism.exe.
    /// </summary>
    private static nint Affinity(Process process, int? processors)
    {
        if (processors is not > 0 || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
        {
            return 0;
        }

        try
        {
            var all = (nuint)process.ProcessorAffinity;
            nuint kept = 0;
            for (var (rest, count) = (all, processors.Value); rest != 0 && count > 0; rest &= rest - 1, count--)
            {
                kept |= rest & (~rest + 1);
            }

            if (kept == all)
            {
                return 0;
            }

            try
            {
                process.ProcessorAffinity = (nint)kept;
            }
            catch (Win32Exception) when (OperatingSystem.IsWindows())
            {
                // Refusé quand le « job » de NTLike lui-même fixe les processeurs : celui du programme les réduit encore.
            }

            return (nint)kept;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Déjà terminé, ou refusé : tous les processeurs.
            return 0;
        }
    }

    private static bool Limit(nint job, uint flags, nint affinity = 0)
    {
        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = flags, Affinity = (nuint)affinity } };
        return SetInformationJobObject(job, ExtendedLimitInformation, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>());
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateJobObjectW(nint attributes, string? name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(nint job, int informationClass, ref ExtendedLimits information, uint length);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
