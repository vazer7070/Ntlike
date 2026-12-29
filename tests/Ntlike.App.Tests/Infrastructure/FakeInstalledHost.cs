using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Ordinateur simulé : un poste, un volume avec un autre Windows et des réponses préparées.</summary>
public sealed class FakeInstalledHost : IInstalledHost
{
    public InstalledWindows Computer { get; set; } = new()
    {
        Root = @"C:\", Online = true, Computer = "PC-COMPTA-12", EditionId = "Professional", Release = "25H2", Build = 26200, Revision = 6584,
        InstallationType = "Client", Language = "fr-FR", Architecture = ImageArchitecture.Amd64,
    };

    public List<string> Calls { get; } = [];

    public List<string> Volumes { get; } = [@"E:\"];

    public InstalledComparison? Comparison { get; set; }

    /// <summary>Erreur de la prochaine opération.</summary>
    public InstalledHostException? Error { get; set; }

    public InstalledWindows ThisComputer() => Computer;

    public IReadOnlyList<string> OtherVolumes() => Volumes;

    public Task<OpenedWindows> OpenAsync(string? target, WorkspaceLayout layout, CancellationToken cancellationToken = default) => Answer("open " + target, () =>
        target is null ? new OpenedWindows(Computer, null)
            : new OpenedWindows(Computer with { Root = InstalledHost.IsDiskFile(target) ? @"F:\" : target, Online = false, Computer = "PC-EXTERNE" }, InstalledHost.IsDiskFile(target) ? target : null));

    public Task CloseAsync(string disk, WorkspaceLayout layout) => Answer("close " + disk, () => true);

    public Task<InstalledComparison> CompareAsync(Preset preset, InstalledRequest options, WorkspaceLayout layout, IPlanInputs? inputs = null, CancellationToken cancellationToken = default) =>
        Answer("compare" + (options.Users ? " users" : string.Empty), () => Comparison ?? new InstalledComparison { Kind = "ntlike-installed", Preset = preset.Name, Computer = new ComparedComputer { Name = options.Windows.Computer } });

    private Task<T> Answer<T>(string call, Func<T> result)
    {
        Calls.Add(call);
        if (Error is { } error)
        {
            Error = null;
            return Task.FromException<T>(error);
        }

        return Task.FromResult(result());
    }
}
