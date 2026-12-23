namespace Ntlike.Core.Downloads;

/// <summary>Écriture d'un petit fichier sans risque d'en laisser une moitié.</summary>
internal static class AtomicFile
{
    /// <summary>Attentes quand un autre programme (antivirus) tient le fichier un instant : une seconde en tout.</summary>
    private static readonly int[] RetryDelays = [50, 100, 200, 300, 350];

    /// <summary>Écrit ou remplace un fichier.</summary>
    public static void Write(string path, byte[] content) => Store(path, content, temporary => Move(temporary, path));

    /// <summary>Crée un fichier ; faux s'il existe déjà, même créé à l'instant par un autre programme.</summary>
    public static bool TryCreate(string path, byte[] content)
    {
        if (!OperatingSystem.IsWindows())
        {
            return TryReserve(path, content);
        }

        try
        {
            Store(path, content, temporary => File.Move(temporary, path, overwrite: false));
            return true;
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
    }

    /// <summary>
    /// Hors de Windows, <see cref="File.Move(string, string, bool)"/> vérifie puis renomme : deux programmes y prendraient le même nom. Le
    /// fichier est donc créé vide, ce que le système n'accorde qu'une fois, puis remplacé.
    /// </summary>
    private static bool TryReserve(string path, byte[] content)
    {
        try
        {
            new FileStream(path, FileMode.CreateNew, FileAccess.Write).Dispose();
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }

        try
        {
            Write(path, content);
            return true;
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    /// <summary>Donne son nom à un fichier en remplaçant celui qui le porte.</summary>
    public static void Move(string source, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < RetryDelays.Length && File.Exists(source))
            {
                Thread.Sleep(RetryDelays[attempt]);
            }
        }
    }

    /// <summary>Chaque écriture a son fichier temporaire : deux programmes peuvent écrire la même description.</summary>
    private static void Store(string path, byte[] content, Action<string> place)
    {
        var temporary = $"{path}.{Path.GetRandomFileName()}.tmp";
        try
        {
            File.WriteAllBytes(temporary, content);
            place(temporary);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Reste sans conséquence.
        }
    }
}
