using Ntlike.Core.Presets;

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

    /// <summary>Dossier qui contient le preset (jeton <c>{preset}</c>).</summary>
    public static string DirectoryOf(string path) => Path.GetDirectoryName(Path.GetFullPath(path)) ?? Directory.GetCurrentDirectory();
}
