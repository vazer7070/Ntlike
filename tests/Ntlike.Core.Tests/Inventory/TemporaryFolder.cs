namespace Ntlike.Core.Tests.Inventory;

/// <summary>Dossier temporaire supprimé à la fin du test ; échoue si un fichier y est encore ouvert sous Windows.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ntlike-inventory-").FullName;

    /// <summary>Chemin complet d'un élément désigné comme dans une image (séparateur <c>\</c>).</summary>
    public string this[string relativePath] => System.IO.Path.Combine([Path, .. relativePath.Split('\\')]);

    public string Write(string relativePath, byte[] content)
    {
        var path = this[relativePath];
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    public string Write(string relativePath, string content) => Write(relativePath, System.Text.Encoding.UTF8.GetBytes(content));

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
