using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Kickstart : Fedora, RHEL et dérivées.</summary>
public sealed class KickstartWriter : LinuxAnswerWriter
{
    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Anaconda];

    public override string Name => "kickstart";

    public override string Extension => ".cfg";

    public override bool IsAvailable => false;

    public override string Write(LinuxAnswers answers) => string.Empty;

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
    }
}
