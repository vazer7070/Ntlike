using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>AutoYaST : openSUSE Leap 15 et SLES 15.</summary>
public sealed class AutoYastWriter : LinuxAnswerWriter
{
    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Yast];

    public override string Name => "AutoYaST";

    public override string Extension => ".xml";

    public override bool IsAvailable => false;

    public override string Write(LinuxAnswers answers) => string.Empty;

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
    }
}
