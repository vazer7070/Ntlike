using System.Xml;

namespace Ntlike.Core.Utilities;

/// <summary>Profondeur d'un XML venu d'ailleurs : ses éléments se parcourent par appels emboîtés, que la pile du programme limite.</summary>
internal static class XmlDepth
{
    /// <summary>Niveaux acceptés ; aucun fichier de Windows n'en a plus d'une quinzaine.</summary>
    public const int Maximum = 256;

    /// <summary>Vrai si aucun élément n'est plus profond que <see cref="Maximum"/>. À appeler avant de construire le document.</summary>
    /// <exception cref="XmlException">XML mal formé.</exception>
    public static bool IsAccepted(string text, XmlReaderSettings settings)
    {
        using var reader = XmlReader.Create(new StringReader(text), settings);
        while (reader.Read())
        {
            if (reader.Depth > Maximum)
            {
                return false;
            }
        }

        return true;
    }
}
