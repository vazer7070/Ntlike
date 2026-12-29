using System.Text;
using Ntlike.Core.Deployment;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Security;

namespace Ntlike.Core.Installed;

/// <summary>
/// Snapins d'un ordinateur déjà installé : la tâche qui refait les retraits, son arrêt, la mise à niveau sur place, les étapes Secure Boot. Le paquet porte les scripts ; l'image de
/// l'ordinateur peut venir d'ailleurs. Un tel snapin se lance sur les ordinateurs choisis, jamais à chaque déploiement.
/// </summary>
internal sealed class FogInstalledSnapin : FogSnapinPackage
{
    private const string KeepPrefix = "NTLike - Retraits refaits";

    private const string StopPrefix = "NTLike - Retraits refaits, arrêt";

    private const string UpgradePrefix = "NTLike - Mise à niveau";

    private readonly IReadOnlyList<string> _commands;
    private readonly IReadOnlyList<(string Name, Lazy<string> Script)> _files;
    private readonly int _timeout;
    private readonly string _path;
    private readonly string? _edition;

    private FogInstalledSnapin(int index, string prefix, string packagePrefix, Preset preset, string path, IReadOnlyList<(string Name, Lazy<string> Script)> files, IReadOnlyList<string> commands, int timeout, string? edition = null)
        : base(index, SnapinName(string.IsNullOrWhiteSpace(preset.Name) ? prefix : $"{prefix} - {preset.Name.Trim()}"), FileBaseName(packagePrefix + preset.Name), source: null, issues: [])
    {
        _path = path;
        _files = files;
        _commands = commands;
        _timeout = timeout;
        _edition = edition;
    }

    public override string Path => _path;

    public override string? SourceText => null;

    public override bool CopyFolder => false;

    public override SoftwareDownload? Download => null;

    public override string? RemoteSource => null;

    public override string FilesPrefix => "files/";

    public override string FileName => string.Empty;

    public override bool CopiesDownloadFolder => false;

    public override bool RestartsComputer => false;

    public override bool RunsOnDeployment => false;

    public override string? SecretPurpose => null;

    public override SecretValue? SecretArguments => null;

    public override string? SecretText => null;

    protected override int TimeoutMinutes => 0;

    protected override string Identity => PackageName;

    /// <summary>Snapins demandés par le preset ; vide sans intégration FOG.</summary>
    public static IReadOnlyList<FogSnapinPackage> For(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset is not { System: PresetSystem.Windows, Deployment.Fog.Enabled: true })
        {
            return [];
        }

        // Après les logiciels et le rapport.
        var index = preset.PostSetup.Software.Count + 1;
        var script = (InstalledScript.FileName, new Lazy<string>(() => InstalledScript.Generate(preset)));
        var snapins = new List<FogSnapinPackage>();
        if (InstalledScript.RemovesAgain(preset))
        {
            snapins.Add(new FogInstalledSnapin(index++, KeepPrefix, "NTLike-Retraits-", preset, "components.removeAgain", [script], ["-Action Register", "-Action Again"], 7200));
            snapins.Add(new FogInstalledSnapin(index++, StopPrefix, "NTLike-Retraits-arret-", preset, "components.removeAgain", [script], ["-Action Unregister"], 900));
        }

        if (InstalledUpgrade.IsRequested(preset))
        {
            var options = preset.Deployment.Upgrade;
            var upgrade = (InstalledUpgrade.FileName, new Lazy<string>(() => InstalledUpgrade.Script(options)));
            snapins.Add(new FogInstalledSnapin(
                index++,
                UpgradePrefix,
                "NTLike-Mise-a-niveau-",
                preset,
                "deployment.upgrade",
                options.ApplyPreset ? [upgrade, script] : [upgrade],
                ["-Action Upgrade" + (options.ApplyPreset ? " -Apply " + InstalledScript.FileName : string.Empty)],
                4 * 3600,
                options.ApplyPreset ? InstalledEdition.DescribeChange(preset) : null));
        }

        var steps = SecureBootPreparation.Steps(preset);
        if (steps.Count > 0)
        {
            var secureBoot = (SecureBootPreparation.FileName, new Lazy<string>(SecureBootPreparation.Script));
            foreach (var step in steps.Append(SecureBootStep.Stop))
            {
                snapins.Add(new FogInstalledSnapin(index++, "NTLike - " + SecureBootPreparation.Label(step), $"NTLike-SecureBoot-{step}-", preset, "secureBoot", [secureBoot], ["-Action " + step], 900));
            }
        }

        return snapins;
    }

    public override FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
    {
        Name = Name,

        // FOG ne demande aucune confirmation : l'édition que prend l'ordinateur est dite là où le snapin se choisit.
        Description = _edition is null ? description : string.Join(" ; ", new[] { description, $"édition : {_edition}" }.OfType<string>()),
        IsPack = true,
        RunWith = "cmd.exe",
        RunWithArgs = "/d /s /c \"\"[FOG_SNAPIN_PATH]\\" + FogWindowsSnapin.WrapperFileName + "\"\"",
        TimeoutSeconds = _timeout,
        StorageGroupId = storageGroupId,
        ReturnCodes = FogSnapinReturnCodes.FromSuccessCodes([0, 3010]),
    };

    public override IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments)
    {
        var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return
        [
            new(FogWindowsSnapin.WrapperFileName, Encoding.ASCII.GetBytes(Wrapper())),
            .. _files.Select(f => new FogSnapinFile(f.Name, [.. bom.GetPreamble(), .. bom.GetBytes(f.Script.Value)])),
        ];
    }

    private string Wrapper()
    {
        var lines = new List<string>
        {
            "@echo off",
            "rem " + SetupCompleteCmdGenerator.CommentText(ScriptText.GeneratedHeader()),
            "rem Snapin FOG : " + SetupCompleteCmdGenerator.CommentText(Name),
            "setlocal EnableExtensions DisableDelayedExpansion",
            "rem Le client historique de FOG est un programme 32 bits : Sysnative lui donne le PowerShell 64 bits.",
            "set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"",
            "if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"",
        };
        for (var i = 0; i < _commands.Count; i++)
        {
            lines.Add($"\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0{_files[0].Name}\" {_commands[i]}");
            if (i < _commands.Count - 1)
            {
                lines.Add("if %ERRORLEVEL% NEQ 0 exit /b %ERRORLEVEL%");
            }
        }

        lines.Add("exit /b %ERRORLEVEL%");
        lines.Add(string.Empty);
        return string.Join("\r\n", lines);
    }
}
