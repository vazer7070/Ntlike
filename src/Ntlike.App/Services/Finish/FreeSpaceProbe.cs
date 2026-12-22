namespace Ntlike.App.Services.Finish;

/// <summary>Espace libre d'un volume (remplaçable dans les tests).</summary>
public interface IFreeSpaceProbe
{
    /// <summary>Octets libres sur le volume qui contient <paramref name="path"/> ; null si l'information n'est pas disponible.</summary>
    long? GetFreeBytes(string path);
}

/// <summary>Lecture par <see cref="DriveInfo"/> ; null hors de Windows et pour un chemin réseau.</summary>
public sealed class FreeSpaceProbe : IFreeSpaceProbe
{
    public long? GetFreeBytes(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
