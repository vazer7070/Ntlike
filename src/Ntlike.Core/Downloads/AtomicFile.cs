namespace Ntlike.Core.Downloads;

/// <summary>Écriture d'un petit fichier sans risque d'en laisser une moitié.</summary>
internal static class AtomicFile
{
    public static void Write(string path, byte[] content)
    {
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
