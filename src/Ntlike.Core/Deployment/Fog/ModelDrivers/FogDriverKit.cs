using System.Text;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Deployment.Fog.ModelDrivers;

/// <summary>Pilotes d'un modèle, prêts à être déposés sur le serveur FOG.</summary>
/// <param name="Model">Nom annoncé par le firmware.</param>
/// <param name="Match">Comparaison avec ce nom.</param>
/// <param name="Folder">Nom du dossier sur le serveur.</param>
/// <param name="Source">Dossier de l'ordinateur de construction.</param>
public sealed record FogDriverModel(string Model, FogModelMatch Match, string Folder, string Source)
{
    /// <summary>Sous-dossiers écartés (chemins complets) : tous leurs pilotes visent une autre architecture.</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];
}

/// <summary>
/// Pilotes par modèle : un script que FOS exécute après l'écriture de l'image, et un script qui l'installe sur le serveur FOG. La
/// liste des modèles est dans le script lui-même, que FOG protège, et non sur le partage des images.
/// </summary>
/// <param name="Models">Modèles.</param>
/// <param name="ServerDirectory">Dossier des pilotes sur le serveur FOG.</param>
public sealed record FogDriverKit(IReadOnlyList<FogDriverModel> Models, string ServerDirectory)
{
    /// <summary>Script exécuté par FOS après l'image.</summary>
    public const string ScriptFileName = "ntlike.drivers";

    /// <summary>Script à lancer sur le serveur FOG.</summary>
    public const string InstallFileName = "install.sh";

    /// <summary>Dossier des pilotes du kit, à côté des scripts.</summary>
    public const string ModelsFolder = "models";

    /// <summary>Dossier des pilotes sur le poste, relatif à <c>C:\Windows</c>.</summary>
    public const string TargetFolder = @"Setup\NTLikeDrivers";

    /// <summary>
    /// Ligne de lot qui installe les pilotes déposés par FOS, s'il y en a : <c>install.cmd</c> attend un autre passage en cours, puis
    /// supprime le dossier. Celui d'un script de FOS plus ancien le laisse : la ligne s'en charge.
    /// </summary>
    internal const string CallLine = @"if exist ""%SystemRoot%\" + TargetFolder + @"\install.cmd"" (call ""%SystemRoot%\" + TargetFolder + @"\install.cmd"" >nul 2>&1 && rd /s /q ""%SystemRoot%\" + TargetFolder + @""" 2>nul)";

    /// <summary>
    /// Chemin des pilotes vu par FOS, qui monte le stockage du nœud sur <c>/images</c>. Un nœud rangé ailleurs garde le dernier
    /// dossier du chemin.
    /// </summary>
    public string FosDirectory
    {
        get
        {
            var path = "/" + ServerDirectory.Replace('\\', '/').Trim('/');
            return path.StartsWith("/images/", StringComparison.Ordinal) ? path : "/images/" + path[(path.LastIndexOf('/') + 1)..];
        }
    }

    /// <summary>Script bash inclus par <c>fog.postdownload</c>.</summary>
    public string FosScript()
    {
        var entries = new StringBuilder();
        foreach (var model in Models)
        {
            var match = model.Match switch
            {
                FogModelMatch.Prefix => "prefix",
                FogModelMatch.Contains => "contains",
                _ => "exact",
            };
            entries.Append($"        {match} {ShellQuote(model.Model.Trim())} {ShellQuote(model.Folder)}\n");
        }

        return Render("Fog-Drivers.sh", new()
        {
            ["MODELS"] = entries.ToString().TrimEnd('\n'),
            ["DIRECTORY"] = ShellQuote(FosDirectory),
            ["INSTALL"] = InstallScriptOnTarget(),
        });
    }

    /// <summary>Script du poste (<c>install.ps1</c>), écrit par FOS à côté des pilotes.</summary>
    internal static string InstallScriptOnTarget() => ScriptText.Render("Fog-ModelDrivers.ps1", new Dictionary<string, string>()).TrimEnd();

    /// <summary>Script sh à lancer sur le serveur FOG (<c>sudo sh install.sh</c>, <c>--remove</c> pour tout retirer).</summary>
    public string InstallScript() => InstallScript(ScriptFileName, "/" + ServerDirectory.Replace('\\', '/').Trim('/'), Models.Select(m => m.Folder));

    /// <summary>Installe un script de FOS sur le serveur FOG.</summary>
    /// <param name="script">Nom du script, à côté de celui-ci.</param>
    /// <param name="directory">Dossier de données du serveur ; vide sans données.</param>
    /// <param name="folders">Dossiers de données retirés par <c>--remove</c>.</param>
    internal static string InstallScript(string script, string directory, IEnumerable<string> folders) => Render("Fog-InstallDrivers.sh", new()
    {
        ["DIRECTORY"] = ShellQuote(directory),
        ["SCRIPT"] = script,
        ["FOLDERS"] = string.Join(' ', folders.Select(ShellQuote)),
    });

    /// <summary>Littéral entre apostrophes d'un shell POSIX.</summary>
    internal static string ShellQuote(string value) => "'" + value.Replace("'", @"'\''", StringComparison.Ordinal) + "'";

    /// <summary>
    /// Modèles activés du preset ; <paramref name="prepare"/> complète un modèle, ou l'écarte. Le nom du dossier vient du modèle ; deux entrées qui donneraient le même nom sont numérotées.
    /// </summary>
    public static FogDriverKit FromPreset(FogModelDriverOptions options, Func<FogDriverModel, FogDriverModel?>? prepare = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var models = new List<FogDriverModel>();
        foreach (var entry in (options.Models ?? []).Where(m => m is { Enabled: true } && !string.IsNullOrWhiteSpace(m.Model) && !string.IsNullOrWhiteSpace(m.Path)))
        {
            var name = ScriptText.SafeFileName(entry.Model, "model");
            var folder = name;
            for (var i = 2; !used.Add(folder); i++)
            {
                folder = $"{name}-{ScriptText.Int(i)}";
            }

            var model = new FogDriverModel(entry.Model.Trim(), entry.Match, folder, entry.Path.Trim());
            if ((prepare is null ? model : prepare(model)) is { } prepared)
            {
                models.Add(prepared);
            }
        }

        var directory = string.IsNullOrWhiteSpace(options.ServerDirectory) ? "/images/drivers" : options.ServerDirectory.Trim();
        return new FogDriverKit(models, directory);
    }

    internal static string Render(string template, Dictionary<string, string> values)
    {
        values["HEADER"] = ScriptText.ToAscii(ScriptText.GeneratedHeader());
        return ScriptText.Lf(ScriptText.Render(template, values));
    }
}
