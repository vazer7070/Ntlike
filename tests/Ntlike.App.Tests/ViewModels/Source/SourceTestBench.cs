using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Source;

/// <summary>Application complète avec DISM, processus, fichiers et machine simulés, et des sources prêtes à l'emploi.</summary>
internal sealed class SourceTestBench : IDisposable
{
    public const string IsoFile = @"D:\ISO\Win11_24H2_French_x64.iso";
    public const string MediaFolder = @"D:\Support\Win11";
    public const string MediaInstallWim = MediaFolder + @"\sources\install.wim";
    public const string BrowseDirectory = @"C:\NTLike\Mount\Browse";
    public const string TemporaryDirectory = @"C:\NTLike\Temp\Browse";

    public SourceTestBench(Action<IServiceCollection>? configure = null)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IDismService>(Dism);
            services.AddSingleton<IProcessRunner>(Processes);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IHostEnvironment>(Machine);
            services.AddSingleton<IPlanInputs>(Inputs);
            services.AddSingleton<IDriveProbe>(Drives);
            services.AddSingleton<IShellService>(Shell);
            services.AddSingleton<IPresetDialogs>(PresetDialogs);
            services.AddSingleton<IToolStatusProvider>(Tools);
            configure?.Invoke(services);
        });
        Host.Messenger.Register<SourceTestBench, ImageContentsChanged>(this, static (bench, _) => bench.ContentsChangedCount++);
    }

    public TestHost Host { get; }

    public FakeDismService Dism { get; } = new();

    public FakeProcessRunner Processes { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public FakeHostEnvironment Machine { get; } = new();

    public InMemoryPlanInputs Inputs { get; } = new();

    public FakeDriveProbe Drives { get; } = new FakeDriveProbe().Add('C').Add('D').Add('E', DriveType.CDRom, "UDF", 0);

    public FakeShellService Shell { get; } = new();

    public FakePresetDialogs PresetDialogs { get; } = new();

    public FakeToolStatusProvider Tools { get; } = new();

    public ProjectSession Session => Host.Session;

    public FakeDialogService Dialogs => Host.Dialogs;

    /// <summary>Nombre de messages <see cref="ImageContentsChanged"/> reçus.</summary>
    public int ContentsChangedCount { get; private set; }

    public string LogText => Host.Get<ActivityLog>().ToText();

    public static WimImageInfo Edition(int index, string name, string? editionId, int? build = 26100, ImageArchitecture architecture = ImageArchitecture.Amd64) => new()
    {
        Index = index,
        Name = name,
        EditionId = editionId,
        Architecture = architecture,
        Version = build is null ? null : $"10.0.{build}",
        Build = build,
        ServicePackBuild = 1742,
        InstallationType = "Client",
        Languages = ["fr-FR"],
        DefaultLanguage = "fr-FR",
        SizeBytes = 17_000_000_000,
        HasDetails = true,
    };

    /// <summary>Éditions françaises usuelles : Famille (1), Entreprise (5), Professionnel (6).</summary>
    public static List<WimImageInfo> FrenchEditions() =>
    [
        Edition(1, "Windows 11 Famille", "Core"),
        Edition(5, "Windows 11 Entreprise", "Enterprise"),
        Edition(6, "Windows 11 Professionnel", "Professional"),
    ];

    /// <summary>Ajoute un support extrait : image d'installation, boot.wim et éditions connues de DISM.</summary>
    public SourceTestBench AddMedia(string root = MediaFolder, string installName = "install.wim", List<WimImageInfo>? editions = null, bool bootWim = true)
    {
        var install = Join(root, "sources", installName);
        Files.AddFile(install);
        Files.Directories.Add(root.TrimEnd('\\'));
        Inputs.AddBytes(install, new byte[1024]);
        if (bootWim)
        {
            Files.AddFile(Join(root, "sources", "boot.wim"));
        }

        Dism.Images[install] = editions ?? FrenchEditions();
        return this;
    }

    /// <summary>Ajoute un ISO qui s'attache sur le lecteur indiqué et contient un support.</summary>
    public SourceTestBench AddIso(string isoFile = IsoFile, string drive = "E", string installName = "install.wim", bool alreadyAttached = false, string assignedLetter = "")
    {
        Files.AddFile(isoFile);
        AddMedia(drive + @":\", installName);
        Processes.When(
            r => IsMount(r) && r.Arguments.Contains(isoFile, StringComparison.OrdinalIgnoreCase),
            stdout: Result(new { status = "ok", root = drive + @":\", label = "CCCOMA_X64FRE_FR-FR_DV9", alreadyAttached, assignedLetter }));
        Processes.When(r => IsDismount(r) && r.Arguments.Contains(isoFile, StringComparison.OrdinalIgnoreCase), stdout: Result(new { status = "ok" }));
        return this;
    }

    public static bool IsMount(ProcessRequest request) => request.Arguments.Contains("Mount-DiskImage -ImagePath $iso -PassThru", StringComparison.Ordinal);

    public static bool IsDismount(ProcessRequest request) => request.Arguments.Contains("$eject = ", StringComparison.Ordinal);

    /// <summary>Sortie d'un script : ligne de résultat entourée de lignes parasites.</summary>
    public static string Result(object data) =>
        "Ligne parasite\r\nNTLIKE-RESULT:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data))) + "\r\n";

    public IReadOnlyList<string> DismCalls(string prefix) => Dism.Calls.Where(c => c.StartsWith(prefix, StringComparison.Ordinal)).ToList();

    public int CountDismounts() => Processes.Requests.Count(IsDismount);

    public void Dispose()
    {
        Host.Messenger.UnregisterAll(this);
        Host.Dispose();
    }

    private static string Join(params string[] parts) => Ntlike.Core.Utilities.WinPath.Combine(parts);
}
