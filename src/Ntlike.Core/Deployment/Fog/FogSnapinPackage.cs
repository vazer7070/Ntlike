using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Fichier écrit par NTLike dans le paquet d'un snapin ; <paramref name="Name"/> est relatif, avec des <c>/</c>.</summary>
internal sealed class FogSnapinFile(string name, byte[] content)
{
    public string Name { get; } = name;

    public byte[] Content { get; } = content;
}

/// <summary>
/// Snapin d'un logiciel du preset. Le paquet contient l'installateur et un script qui l'exécute avec le même moteur que l'image :
/// conditions, détection, arguments secrets, redémarrage, tous les types de logiciels. Il est installé une fois pour l'ordinateur, par
/// le compte SYSTEM ou root. Nom, contenu et champs sont les mêmes pour les fichiers produits (<c>{output}\FOG\Snapins</c>) et pour la
/// publication sur le serveur.
/// </summary>
internal abstract partial class FogSnapinPackage
{
    /// <summary>
    /// Longueur maximale du nom : le client historique extrait le paquet dans un dossier qui le porte, et un chemin y est limité à
    /// 260 caractères.
    /// </summary>
    private const int MaximumNameLength = 100;

    protected FogSnapinPackage(int index, string name, string packageName, string? source, IReadOnlyList<ValidationIssue> issues)
    {
        Index = index;
        Name = name;
        PackageName = packageName;
        Source = source;
        Issues = issues;
    }

    /// <summary>Position dans la liste des logiciels du preset.</summary>
    public int Index { get; }

    /// <summary>Chemin du logiciel dans le preset.</summary>
    public abstract string Path { get; }

    /// <summary>Nom du snapin, unique ; c'est aussi celui d'un dossier sur le poste.</summary>
    public string Name { get; }

    /// <summary>Nom court ASCII, unique.</summary>
    public string PackageName { get; }

    /// <summary>Fichier du paquet dans <c>{output}\FOG\Snapins</c>.</summary>
    public string ZipFileName => PackageName + ".zip";

    /// <summary>Fichier d'installation local, ou null (adresse, paquet d'un dépôt ou commande seule).</summary>
    public virtual string? Source { get; }

    /// <summary>Chemin de ce fichier tel que le preset l'écrit.</summary>
    public abstract string? SourceText { get; }

    /// <summary>Le dossier du fichier local part avec lui.</summary>
    public abstract bool CopyFolder { get; }

    /// <summary>Installateur récupéré pendant la construction, ou null.</summary>
    public abstract SoftwareDownload? Download { get; }

    /// <summary>Ce que le poste télécharge lui-même, ou null.</summary>
    public abstract string? RemoteSource { get; }

    /// <summary>Début, dans le paquet, du nom des fichiers de l'installateur.</summary>
    public abstract string FilesPrefix { get; }

    /// <summary>Nom, après <see cref="FilesPrefix"/>, du fichier local pris seul.</summary>
    public abstract string FileName { get; }

    /// <summary>Le dossier de téléchargement part entier, sinon le seul fichier, sous <see cref="FileName"/>.</summary>
    public abstract bool CopiesDownloadFolder { get; }

    /// <summary>Réserves de l'analyse.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }

    /// <summary>
    /// Durée maximale côté FOG, en secondes (0 = aucune). Le moteur arrête lui-même l'installateur au bout du délai demandé :
    /// celle-ci laisse en plus le temps des téléchargements et des nouvelles tentatives.
    /// </summary>
    public int TimeoutSeconds => TimeoutMinutes <= 0 ? 0 : (int)Math.Min((TimeoutMinutes + 60L) * 60, int.MaxValue);

    /// <summary>Le poste redémarre après l'installation, quel que soit le client FOG (l'ancien ignore les codes de retour).</summary>
    public abstract bool RestartsComputer { get; }

    /// <summary>Associé aux groupes du preset : il passe à chaque déploiement. Sinon, il se lance sur les ordinateurs choisis.</summary>
    public virtual bool RunsOnDeployment => true;

    /// <summary>L'installation se fait dans l'image à un moment que le snapin ne connaît pas.</summary>
    public virtual bool IgnoresPhase => false;

    /// <summary>Libellé des arguments secrets, pour les demander ; null si le logiciel n'en a pas.</summary>
    public abstract string? SecretPurpose { get; }

    /// <summary>Arguments secrets du preset.</summary>
    public abstract SecretValue? SecretArguments { get; }

    /// <summary>Arguments secrets en clair, lus pendant la planification.</summary>
    public abstract string? SecretText { get; }

    /// <summary>
    /// Repère de l'installateur : les fichiers d'un paquet déjà fait ne resservent que pour le même. Le chemin local n'y figure que
    /// tel que le preset l'écrit.
    /// </summary>
    public string Origin => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Identity)))[..16];

    protected abstract int TimeoutMinutes { get; }

    protected abstract string Identity { get; }

    /// <summary>Champs du formulaire de création.</summary>
    public abstract FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null);

    /// <summary>Fichiers écrits par NTLike ; leur contenu ne dépend que du preset.</summary>
    /// <param name="secretArguments">Arguments secrets en clair ; exigés si <see cref="SecretPurpose"/> n'est pas null.</param>
    public abstract IReadOnlyList<FogSnapinFile> GeneratedFiles(string? secretArguments);

    /// <summary>
    /// Contenu du paquet et champs du snapin, sans les arguments secrets ; pour la reprise (<see cref="HostedAction.Definition"/>).
    /// </summary>
    internal IEnumerable<string?> Definition =>
    [
        Name,
        ZipFileName,
        Origin,
        StepFingerprint.Describe(ToUpload()),
        .. Download?.Definition ?? [],
        .. GeneratedFiles(SecretPurpose is null ? null : "secret").SelectMany(f => new[] { f.Name, Encoding.UTF8.GetString(f.Content) }),
    ];

    /// <summary>Ce que le paquet prend sur l'ordinateur.</summary>
    internal IEnumerable<string> Reads => Source is not { } source ? [] : [CopyFolder ? WinPath.GetDirectoryName(source) ?? source : source];

    /// <summary>
    /// Snapins des logiciels actifs du preset, dans leur ordre. Un logiciel inutilisable est donné à <paramref name="refused"/>
    /// avec ses problèmes, dont au moins une erreur.
    /// </summary>
    /// <param name="context">Contexte d'une étape globale.</param>
    /// <param name="locate">Chemin d'un fichier du preset sur cet ordinateur ; null = celui de l'espace de travail et du preset.</param>
    /// <param name="refused">Reçoit le nom des logiciels inutilisables et leurs problèmes.</param>
    public static IReadOnlyList<FogSnapinPackage> List(PlanContext context, Func<string, string>? locate = null, Action<string, IReadOnlyList<ValidationIssue>>? refused = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return [.. context.Preset.System == PresetSystem.Linux ? FogLinuxSnapin.List(context, locate) : FogWindowsSnapin.List(context, locate, refused), .. FogReportSnapin.For(context.Preset), .. FogInstalledSnapin.For(context.Preset)];
    }

    /// <summary>Snapins à envoyer sur le serveur : ceux de <see cref="List"/>, ou le seul rapport si les logiciels ne sont pas demandés.</summary>
    public static IReadOnlyList<FogSnapinPackage> Published(PlanContext context, Func<string, string>? locate = null, Action<string, IReadOnlyList<ValidationIssue>>? refused = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Preset.Deployment.Fog.Publish.UploadSnapins ? List(context, locate, refused) : FogReportSnapin.For(context.Preset);
    }

    /// <summary>Le preset a au moins un snapin : un logiciel, le rapport de l'ordinateur ou les retraits à refaire.</summary>
    public static bool Any(Preset preset) => FogReportSnapin.IsRequested(preset) || FogInstalledSnapin.For(preset).Count > 0 || (preset.System == PresetSystem.Linux ? FogLinuxSnapin.Candidates(preset).Any() : FogWindowsSnapin.Candidates(preset).Any());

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

    protected static string Unique(string name, HashSet<string> used, Func<string, int, string> number)
    {
        var unique = name;
        for (var i = 2; !used.Add(unique); i++)
        {
            unique = number(name, i);
        }

        return unique;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex("(s)(sl)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Ssl();
}
