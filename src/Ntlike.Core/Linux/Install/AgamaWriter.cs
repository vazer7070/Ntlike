using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Profil d'Agama : openSUSE Leap 16 et SLES 16.</summary>
public sealed class AgamaWriter : LinuxAnswerWriter
{
    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Agama];

    public override string Name => "Agama";

    public override string Extension => ".json";

    public override bool IsAvailable => false;

    public override string Write(LinuxAnswers answers) => string.Empty;

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
    }
}
