using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Files;

/// <summary>
/// Scripts Windows PowerShell 5.1 exécutés sur l'ordinateur de construction pour modifier une image montée : en-tête,
/// variables (littéraux sûrs), puis un ou plusieurs modèles de <c>Templates/</c>.
/// </summary>
internal static class ImageScripts
{
    /// <summary>Fonctions communes : droits, écriture binaire, jeu de contrôle actif.</summary>
    public const string CommonTemplate = "Files/Common.ps1";

    /// <summary>Action PowerShell formée des variables et du modèle indiqués.</summary>
    public static PowerShellAction Create(string description, string template, params (string Name, object? Value)[] variables) =>
        new(Build(template, variables)) { Description = description };

    /// <summary>Texte du script (CRLF).</summary>
    public static string Build(string template, params (string Name, object? Value)[] variables)
    {
        var builder = new StringBuilder("$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n");
        foreach (var (name, value) in variables)
        {
            builder.Append('$').Append(name).Append(" = ").Append(MediaScripts.Value(value)).Append('\n');
        }

        builder.Append('\n').Append(Read(CommonTemplate)).Append('\n').Append(Read(template));
        return MediaScripts.ToCrLf(builder.ToString());
    }

    private static string Read(string template) => EmbeddedTemplates.ReadText(template).ReplaceLineEndings("\n").TrimEnd() + "\n";
}
