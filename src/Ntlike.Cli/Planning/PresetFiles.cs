using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Cli.Planning;

/// <summary>Lecture des fichiers preset demandés sur la ligne de commande.</summary>
internal static class PresetFiles
{
    private static readonly AsyncLocal<IReadOnlyDictionary<string, byte[]>?> Pinned = new();

    /// <summary>
    /// Fait lire à la suite de cet appel, et à ce qu'elle lance, ce contenu à la place des fichiers : ce qu'une personne a accepté est ce qui
    /// est construit, même si le fichier change entre les deux.
    /// </summary>
    /// <param name="arguments">Ligne de commande qui nomme les presets.</param>
    public static void Pin(IEnumerable<string> arguments) => Pinned.Value = Contents(arguments, ".json");

    /// <summary>Octets d'un preset, tels que <see cref="Load(string)"/> les lit.</summary>
    public static byte[] Bytes(string path) => Pinned.Value?.GetValueOrDefault(HostPaths.ToAbsolute(path)) ?? File.ReadAllBytes(path);

    /// <summary>Contenu des fichiers nommés sur une ligne de commande, par chemin absolu.</summary>
    /// <param name="arguments">Arguments et options.</param>
    /// <param name="extensions">Extensions voulues.</param>
    public static IReadOnlyDictionary<string, byte[]> Contents(IEnumerable<string> arguments, params string[] extensions) =>
        arguments.Select(a => a.StartsWith("--", StringComparison.Ordinal) ? a[(a.IndexOf('=') + 1)..] : a)
            .Where(a => Array.Exists(extensions, e => a.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && File.Exists(a))
            .Select(HostPaths.ToAbsolute).Distinct(StringComparer.Ordinal).ToDictionary(f => f, File.ReadAllBytes, StringComparer.Ordinal);

    /// <summary>Charge un preset ; un fichier introuvable est une erreur d'argument, un contenu illisible une erreur de validation.</summary>
    /// <exception cref="CliException">Fichier introuvable.</exception>
    /// <exception cref="PresetFormatException">Contenu illisible.</exception>
    public static PresetLoadResult Load(string path)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(path) && Pinned.Value?.GetValueOrDefault(HostPaths.ToAbsolute(path)) is { } bytes ? PresetSerializer.Load(bytes, path) : PresetSerializer.LoadFile(path);
        }
        catch (FileNotFoundException ex)
        {
            throw new CliException(ExitCodes.InvalidArguments, ex.Message, "Modèles disponibles : ntlike preset templates. Nouveau preset : ntlike preset new --template <NOM> -o <FICHIER>.", ex);
        }
    }

    /// <summary>Charge un des presets d'une commande qui en lit plusieurs : chaque problème de lecture nomme son fichier.</summary>
    /// <param name="path">Fichier.</param>
    /// <param name="issues">Reçoit les réglages que NTLike n'a pas lus.</param>
    public static Preset Load(string path, List<ValidationIssue> issues)
    {
        var result = Load(path);
        issues.AddRange(result.Issues.Select(i => i with { Message = $"{Path.GetFileName(path)} : {i.Message}" }));
        return result.Preset;
    }

    /// <summary>Refuse un preset Linux dans une commande qui ne sert que Windows.</summary>
    /// <param name="preset">Preset chargé.</param>
    /// <param name="reason">Ce que la commande ne sait pas faire de Linux.</param>
    /// <param name="advice">Commande qui convient.</param>
    /// <exception cref="CliException">Preset Linux.</exception>
    public static void RequireWindows(Preset preset, string reason, string advice)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.System == PresetSystem.Linux)
        {
            throw new CliException(ExitCodes.InvalidArguments, reason, advice);
        }
    }

    /// <summary>Dossier qui contient le preset (jeton <c>{preset}</c>).</summary>
    public static string DirectoryOf(string path) => Path.GetDirectoryName(Path.GetFullPath(path)) ?? Directory.GetCurrentDirectory();
}
