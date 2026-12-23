using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Fichier écrit par NTLike dans le paquet d'un snapin ; <paramref name="Name"/> est relatif, avec des <c>/</c>.</summary>
internal sealed class FogSnapinFile(string name, byte[] content)
{
    public string Name { get; } = name;

    public byte[] Content { get; } = content;
}

/// <summary>
/// Snapin d'un logiciel de la post-installation. Le paquet contient l'installateur et un script qui l'exécute avec le même
/// moteur que l'image : conditions, détection, arguments secrets, redémarrage, tous les types de logiciels. Il est installé
/// une fois pour l'ordinateur, par le compte SYSTEM. Nom, contenu et champs sont les mêmes pour les fichiers produits
/// (<c>{output}\FOG\Snapins</c>) et pour la publication sur le serveur.
/// </summary>
internal sealed partial class FogSnapinPackage
{
    /// <summary>Programme du paquet lancé par le client FOG.</summary>
    public const string WrapperFileName = "ntlike-install.cmd";

    public const string ScriptFileName = "ntlike-install.ps1";

    /// <summary>
    /// Longueur maximale du nom : le client historique extrait le paquet dans un dossier qui le porte, et un chemin y est limité à
    /// 260 caractères.
    /// </summary>
    private const int MaximumNameLength = 100;

    private readonly PostSetupModel _model;
    private readonly Lazy<string> _script;

    private FogSnapinPackage(SoftwareItem software, int index, string name, string packageName, PostSetupModel model, string? source, IReadOnlyList<ValidationIssue> issues)
    {
        Software = software;
        Index = index;
        Name = name;
        PackageName = packageName;
        _model = model;
        _script = new Lazy<string>(() => PostSetupScriptGenerator.StandaloneScript(_model));
        Planned = model.Software[0];
        Source = source;
        Issues = issues;
    }

    /// <summary>Logiciel du preset.</summary>
    public SoftwareItem Software { get; }

    /// <summary>Position dans <see cref="PostSetupOptions.Software"/>.</summary>
    public int Index { get; }

    /// <summary>Nom du snapin, unique ; c'est aussi celui d'un dossier sur le poste.</summary>
    public string Name { get; }

    /// <summary>Nom court ASCII, unique.</summary>
    public string PackageName { get; }

    /// <summary>Fichier du paquet dans <c>{output}\FOG\Snapins</c>.</summary>
    public string ZipFileName => PackageName + ".zip";

    /// <summary>Installation prévue dans le paquet.</summary>
    public PlannedSoftware Planned { get; }

    /// <summary>Fichier d'installation local, ou null (adresse, paquet winget ou Chocolatey, commande seule).</summary>
    public string? Source { get; }

    /// <summary>Installateur récupéré pendant la construction, ou null.</summary>
    public SoftwareDownload? Download => Planned.Download;

    /// <summary>Réserves de l'analyse.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>
    /// Durée maximale côté FOG, en secondes (0 = aucune). Le moteur arrête lui-même l'installateur au bout du délai demandé :
    /// celle-ci laisse en plus le temps des téléchargements et des nouvelles tentatives.
    /// </summary>
    public int TimeoutSeconds => Software.TimeoutMinutes <= 0 ? 0 : (int)Math.Min((Software.TimeoutMinutes + 60L) * 60, int.MaxValue);

    /// <summary>Le poste redémarre après l'installation, quel que soit le client FOG (l'ancien ignore les codes de retour).</summary>
    public bool RestartsComputer => Planned.Execution.RestartAfter == RestartBehavior.Always;

    /// <summary>Libellé des arguments secrets, pour les demander ; null si le logiciel n'en a pas.</summary>
    public string? SecretPurpose => Planned.Execution.SecretFile is null ? null : PostSetupAnalyzer.SecretPurpose(Planned.DisplayName);

    /// <summary>
    /// Repère de l'installateur : les fichiers d'un paquet déjà fait ne resservent que pour le même. Le chemin local n'y figure que
    /// tel que le preset l'écrit.
    /// </summary>
    public string Origin
    {
        get
        {
            var identity = string.Join('\n', Software.Kind, Software.Source?.Trim(), Software.CopyWholeFolder, Software.PackageId?.Trim(), Software.Version?.Trim(), Software.Sha256?.Trim(), Software.Embed);
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
        }
    }

    /// <summary>Champs du formulaire de création.</summary>
    public FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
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

    /// <summary>Fichiers écrits par NTLike ; leur contenu ne dépend que du preset.</summary>
    /// <param name="secretArguments">Arguments secrets en clair ; exigés si <see cref="SecretPurpose"/> n'est pas null.</param>
    public IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments)
    {
        var bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var files = new List<FogSnapinFile>
        {
            new(WrapperFileName, Encoding.ASCII.GetBytes(Wrapper())),
            new(ScriptFileName, [.. bom.GetPreamble(), .. bom.GetBytes(_script.Value)]),
        };
        if (Planned.Execution.SecretFile is { } secretFile)
        {
            ArgumentNullException.ThrowIfNull(secretArguments);
            files.Add(new(secretFile.Replace('\\', '/'), [.. bom.GetPreamble(), .. bom.GetBytes(secretArguments)]));
        }

        return files;
    }

    /// <summary>
    /// Snapins des logiciels actifs du preset, dans leur ordre. Un logiciel inutilisable est donné à <paramref name="refused"/>
    /// avec ses problèmes, dont au moins une erreur.
    /// </summary>
    /// <param name="context">Contexte d'une étape globale.</param>
    /// <param name="locate">Chemin d'un fichier du preset sur cet ordinateur ; null = celui de l'espace de travail et du preset.</param>
    /// <param name="refused">Reçoit les logiciels inutilisables.</param>
    public static IReadOnlyList<FogSnapinPackage> List(PlanContext context, Func<string, string>? locate = null, Action<SoftwareItem, IReadOnlyList<ValidationIssue>>? refused = null)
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
                refused?.Invoke(item, issues);
                continue;
            }

            var software = model.Software[0];
            packages.Add(new FogSnapinPackage(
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

    /// <summary>Le preset a au moins un logiciel à proposer en snapin.</summary>
    public static bool Any(Preset preset) => Candidates(preset).Any();

    /// <summary>
    /// Nom utilisable pour un dossier de Windows et sur une ligne de commande : le client historique de FOG extrait le paquet dans
    /// un dossier du nom du snapin, puis remplace les variables <c>%…%</c> de la commande.
    /// </summary>
    internal static string SnapinName(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            text.Append(c switch
            {
                '[' or '<' => '(',
                ']' or '>' => ')',
                '"' => '\'',
                '|' or ':' or '/' or '\\' => '-',
                '*' or '?' or '%' => '_',
                _ when char.IsControl(c) || char.IsWhiteSpace(c) => ' ',
                _ => c,
            });
        }

        var result = Spaces().Replace(text.ToString(), " ").Trim();
        if (result.Length > MaximumNameLength)
        {
            result = result[..(char.IsHighSurrogate(result[MaximumNameLength - 1]) ? MaximumNameLength - 1 : MaximumNameLength)];
        }

        result = result.TrimEnd('.', ' ');
        return result.Length == 0 ? "Snapin" : result;
    }

    /// <summary>Nom de fichier accepté par FOG, qui refuse un nom contenant « ssl ».</summary>
    internal static string FileBaseName(string name) => Ssl().Replace(ScriptText.SafeFileName(name, "snapin"), "$1-$2");

    private static IEnumerable<(SoftwareItem Item, int Index)> Candidates(Preset preset) => (preset.PostSetup?.Software ?? [])
        .Select((item, index) => (Item: item, Index: index))
        .Where(s => s.Item is { Enabled: true } and not { Snapin: SoftwareSnapin.Never })
        .OrderBy(s => s.Item.Order);

    private static string Unique(string name, HashSet<string> used, Func<string, int, string> number)
    {
        var unique = name;
        for (var i = 2; !used.Add(unique); i++)
        {
            unique = number(name, i);
        }

        return unique;
    }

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

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex("(s)(sl)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ssl();
}
