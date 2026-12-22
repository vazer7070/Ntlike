using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Serialization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Ntlike.Cli;

/// <summary>
/// Écriture des résultats : texte brut (ni balisage ni retour à la ligne automatique), JSON, et rendus Spectre qui ne
/// coupent jamais un chemin, un code ou une commande lorsque la sortie est redirigée.
/// </summary>
internal static partial class ConsoleOutput
{
    /// <summary>Largeur de rendu quand la sortie est redirigée : une ligne logique occupe une seule ligne.</summary>
    private const int UnboundedWidth = 32_000;

    /// <summary>Écrit du texte brut, sans interprétation ni coupure.</summary>
    public static void WriteRaw(this IAnsiConsole console, string text)
    {
        ArgumentNullException.ThrowIfNull(console);
        console.Profile.Out.Writer.Write(text);
        console.Profile.Out.Writer.Flush();
    }

    /// <summary>Écrit une ligne de texte brut, sans interprétation ni coupure.</summary>
    public static void WriteRawLine(this IAnsiConsole console, string text = "")
    {
        ArgumentNullException.ThrowIfNull(console);
        console.Profile.Out.Writer.WriteLine(text);
        console.Profile.Out.Writer.Flush();
    }

    /// <summary>Écrit un objet en JSON (options <see cref="NtlikeJson"/> : camelCase, énumérations en texte, valeurs nulles omises).</summary>
    public static void WriteJson<T>(this IAnsiConsole console, T value) => console.WriteRawLine(NtlikeJson.Serialize(value));

    /// <summary>Écrit un tableau (ou un autre rendu) ; en sortie redirigée, sa largeur est celle de son contenu.</summary>
    public static void WriteFull(this IAnsiConsole console, IRenderable renderable)
    {
        ArgumentNullException.ThrowIfNull(console);
        if (console.Profile.Out.IsTerminal)
        {
            console.Write(renderable);
            return;
        }

        var width = console.Profile.Width;
        console.Profile.Width = UnboundedWidth;
        try
        {
            console.Write(renderable);
        }
        finally
        {
            console.Profile.Width = width;
        }
    }

    /// <summary>
    /// Texte dont seul le modèle est balisé (<c>[red]…[/]</c>) ; les valeurs sont écrites telles quelles. <see cref="Markup"/> ne
    /// convient pas : il remplace un nom entre deux-points (<c>:fog:</c>) par un symbole, même échappé.
    /// </summary>
    public static IRenderable Styled(FormattableString value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var paragraph = new Paragraph();
        var styles = new Stack<Style>([Style.Plain]);
        var arguments = value.GetArguments();
        var text = new StringBuilder();
        var tag = new StringBuilder();
        var inTag = false;
        foreach (var part in CompositeFormat().Split(value.Format))
        {
            if (part is ['{', not '{', ..])
            {
                (inTag ? tag : text).Append(string.Format(CultureInfo.CurrentCulture, part, arguments));
                continue;
            }

            foreach (var character in part.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal))
            {
                if (character == '[')
                {
                    Flush();
                    inTag = true;
                }
                else if (inTag && character == ']')
                {
                    inTag = false;
                    if (tag.ToString() == "/")
                    {
                        styles.Pop();
                    }
                    else
                    {
                        styles.Push(Style.Parse(tag.ToString()));
                    }

                    tag.Clear();
                }
                else
                {
                    (inTag ? tag : text).Append(character);
                }
            }
        }

        Flush();
        return paragraph;

        void Flush()
        {
            if (text.Length > 0)
            {
                paragraph.Append(text.ToString(), styles.Peek());
                text.Clear();
            }
        }
    }

    /// <summary>Écrit une ligne balisée ; les valeurs interpolées sont échappées. Aucune coupure en sortie redirigée.</summary>
    public static void WriteMarkupLine(this IAnsiConsole console, FormattableString value)
    {
        ArgumentNullException.ThrowIfNull(console);
        console.WriteFull(Styled(value));
        console.WriteRawLine();
    }

    /// <summary>Ligne « Avertissement : … ».</summary>
    public static void WriteWarning(this IAnsiConsole console, string message) =>
        console.WriteMarkupLine($"[yellow]Avertissement :[/] {message}");

    /// <summary>Ligne « Erreur : … ».</summary>
    public static void WriteError(this IAnsiConsole console, string message) =>
        console.WriteMarkupLine($"[red]Erreur :[/] {message}");

    /// <summary>Ligne d'information discrète.</summary>
    public static void WriteNote(this IAnsiConsole console, string message) => console.WriteMarkupLine($"[grey]{message}[/]");

    /// <summary>Tableau standard des commandes.</summary>
    /// <param name="columns">En-têtes (texte brut).</param>
    public static Table CreateTable(params string[] columns)
    {
        var table = new Table().Border(TableBorder.Rounded);
        foreach (var column in columns)
        {
            table.AddColumn(new TableColumn(new Text(column)));
        }

        return table;
    }

    /// <summary>Ajoute une ligne de texte brut (sans balisage) à un tableau.</summary>
    public static Table AddTextRow(this Table table, params string?[] cells)
    {
        ArgumentNullException.ThrowIfNull(table);
        table.AddRow(cells.Select(c => (IRenderable)new Text(c ?? string.Empty)).ToArray());
        return table;
    }

    /// <summary>Tableau « clé / valeur » sans en-tête.</summary>
    public static Table CreatePropertyTable()
    {
        var table = new Table().Border(TableBorder.Rounded).HideHeaders();
        table.AddColumn("Clé");
        table.AddColumn("Valeur");
        return table;
    }

    /// <summary>Emplacements <c>{0}</c> d'un modèle ; les accolades doublées restent dans le texte.</summary>
    [GeneratedRegex(@"(?<!\{)(\{[0-9][^{}]*\})")]
    private static partial Regex CompositeFormat();
}
