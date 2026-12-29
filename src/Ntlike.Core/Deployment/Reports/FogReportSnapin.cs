using System.Text;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Reports;

/// <summary>
/// Snapin qui rend le rapport de l'ordinateur à FOG. Sous Windows, il lance le script déjà dans l'image, qui sait ce qu'elle devait
/// contenir ; sinon (image faite sans rapport) celui du paquet. Sous Linux, le paquet suffit. Sa sortie est gardée par FOG avec la tâche.
/// </summary>
internal sealed class FogReportSnapin : FogSnapinPackage
{
    /// <summary>Début du nom de ces snapins : le lecteur retrouve ainsi ceux de tous les presets.</summary>
    public const string NamePrefix = "NTLike - Rapport";

    /// <summary>Durée maximale, en secondes : le rapport prend quelques secondes.</summary>
    private const int Timeout = 900;

    /// <summary>Programme du paquet pour Linux.</summary>
    private const string LinuxFileName = "ntlike-report.sh";

    /// <summary>Code de <see cref="LinuxFileName"/> pendant le premier démarrage.</summary>
    private const int LinuxRetryCode = 75;

    private readonly Lazy<string> _script;

    /// <summary>Comparaison avec le preset ; null si le rapport n'en fait pas.</summary>
    private readonly Lazy<string>? _comparison;

    private readonly bool _isLinux;

    private FogReportSnapin(Preset preset)
        : base(preset.System == PresetSystem.Linux ? preset.Linux?.Software?.Items.Count ?? 0 : preset.PostSetup.Software.Count, SnapinNameOf(preset), FileBaseName("NTLike-Rapport-" + preset.Name), source: null, issues: [])
    {
        _isLinux = preset.System == PresetSystem.Linux;
        _script = new Lazy<string>(() => _isLinux ? LinuxReportScript.Generate(preset) : ComputerReportScript.Generate(preset));
        _comparison = !_isLinux && preset.PostSetup.Report.Compare ? new Lazy<string>(() => InstalledScript.Generate(preset)) : null;
    }

    public override string Path => "postSetup.report";

    public override string? SourceText => null;

    public override bool CopyFolder => false;

    public override SoftwareDownload? Download => null;

    public override string? RemoteSource => null;

    public override string FilesPrefix => "files/";

    public override string FileName => string.Empty;

    public override bool CopiesDownloadFolder => false;

    public override bool RestartsComputer => false;

    public override string? SecretPurpose => null;

    public override SecretValue? SecretArguments => null;

    public override string? SecretText => null;

    protected override int TimeoutMinutes => 0;

    protected override string Identity => NamePrefix;

    /// <summary>Le preset envoie ses rapports à FOG.</summary>
    public static bool IsRequested(Preset preset) => preset is { PostSetup.Report: { Enabled: true, SendToFog: true }, Deployment.Fog.Enabled: true };

    /// <summary>Snapin du rapport ; vide si le preset n'en demande pas.</summary>
    public static IReadOnlyList<FogSnapinPackage> For(Preset preset) => IsRequested(preset) ? [new FogReportSnapin(preset)] : [];

    /// <summary>Nom du snapin de ce preset sur le serveur.</summary>
    public static string SnapinNameOf(Preset preset) => SnapinName(string.IsNullOrWhiteSpace(preset.Name) ? NamePrefix : $"{NamePrefix} - {preset.Name.Trim()}");

    public static bool IsReport(FogSnapin snapin) => snapin.Name?.StartsWith(NamePrefix, StringComparison.OrdinalIgnoreCase) == true;

    public override FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
    {
        Name = Name,
        Description = description,
        IsPack = true,
        RunWith = _isLinux ? "/bin/bash" : "cmd.exe",
        RunWithArgs = _isLinux ? $"\"[FOG_SNAPIN_PATH]/{LinuxFileName}\"" : "/d /s /c \"\"[FOG_SNAPIN_PATH]\\" + FogWindowsSnapin.WrapperFileName + "\"\"",
        OperatingSystem = _isLinux ? "linux" : null,
        TimeoutSeconds = Timeout,
        StorageGroupId = storageGroupId,

        // Le premier démarrage n'est pas fini : FOG garde la sortie et relance le snapin à son prochain passage (1618 sous Windows).
        ReturnCodes = _isLinux ? $"0=success\n{ScriptText.Int(LinuxRetryCode)}=retry" : FogSnapinReturnCodes.FromSuccessCodes([0]),
    };

    public override IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments)
    {
        if (_isLinux)
        {
            return [new(LinuxFileName, Encoding.UTF8.GetBytes(_script.Value))];
        }

        var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var files = new List<FogSnapinFile>
        {
            new(FogWindowsSnapin.WrapperFileName, Encoding.ASCII.GetBytes(Wrapper())),
            new(ComputerReportScript.FileName, [.. bom.GetPreamble(), .. bom.GetBytes(_script.Value)]),
        };
        if (_comparison is not null)
        {
            files.Add(new(InstalledScript.FileName, [.. bom.GetPreamble(), .. bom.GetBytes(_comparison.Value)]));
        }

        return files;
    }

    private string Wrapper() => string.Join(
        "\r\n",
        "@echo off",
        "rem " + SetupCompleteCmdGenerator.CommentText(ScriptText.GeneratedHeader()),
        "rem Snapin FOG : " + SetupCompleteCmdGenerator.CommentText(Name),
        "setlocal EnableExtensions DisableDelayedExpansion",
        "rem Le client historique de FOG est un programme 32 bits : Sysnative lui donne le PowerShell 64 bits.",
        "set \"NTL_PS=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\"",
        "if exist \"%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\" set \"NTL_PS=%SystemRoot%\\Sysnative\\WindowsPowerShell\\v1.0\\powershell.exe\"",
        "rem Script de l'image : il sait ce qu'elle devait contenir.",
        $"set \"NTL_REPORT={PayloadConventions.RootCmdExpression}\\{ComputerReportScript.RelativePath}\"",
        $"if not exist \"%NTL_REPORT%\" set \"NTL_REPORT=%~dp0{ComputerReportScript.FileName}\"",
        "\"%NTL_PS%\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%NTL_REPORT%\" -Trigger Snapin",
        "exit /b %ERRORLEVEL%",
        string.Empty);
}
