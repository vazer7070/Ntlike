using System.Text;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Snapin d'un logiciel de la post-installation de Windows, exécuté par PowerShell.</summary>
internal sealed class FogWindowsSnapin : FogSnapinPackage
{
    /// <summary>Programme du paquet lancé par le client FOG.</summary>
    public const string WrapperFileName = "ntlike-install.cmd";

    public const string ScriptFileName = "ntlike-install.ps1";

    private readonly SoftwareItem _item;
    private readonly PlannedSoftware _planned;
    private readonly Lazy<string> _script;

    private FogWindowsSnapin(SoftwareItem item, int index, string name, string packageName, PostSetupModel model, string? source, IReadOnlyList<ValidationIssue> issues)
        : base(index, name, packageName, source, issues)
    {
        _item = item;
        _planned = model.Software[0];
        _script = new Lazy<string>(() => PostSetupScriptGenerator.StandaloneScript(model));
    }

    public override string Path => $"postSetup.software[{ScriptText.Int(Index)}]";

    public override string? SourceText => _item.Source;

    public override bool CopyFolder => _planned.CopyFolder;

    public override SoftwareDownload? Download => _planned.Download;

    public override string? RemoteSource => _planned.DisplayUrl ?? (string.IsNullOrEmpty(_planned.Item.PackageId) ? null : _planned.Item.PackageId.Trim());

    public override string FilesPrefix => PostSetupPaths.StandaloneFilesFolder + "/";

    public override string FileName => _planned.FileName!;

    public override bool CopiesDownloadFolder => true;

    public override bool RestartsComputer => _planned.Execution.RestartAfter == RestartBehavior.Always;

    public override bool IgnoresPhase => _item.Phase != PostSetupPhase.SetupComplete;

    public override string? SecretPurpose => _planned.Execution.SecretFile is null ? null : PostSetupAnalyzer.SecretPurpose(_planned.DisplayName);

    public override SecretValue? SecretArguments => _item.SecretArguments;

    public override string? SecretText => _planned.Execution.SecretText;

    protected override int TimeoutMinutes => _item.TimeoutMinutes;

    protected override string Identity =>
        string.Join('\n', _item.Kind, _item.Source?.Trim(), _item.CopyWholeFolder, _item.PackageId?.Trim(), _item.Version?.Trim(), _item.Sha256?.Trim(), _item.Embed);

    public override FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
    {
        Name = Name,
        Description = description,
        IsPack = true,
        RunWith = "cmd.exe",

        // « /s » : cmd retire seulement les guillemets extérieurs, même si le chemin contient des parenthèses ou « & ».
        RunWithArgs = "/d /s /c \"\"[FOG_SNAPIN_PATH]\\" + WrapperFileName + "\"\"",
        TimeoutSeconds = TimeoutSeconds,
        StorageGroupId = storageGroupId,
        Action = RestartsComputer ? FogSnapinActions.Reboot : null,
        ReturnCodes = FogSnapinReturnCodes.FromSuccessCodes([0, 3010]),
    };

    public override IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments)
    {
        var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var files = new List<FogSnapinFile>
        {
            new(WrapperFileName, Encoding.ASCII.GetBytes(Wrapper())),
            new(ScriptFileName, [.. bom.GetPreamble(), .. bom.GetBytes(_script.Value)]),
        };
        if (_planned.Execution.SecretFile is { } secretFile)
        {
            ArgumentNullException.ThrowIfNull(secretArguments);
            files.Add(new(secretFile.Replace('\\', '/'), [.. bom.GetPreamble(), .. bom.GetBytes(secretArguments)]));
        }

        return files;
    }

    /// <inheritdoc cref="FogSnapinPackage.List"/>
    public static new IReadOnlyList<FogSnapinPackage> List(PlanContext context, Func<string, string>? locate = null, Action<string, IReadOnlyList<ValidationIssue>>? refused = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var packages = new List<FogSnapinPackage>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var packageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (item, index) in Candidates(context.Preset))
        {
            var packageName = Unique(FileBaseName(item.Name), packageNames, static (name, i) => $"{name}-{ScriptText.Int(i)}");
            var issues = new List<ValidationIssue>();
            var model = PostSetupAnalyzer.AnalyzeStandalone(context, item, index, packageName.ToLowerInvariant(), issues);
            if (model is null)
            {
                refused?.Invoke(item.Name, issues);
                continue;
            }

            var software = model.Software[0];
            packages.Add(new FogWindowsSnapin(
                item,
                index,
                Unique(SnapinName(software.DisplayName), names, static (name, i) => $"{name} ({ScriptText.Int(i)})"),
                packageName,
                model,
                software.LocalSource is null ? null : locate?.Invoke(item.Source!) ?? software.LocalSource,
                issues));
        }

        return packages;
    }

    internal static IEnumerable<(SoftwareItem Item, int Index)> Candidates(Preset preset) => (preset.PostSetup?.Software ?? [])
        .Select((item, index) => (Item: item, Index: index))
        .Where(s => s.Item is { Enabled: true } and not { Snapin: SoftwareSnapin.Never })
        .OrderBy(s => s.Item.Order);

    /// <summary>Lance le script avec le PowerShell 64 bits (ASCII, CRLF).</summary>
    private string Wrapper() => string.Join(
        "\r\n",
        "@echo off",
        "rem " + SetupCompleteCmdGenerator.CommentText(ScriptText.GeneratedHeader()),
        "rem Snapin FOG : " + SetupCompleteCmdGenerator.CommentText(Name),
        "setlocal EnableExtensions DisableDelayedExpansion",
        "rem Le client historique de FOG est un programme 32 bits : Sysnative lui donne le PowerShell 64 bits.",
        "set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"",
        "if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"",
        "\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0" + ScriptFileName + "\"",
        "exit /b %ERRORLEVEL%",
        string.Empty);
}
