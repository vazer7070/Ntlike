using Ntlike.Core.Files;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Registry;

/// <summary>
/// Résout un chemin saisi dans le preset comme le fera la planification : jetons <c>{preset}</c>, <c>{workspace}</c>,
/// <c>{media}</c>, <c>{temp}</c>, <c>{output}</c> développés et chemins relatifs rapportés au dossier du preset.
/// Sert à vérifier les fichiers d'entrée (.reg, logo OEM…) sans attendre la création du plan.
/// </summary>
public sealed class PresetPathResolver
{
    private readonly ProjectSession _session;

    public PresetPathResolver(ProjectSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Dossier du preset enregistré, ou null s'il n'a pas encore été enregistré.</summary>
    public string? PresetDirectory =>
        _session.PresetPath is { Length: > 0 } path ? WinPath.GetDirectoryName(path) : null;

    /// <summary>Chemin absolu correspondant, ou null si le chemin est vide ou ne peut être connu qu'à l'exécution.</summary>
    public string? TryResolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsKnownAtRunTimeOnly(path))
        {
            return null;
        }

        try
        {
            return FilesPlanner.ResolveInputPath(CreateContext(_session.Preset), path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Vrai si le chemin dépend de dossiers créés ou remplis pendant la construction (<c>{mount}</c>, <c>{media}</c>,
    /// <c>{temp}</c>) : son existence ne peut pas être vérifiée avant.
    /// </summary>
    public static bool IsKnownAtRunTimeOnly(string? path) =>
        path is not null && new[] { "{mount}", "{media}", "{temp}" }.Any(t => path.Contains(t, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Chemin à écrire dans le preset pour un fichier choisi : <c>{preset}\…</c> s'il se trouve dans le dossier du preset
    /// enregistré (le preset reste déplaçable), sinon le chemin absolu.
    /// </summary>
    public string ToPortablePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (PresetDirectory is not { Length: > 0 } directory || !WinPath.IsUnder(path, directory))
        {
            return path;
        }

        var root = WinPath.TrimTrailingSeparator(WinPath.Normalize(directory));
        var full = WinPath.Normalize(path);
        return full.Length > root.Length ? "{preset}" + full[root.Length..] : path;
    }

    /// <summary>
    /// Chemin saisi ou collé, prêt à être écrit dans le preset : espaces et guillemets englobants retirés (« Copier en tant que
    /// chemin d'accès » de l'Explorateur), ou null s'il est vide.
    /// </summary>
    public static string? Clean(string? path)
    {
        var text = (path ?? string.Empty).Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
        {
            text = text[1..^1].Trim();
        }

        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Contexte de planification pour contrôler un preset sans créer le plan : mêmes dossiers et mêmes jetons. À créer sur le fil
    /// de l'interface, car il lit l'état du projet.
    /// </summary>
    internal PlanContext CreateContext(Preset preset, IPlanInputs? inputs = null)
    {
        var workspace = string.IsNullOrWhiteSpace(_session.Settings.WorkspaceRoot) ? @"C:\NTLike" : _session.Settings.WorkspaceRoot;
        var request = new BuildRequest
        {
            SourcePath = _session.SourcePath ?? string.Empty,
            WorkspaceRoot = workspace,
            PresetDirectory = PresetDirectory,
        };
        return new PlanContext(preset, request, new WorkspaceLayout(workspace), SecretResolver.Basic, inputs: inputs);
    }
}
