using System.Text.Json;
using Ntlike.Core.Downloads;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Languages.Files;

/// <summary>Dossiers et ISO de langues déjà choisis par l'utilisateur, proposés aux presets suivants.</summary>
/// <param name="file">Fichier où ils sont gardés.</param>
public sealed class LanguageSourceMemory(string file)
{
    private const int Limit = 20;

    /// <summary>Fichier habituel, propre à l'utilisateur.</summary>
    public static string DefaultFile { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "sources-langues.json");

    /// <summary>Sources connues, la dernière utilisée en premier ; celles qui n'existent plus sont omises.</summary>
    public IReadOnlyList<string> Read() => [.. Load().Where(p => File.Exists(p) || Directory.Exists(p))];

    /// <summary>Retient une source. Un échec d'écriture est ignoré : la source sera seulement à choisir de nouveau.</summary>
    public void Remember(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var known = Load();
        if (known.Count == 0 || known[0] != path)
        {
            Save([path, .. known.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase))]);
        }
    }

    /// <summary>Oublie une source ; le fichier de l'utilisateur reste.</summary>
    /// <returns>Faux si elle n'était pas connue.</returns>
    public bool Forget(string path)
    {
        var known = Load();
        var rest = known.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rest.Count == known.Count)
        {
            return false;
        }

        Save(rest);
        return true;
    }

    private List<string> Load()
    {
        try
        {
            return File.Exists(file) ? [.. (NtlikeJson.Deserialize<List<string?>>(File.ReadAllText(file)) ?? []).OfType<string>().Where(p => p.Length > 0)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void Save(IReadOnlyList<string> paths)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            AtomicFile.Write(file, System.Text.Encoding.UTF8.GetBytes(NtlikeJson.Serialize(paths.Take(Limit).ToList())));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Profil en lecture seule : la source reste dans le preset.
        }
    }
}
