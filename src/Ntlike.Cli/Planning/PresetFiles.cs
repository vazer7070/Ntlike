using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Cli.Planning;

/// <summary>Lecture des fichiers preset demandés sur la ligne de commande.</summary>
internal static class PresetFiles
{
    /// <summary>Charge un preset ; un fichier introuvable est une erreur d'argument, un contenu illisible une erreur de validation.</summary>
    /// <exception cref="CliException">Fichier introuvable.</exception>
    /// <exception cref="PresetFormatException">Contenu illisible.</exception>
    public static PresetLoadResult Load(string path)
    {
        try
        {
            return PresetSerializer.LoadFile(path);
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
