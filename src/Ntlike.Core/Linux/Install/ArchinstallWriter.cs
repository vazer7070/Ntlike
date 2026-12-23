using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Configuration d'archinstall : Arch Linux.</summary>
public sealed class ArchinstallWriter : LinuxAnswerWriter
{
    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Archinstall];

    public override string Name => "archinstall";

    public override string Extension => ".json";

    public override bool IsAvailable => false;

    public override string Write(LinuxAnswers answers) => string.Empty;

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
    }
}
