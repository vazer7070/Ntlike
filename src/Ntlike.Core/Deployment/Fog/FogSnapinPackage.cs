using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Snapin d'un logiciel de post-installation : mêmes nom, paquet et champs pour les artefacts (<c>{output}\FOG\Snapins</c>) et
/// pour la publication sur le serveur.
/// </summary>
public sealed class FogSnapinPackage
{
    /// <summary>Script lancé par le client FOG dans le paquet extrait.</summary>
    public const string WrapperFileName = "ntlike-install.cmd";

    private FogSnapinPackage(SoftwareItem software, string folderName, string? source, string? fileName, string arguments)
    {
        Software = software;
        FolderName = folderName;
        Source = source;
        FileName = fileName;
        Arguments = arguments;
    }

    /// <summary>Logiciel du preset.</summary>
    public SoftwareItem Software { get; }

    /// <summary>Nom du snapin.</summary>
    public string Name => Software.Name;

    /// <summary>Dossier du paquet, unique.</summary>
    public string FolderName { get; }

    /// <summary>Fichier du paquet.</summary>
    public string ZipFileName => FolderName + ".zip";

    /// <summary>Fichier d'installation, ou null pour une commande seule.</summary>
    public string? Source { get; }

    /// <summary>Nom du fichier d'installation dans le paquet.</summary>
    public string? FileName { get; }

    /// <summary>Arguments de l'installation.</summary>
    public string Arguments { get; }

    /// <summary>Durée maximale, en secondes (0 = aucune).</summary>
    public int TimeoutSeconds => Math.Max(0, Software.TimeoutMinutes) * 60;

    /// <summary>Table des codes de retour.</summary>
    public string ReturnCodes => FogSnapinReturnCodes.FromSuccessCodes(Software.SuccessExitCodes);

    /// <summary>Script d'installation (ASCII, CRLF).</summary>
    public string Wrapper => FogArtifactsPlanner.SnapinWrapper(Software, FileName, Arguments);

    /// <summary>Champs du formulaire de création.</summary>
    public FogSnapinUpload ToUpload(string? description = null, int? storageGroupId = null) => new()
    {
        Name = Name,
        Description = description,
        IsPack = true,
        RunWith = "cmd.exe",
        RunWithArgs = "/c \"[FOG_SNAPIN_PATH]\\" + WrapperFileName + "\"",
        TimeoutSeconds = TimeoutSeconds,
        StorageGroupId = storageGroupId,
        ReturnCodes = ReturnCodes,
    };

    /// <summary>
    /// Snapins des logiciels actifs du preset, dans leur ordre. Un logiciel qui ne peut pas en devenir un est signalé à
    /// <paramref name="skipped"/> avec son motif.
    /// </summary>
    /// <param name="preset">Preset.</param>
    /// <param name="expand">Remplace les jetons d'un chemin ; null écarte le logiciel sans autre message. Par défaut, chemin tel quel.</param>
    /// <param name="skipped">Reçoit les logiciels écartés.</param>
    public static IReadOnlyList<FogSnapinPackage> List(Preset preset, Func<string, string?>? expand = null, Action<SoftwareItem, string>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        expand ??= static path => path.Trim();
        var packages = new List<FogSnapinPackage>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in (preset.PostSetup?.Software ?? []).Where(s => s is { Enabled: true }).OrderBy(s => s.Order))
        {
            if (Exclusion(item) is { } reason)
            {
                skipped?.Invoke(item, reason);
                continue;
            }

            string? source = null;
            if (!string.IsNullOrWhiteSpace(item.Source) && (source = expand(item.Source)) is null)
            {
                continue;
            }

            var folder = ScriptText.SafeFileName(item.Name, "snapin");
            var unique = folder;
            for (var i = 2; !names.Add(unique); i++)
            {
                unique = folder + "-" + ScriptText.Int(i);
            }

            packages.Add(new FogSnapinPackage(item, unique, source, source is null ? null : NameOf(source), item.Arguments?.Trim() ?? string.Empty));
        }

        return packages;
    }

    /// <summary>Motif pour lequel un logiciel ne peut pas devenir un snapin ; null s'il le peut.</summary>
    private static string? Exclusion(SoftwareItem item)
    {
        if (item.Kind is not (SoftwareKind.Msi or SoftwareKind.Exe or SoftwareKind.PowerShell or SoftwareKind.Command))
        {
            return "type non pris en charge (MSI, EXE, PowerShell ou commande)";
        }

        var source = item.Source?.Trim();
        if (string.IsNullOrEmpty(source))
        {
            if (item.Kind != SoftwareKind.Command)
            {
                return "aucun fichier source";
            }
        }
        else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return "la source est une URL, un snapin contient ses fichiers";
        }

        var fileName = string.IsNullOrEmpty(source) ? null : NameOf(source);
        var arguments = item.Arguments?.Trim() ?? string.Empty;
        if (fileName is null && arguments.Length == 0)
        {
            return "commande vide";
        }

        if (PostSetupAnalyzer.LaunchesSysprep(fileName + " " + arguments))
        {
            return "sysprep n'est pas pris en charge sous le compte SYSTEM, celui des snapins";
        }

        return (fileName is not null && !ScriptText.IsBatchSafe(fileName)) || !arguments.All(c => c is >= ' ' and <= '~')
            ? "caractères non ASCII dans le nom du fichier ou les arguments"
            : null;
    }

    private static string NameOf(string path) => WinPath.GetFileName(path.Replace('/', '\\'));
}
