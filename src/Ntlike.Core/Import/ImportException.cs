namespace Ntlike.Core.Import;

/// <summary>Fichier qui ne peut pas être importé ; le message est montré tel quel.</summary>
public sealed class ImportException : Exception
{
    public ImportException()
    {
    }

    public ImportException(string message)
        : base(message)
    {
    }

    public ImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
