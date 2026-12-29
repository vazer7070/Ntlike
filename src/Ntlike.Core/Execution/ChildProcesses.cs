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

    private nint _job;

    private ChildProcesses(nint job)
    {
        _job = job;
    }

    /// <summary>Rattache un programme jusqu'à <see cref="Dispose"/> ; sans effet hors de Windows, ou si Windows le refuse.</summary>
    public static ChildProcesses Attach(Process process)
    {
        var job = OperatingSystem.IsWindows() ? CreateJobObjectW(0, null) : 0;
        if (job != 0 && Limit(job, KillOnJobClose))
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

    private static bool Limit(nint job, uint flags)
    {
        var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = flags } };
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
