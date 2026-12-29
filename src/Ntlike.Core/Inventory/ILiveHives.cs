namespace Ntlike.Core.Inventory;

/// <summary>Ruches du Windows démarré, que Windows tient ouvertes : l'inventaire en lit une copie.</summary>
public interface ILiveHives
{
    /// <summary>Copie d'une ruche (<c>Windows\System32\config\SOFTWARE</c>) ; null si le fichier de l'image se lit lui-même.</summary>
    string? Find(string imageRoot, string relativePath);
}
