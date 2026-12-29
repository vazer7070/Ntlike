using Ntlike.Core.Planning;

namespace Ntlike.Core.Execution;

/// <summary>
/// Système de fichiers d'un ordinateur Linux : le moteur écrit ses chemins au format Windows (<c>\home\admin\NTLike\Temp</c>), qui
/// désigneraient ici un fichier du dossier courant dont le nom contient des barres obliques inverses.
/// </summary>
public sealed class LocalPathFileSystem(IFileSystem inner) : IFileSystem
{
    /// <summary>Système de fichiers de cet ordinateur.</summary>
    public static IFileSystem ForThisComputer() => OperatingSystem.IsWindows() ? new PhysicalFileSystem() : new LocalPathFileSystem(new PhysicalFileSystem());

    /// <summary>Chemin d'un plan sous la forme de cet ordinateur.</summary>
    public static string PathForThisComputer(string path) => OperatingSystem.IsWindows() ? path : Local(path);

    public bool FileExists(string path) => inner.FileExists(Local(path));

    public bool DirectoryExists(string path) => inner.DirectoryExists(Local(path));

    public void CreateDirectory(string path) => inner.CreateDirectory(Local(path));

    public void WriteAllText(string path, string content, TextFileEncoding encoding) => inner.WriteAllText(Local(path), content, encoding);

    public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(Local(path), content);

    public string ReadAllText(string path) => inner.ReadAllText(Local(path));

    public void Copy(string source, string destination, bool recurse, bool overwrite) => inner.Copy(Local(source), Local(destination), recurse, overwrite);

    public void Delete(string path, bool recurse) => inner.Delete(Local(path), recurse);

    public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => inner.EnumerateFiles(Local(directory), searchPattern, recurse);

    public bool IsLink(string path) => inner.IsLink(Local(path));

    public string? DeleteLinks(string directory) => inner.DeleteLinks(Local(directory));

    public IDisposable? TryLock(string path) => inner.TryLock(Local(path));

    public string? RestrictDirectory(string path, bool contents) => inner.RestrictDirectory(Local(path), contents);

    public IDisposable WriteHeldText(string path, string content, TextFileEncoding encoding) => inner.WriteHeldText(Local(path), content, encoding);

    public VolumeSpace? GetVolumeSpace(string path) => inner.GetVolumeSpace(Local(path));

    public void WriteDurable(string path, string content) => inner.WriteDurable(Local(path), content);

    public FileStamp? GetStamp(string path) => inner.GetStamp(Local(path));

    public void FlushVolume(string path) => inner.FlushVolume(Local(path));

    public Stream? OpenRead(string path) => inner.OpenRead(Local(path));

    private static string Local(string path) => path.Replace('\\', '/');
}
