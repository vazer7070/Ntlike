using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Contextes de planification prêts à l'emploi pour tester un planner isolément.</summary>
public static class TestContexts
{
    public const string Workspace = @"C:\NTLike";

    public static readonly DateTimeOffset FixedTime = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Demande type : ISO Windows 11 x64, espace de travail C:\NTLike, horodatage fixe.</summary>
    public static BuildRequest IsoRequest(params int[] indexes) => new()
    {
        SourcePath = @"D:\ISO\Win11_25H2_French_x64.iso",
        SourceKind = SourceKind.Iso,
        WorkspaceRoot = Workspace,
        Indexes = indexes.ToList(),
        Timestamp = FixedTime,
    };

    /// <summary>Demande type : fichier WIM seul (pas de support).</summary>
    public static BuildRequest WimRequest(string path = @"D:\Images\install.wim", params int[] indexes) => new()
    {
        SourcePath = path,
        SourceKind = SourceKind.Wim,
        WorkspaceRoot = Workspace,
        Indexes = indexes.ToList(),
        Timestamp = FixedTime,
    };

    /// <summary>Informations d'édition plausibles (Windows 11 Pro 25H2 x64).</summary>
    public static WimImageInfo Windows11Pro(int index = 6, int build = 26200) => new()
    {
        Index = index,
        Name = "Windows 11 Pro",
        Description = "Windows 11 Pro",
        Architecture = ImageArchitecture.Amd64,
        Version = $"10.0.{build}",
        Build = build,
        EditionId = "Professional",
        InstallationType = "Client",
        ProductType = "WinNT",
        Languages = ["fr-FR"],
        DefaultLanguage = "fr-FR",
    };

    /// <summary>
    /// Contexte avec une cible courante (par défaut install.wim #<paramref name="index"/> montée sous C:\NTLike\Mount\Install).
    /// <paramref name="kind"/> null : aucune cible (étapes globales). <paramref name="info"/> renseigne
    /// <see cref="ImageTarget.Info"/>, et donne à la cible son nom, son architecture et sa build quand ils sont connus
    /// (à la place de <paramref name="architecture"/> et <paramref name="build"/>).
    /// </summary>
    public static PlanContext Create(
        Preset? preset = null,
        BuildRequest? request = null,
        ImageTargetKind? kind = ImageTargetKind.Install,
        int index = 1,
        ImageArchitecture architecture = ImageArchitecture.Amd64,
        int? build = 26200,
        ISecretResolver? secrets = null,
        IToolLocator? tools = null,
        IPlanInputs? inputs = null,
        WimImageInfo? info = null)
    {
        request ??= IsoRequest(index);
        var context = new PlanContext(
            preset ?? new Preset { Name = "Test" },
            request,
            new WorkspaceLayout(request.WorkspaceRoot),
            secrets ?? SecretResolver.Basic,
            tools ?? DefaultToolLocator.Instance,
            inputs);

        if (kind is { } k)
        {
            var imageFile = k switch
            {
                ImageTargetKind.Install => context.InstallImagePath,
                ImageTargetKind.WinRE => @"C:\NTLike\Mount\Install\Windows\System32\Recovery\Winre.wim",
                ImageTargetKind.Kit => @"C:\NTLike\Output\Kit\boot.wim",
                _ => context.Layout.BootWim,
            };
            context.BeginEdition(new ImageTarget
            {
                Kind = k,
                ImageFile = imageFile,
                Index = k == ImageTargetKind.BootSetup ? 2 : index,
                MountDirectory = context.Layout.MountDirectoryFor(k),
                Architecture = info is { Architecture: not ImageArchitecture.Unknown } ? info.Architecture : architecture,
                Build = info?.Build ?? build,
                Name = info is { Name.Length: > 0 } ? info.Name : k == ImageTargetKind.Install ? "Windows 11 Pro" : null,
                Info = info,
            });
        }

        return context;
    }
}
