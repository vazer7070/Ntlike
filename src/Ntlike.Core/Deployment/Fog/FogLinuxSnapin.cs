using System.Text;
using Ntlike.Core.Linux.FirstBoot;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Linux.Software;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Snapin d'un logiciel de <c>linux.software</c> : le dossier autonome de <see cref="LinuxPayload"/>, qu'exécute bash. Il s'installe sur
/// toutes les familles que son fichier admet, quelle que soit l'image du preset.
/// </summary>
internal sealed class FogLinuxSnapin : FogSnapinPackage
{
    /// <summary>Programme du paquet lancé par le client FOG.</summary>
    public const string WrapperFileName = "ntlike-install.sh";

    /// <summary>Journaux du snapin sur le poste, dans un dossier au nom du paquet.</summary>
    public const string LogFolder = "/var/log/ntlike/snapins";

    /// <summary>Code rendu quand l'installation demande un redémarrage : un code de Linux ne dépasse pas 255.</summary>
    public const int RestartCode = 194;

    private readonly PlanContext _context;
    private readonly LinuxSoftwareItem _item;
    private readonly string? _entry;

    private FogLinuxSnapin(PlanContext context, LinuxSoftwareItem item, int index, string name, string packageName, string? secret, Func<string, string>? locate)
        : base(index, name, packageName, null, [])
    {
        _context = context;
        _item = item;
        SecretText = secret;
        var linux = CreateContext(context);
        var step = LinuxSoftwareModule.Step(linux, item, secret);
        Download = linux.Downloads.Items.SingleOrDefault();
        Source = Download is null && step.Inputs.Count > 0 ? locate?.Invoke(item.Source.Trim()) ?? linux.HostPath(item.Source.Trim()) : null;
        RemoteSource = step.Inputs.Count == 0 ? step.Lines[0] : null;
        _entry = Payload(null).FirstOrDefault(f => f.Source is not null)?.Path;
    }

    public override string Path => $"linux.software.items[{ScriptText.Int(Index)}]";

    public override string? Source { get; }

    public override string? SourceText => Source is null ? null : _item.Source;

    public override bool CopyFolder => _item.CopyWholeFolder;

    public override SoftwareDownload? Download { get; }

    public override string? RemoteSource { get; }

    public override string FilesPrefix => _entry is null ? "files/" : Source is not null && CopyFolder ? _entry + "/" : _entry[..(_entry.LastIndexOf('/') + 1)];

    public override string FileName => _entry![(_entry!.LastIndexOf('/') + 1)..];

    public override bool CopiesDownloadFolder => false;

    public override bool RestartsComputer => _item.RestartAfter == RestartBehavior.Always;

    public override string? SecretPurpose => DeploymentSupport.HasSecret(_item.SecretArguments) ? LinuxSoftwareModule.SecretPurpose(_item) : null;

    public override SecretValue? SecretArguments => _item.SecretArguments;

    public override string? SecretText { get; }

    protected override int TimeoutMinutes => _item.TimeoutMinutes;

    protected override string Identity => string.Join('\n', "linux", _item.Kind, _item.Source.Trim(), _item.CopyWholeFolder, _item.Sha256?.Trim(), _item.Embed);

    public override FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
    {
        Name = Name,
        Description = description,
        IsPack = true,
        RunWith = "/bin/bash",
        RunWithArgs = $"\"[FOG_SNAPIN_PATH]/{WrapperFileName}\"",
        TimeoutSeconds = TimeoutSeconds,
        StorageGroupId = storageGroupId,
        Action = RestartsComputer ? FogSnapinActions.Reboot : null,
        OperatingSystem = "linux",
        ReturnCodes = $"0=success\n{ScriptText.Int(RestartCode)}=reboot",
    };

    public override IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments) =>
    [
        new(WrapperFileName, Encoding.UTF8.GetBytes(Wrapper())),
        .. Payload(secretArguments).Where(f => f.Source is null).Select(f => new FogSnapinFile(f.Path, Encoding.UTF8.GetBytes(f.Content ?? string.Empty))),
    ];

    /// <inheritdoc cref="FogSnapinPackage.List"/>
    public static IReadOnlyList<FogSnapinPackage> List(PlanContext context, Func<string, string>? locate)
    {
        var packages = new List<FogSnapinPackage>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, index) in Candidates(context.Preset))
        {
            var name = LinuxSoftwareModule.Name(item);
            packages.Add(new FogLinuxSnapin(
                context,
                item,
                index,
                Unique(SnapinName(name), names, static (n, i) => $"{n} ({ScriptText.Int(i)})"),
                Unique(FileBaseName(name), packageNames, static (n, i) => $"{n}-{ScriptText.Int(i)}"),
                LinuxSoftwareModule.Secret(CreateContext(context), item, index),
                locate));
        }

        return packages;
    }

    /// <summary>Logiciels à proposer ; sans source, un logiciel ne peut être installé.</summary>
    internal static IEnumerable<(LinuxSoftwareItem Item, int Index)> Candidates(Preset preset) => (preset.Linux?.Software?.Items ?? [])
        .Select((item, index) => (Item: item, Index: index))
        .Where(s => s.Item is { Enabled: true } and not { Snapin: SoftwareSnapin.Never } && !string.IsNullOrWhiteSpace(s.Item.Source));

    /// <summary>Le contenu ne dépend pas de l'image : il est le même à la construction et à une publication faite plus tard.</summary>
    private static LinuxPlanContext CreateContext(PlanContext context) => new(context, new LinuxImageInfo { Kind = LinuxImageKind.Casper, Family = LinuxFamily.Unknown });

    private IReadOnlyList<LinuxFile> Payload(string? secret)
    {
        var context = CreateContext(_context);
        return LinuxPayload.Files(
            context,
            [LinuxSoftwareModule.Step(context, _item, secret)],
            new LinuxFirstBootOptions { NetworkTimeoutSeconds = context.Options.FirstBoot.NetworkTimeoutSeconds, RestartWhenDone = false });
    }

    private string Wrapper() =>
        $"""
        #!/bin/bash
        # Snapin FOG : {Name.ReplaceLineEndings(" ")}
        logs={LogFolder}/{PackageName}
        NTL_MOMENT=snapin /bin/bash "$(dirname -- "$0")/run.sh" "$logs"
        code=$?
        if [ "$code" = 0 ] && grep -q '"restartNeeded": true' "$logs/results.json"; then code={ScriptText.Int(RestartCode)}; fi
        exit "$code"

        """.ReplaceLineEndings("\n");
}
