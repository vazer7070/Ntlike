namespace Ntlike.Tests.Shared;

/// <summary>Dossiers temporaires des tests.</summary>
internal static class TestFolder
{
    /// <summary>Supprime un dossier ; un fichier encore lu par un autre fil ou par un antivirus est laissé au nettoyage du système.</summary>
    public static void Delete(string path)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(path); attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
