using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Media;

/// <summary>
/// Composition des scripts Windows PowerShell 5.1 du module : en-tête, variables <c>$Ntl…</c> (littéraux PowerShell),
/// fonctions communes (<c>Templates/Media/Common.ps1</c>) puis corps du script (<c>Templates/Media/*.ps1</c>).
/// Les scripts sont autonomes (aucun paramètre) et renvoyés avec des fins de ligne CRLF.
/// </summary>
internal static class MediaScripts
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Modèle intégré <c>Templates/Media/&lt;name&gt;</c> (fins de ligne LF).</summary>
    public static string Template(string name) =>
        Cache.GetOrAdd(name, n => EmbeddedTemplates.ReadText("Media/" + n).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n");

    /// <summary>Assemble un script : en-tête, variables, fonctions communes et corps.</summary>
    /// <param name="purpose">Objet du script (commentaire d'en-tête, français).</param>
    /// <param name="body">Nom du modèle du corps (ex. <c>ExtractIso.ps1</c>).</param>
    /// <param name="variables">Variables définies avant le corps (nom sans <c>$</c>).</param>
    public static PowerShellAction Create(string description, string purpose, string body, params (string Name, object? Value)[] variables)
    {
        var builder = new StringBuilder();
        builder.Append("# NTLike : ").Append(OneLine(purpose)).Append('\n');
        builder.Append("# ").Append(OneLine(EmbeddedTemplates.ReadText("Common/GeneratedHeader.txt"))).Append('\n');
        builder.Append("#requires -Version 5.1\n");
        builder.Append("$ErrorActionPreference = 'Stop'\n");
        builder.Append("$ProgressPreference = 'SilentlyContinue'\n\n");
        foreach (var (name, value) in variables)
        {
            builder.Append('$').Append(name).Append(" = ").Append(Value(value)).Append('\n');
        }

        builder.Append('\n').Append(Template("Common.ps1")).Append('\n').Append(Template(body));
        return new PowerShellAction(ToCrLf(builder.ToString())) { Description = description };
    }

    /// <summary>Littéral PowerShell entre apostrophes (apostrophes, y compris typographiques, doublées).</summary>
    public static string Literal(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder(value.Length + 2).Append('\'');
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                builder.Append(c);
            }

            builder.Append(c);
        }

        return builder.Append('\'').ToString();
    }

    /// <summary>
    /// Valeur PowerShell : <c>$null</c>, <c>$true</c>/<c>$false</c>, entier, chaîne, tableau <c>@(…)</c>,
    /// ou objet <c>[pscustomobject]@{…}</c> (<see cref="PsObject"/>).
    /// </summary>
    public static string Value(object? value) => value switch
    {
        null => "$null",
        bool b => b ? "$true" : "$false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        string s => Literal(s),
        PsObject o => "[pscustomobject]@{ " + string.Join("; ", o.Properties.Select(p => p.Name + " = " + Value(p.Value))) + " }",
        System.Collections.IEnumerable items => ArrayValue(items.Cast<object?>().ToList()),
        _ => throw new ArgumentException($"Type de valeur PowerShell non pris en charge : {value.GetType().Name}", nameof(value)),
    };

    /// <summary>Normalise les fins de ligne en CRLF.</summary>
    public static string ToCrLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);

    private static string ArrayValue(IReadOnlyList<object?> items)
    {
        if (items.Count == 0)
        {
            return "@()";
        }

        if (items.Any(i => i is PsObject))
        {
            // Un objet par ligne : lisible dans l'aperçu et le script exporté.
            return "@(\n" + string.Join(",\n", items.Select(i => "    " + Value(i))) + "\n)";
        }

        return "@(" + string.Join(", ", items.Select(Value)) + ")";
    }

    private static string OneLine(string text) =>
        text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
}

/// <summary>Objet PowerShell <c>[pscustomobject]</c> à propriétés ordonnées (valeurs : voir <see cref="MediaScripts.Value"/>).</summary>
internal sealed class PsObject
{
    public PsObject(params (string Name, object? Value)[] properties)
    {
        Properties = properties;
    }

    public IReadOnlyList<(string Name, object? Value)> Properties { get; }
}
