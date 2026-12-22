using System.Globalization;
using Ntlike.Core.Serialization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Ntlike.Cli;

/// <summary>
/// Écriture des résultats : texte brut (ni balisage ni retour à la ligne automatique), JSON, et rendus Spectre qui ne
/// coupent jamais un chemin, un code ou une commande lorsque la sortie est redirigée.
/// </summary>
internal static class ConsoleOutput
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
    /// Texte à placer dans un balisage : rien n'y est interprété, ni les crochets, ni un nom entre deux-points (<c>:fog:</c>),
    /// que Spectre.Console remplacerait par un symbole.
    /// </summary>
    public static string Escape(string? text) =>
        Markup.Escape(text ?? string.Empty).Replace(":", ":[default][/]", StringComparison.Ordinal);

    /// <summary>Balisage dont les valeurs interpolées sont du texte brut (<see cref="Escape"/>).</summary>
    public static Markup Styled(FormattableString value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var arguments = value.GetArguments().Select(a => a is IFormattable ? a : Escape(a?.ToString())).ToArray();
        return new Markup(string.Format(CultureInfo.CurrentCulture, value.Format, arguments));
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
}
