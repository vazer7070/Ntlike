using Ntlike.Core.Execution;
using Ntlike.Core.Planning;

namespace Ntlike.App.Tests.ViewModels.Registry;

/// <summary>Système de fichiers qui refuse toute écriture (dossier protégé).</summary>
internal sealed class ReadOnlyFileSystem : IFileSystem
{
    public bool FileExists(string path) => false;

    public bool DirectoryExists(string path) => false;

    public void CreateDirectory(string path) => throw Denied(path);

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => throw Denied(path);

    public string ReadAllText(string path) => throw new FileNotFoundException(path);

    public void Copy(string source, string destination, bool recurse, bool overwrite) => throw Denied(destination);

    public void Delete(string path, bool recurse) => throw Denied(path);

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => [];

    private static UnauthorizedAccessException Denied(string path) => new($"Accès refusé : {path}");
}
