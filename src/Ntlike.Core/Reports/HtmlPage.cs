using System.Text;

namespace Ntlike.Core.Reports;

/// <summary>Page HTML autonome des rapports : ni script, ni fichier extérieur ; détails repliés à l'écran, dépliés à l'impression.</summary>
internal sealed class HtmlPage
{
    private const string Style = """
        :root{color-scheme:light}
        body{font:15px/1.45 "Segoe UI",system-ui,sans-serif;color:#1b1f24;background:#fff;max-width:68rem;margin:2rem auto;padding:0 1.5rem}
        header{display:flex;gap:1rem;align-items:center;justify-content:space-between}
        h1{font-size:1.7rem;margin:0}h2{font-size:1.05rem;margin:1.8rem 0 .4rem}
        .state{margin:0;padding:.25rem .8rem;border-radius:1rem;background:#eceff3;white-space:nowrap}
        .state.ok{background:#dff3e4;color:#14532d}.state.warn{background:#fdf0cd;color:#6b4500}.state.bad{background:#fde2e1;color:#8c1d18}
        .figures{display:flex;flex-wrap:wrap;gap:.6rem;margin:1.2rem 0}
        .figures div{border:1px solid #d5dae1;border-radius:.4rem;padding:.5rem .9rem}
        dt{font-size:.8rem;color:#57606a}dd{margin:0;font-size:1.15rem;font-weight:600}
        .error{border-left:4px solid #c62828;padding:.4rem .8rem;background:#fdf3f2;white-space:pre-line}
        table{border-collapse:collapse;width:100%}
        th{text-align:left;font-weight:600;font-size:.8rem;color:#57606a}
        th,td{padding:.28rem .7rem .28rem 0;border-bottom:1px solid #e6e9ed;vertical-align:top;overflow-wrap:anywhere}
        th,td:first-child{overflow-wrap:normal}
        code{font:.82rem Consolas,ui-monospace,monospace}
        table+details{margin-top:1.4rem}details{border-top:1px solid #d5dae1;padding:.5rem 0}details:last-of-type{border-bottom:1px solid #d5dae1}
        summary{cursor:pointer;font-weight:600}summary span{font-weight:400;color:#57606a;margin-left:.6rem}
        .ok{color:#17663a}.warn{color:#8a5a00}.bad{color:#b3261e;font-weight:600}
        .ok,.warn,.bad{white-space:nowrap}
        .bar{display:inline-block;height:.55em;background:#7aa7d9;margin-right:.5em;border-radius:2px}
        footer{margin-top:1.5rem;color:#57606a;font-size:.85rem}
        @media print{body{margin:0;max-width:none;font-size:11px}details::details-content{content-visibility:visible;height:auto}tr{break-inside:avoid}}
        """;

    private readonly StringBuilder _body = new();

    public HtmlPage(string title) => Title = title;

    public string Title { get; }

    public static string Text(string? text) => Encode(text ?? string.Empty).ReplaceLineEndings("<br>");

    /// <summary>Les accents restent lisibles dans le fichier (UTF-8).</summary>
    public static string Encode(string text) =>
        new StringBuilder(text).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").ToString();

    public void Line(string html) => _body.Append(html).Append('\n');

    /// <summary>Tableau sous un titre ; rien s'il est vide.</summary>
    public void Table(string title, IReadOnlyList<string> headers, IEnumerable<string[]> rows)
    {
        if (Rows(headers, rows) is { } table)
        {
            Line(title.Length > 0 ? $"<h2>{Text(title)}</h2>\n{table}" : table);
        }
    }

    /// <summary>Tableau replié ; rien s'il est vide.</summary>
    public void Details(string title, string note, IReadOnlyList<string> headers, IEnumerable<string[]> rows, bool isOpen = false)
    {
        if (Rows(headers, rows) is { } table)
        {
            Line($"<details{(isOpen ? " open" : string.Empty)}><summary>{Text(title)}<span>{note}</span></summary>\n{table}</details>");
        }
    }

    /// <summary>Une colonne sans contenu n'est pas montrée.</summary>
    private static string? Rows(IReadOnlyList<string> headers, IEnumerable<string[]> rows)
    {
        var all = rows.ToList();
        var shown = Enumerable.Range(0, headers.Count).Where(i => all.Any(r => i < r.Length && r[i].Length > 0)).ToList();
        if (shown.Count == 0)
        {
            return null;
        }

        var table = new StringBuilder("<table>");
        if (shown.Any(i => headers[i].Length > 0))
        {
            table.Append("<thead><tr>").AppendJoin(string.Empty, shown.Select(i => $"<th>{Text(headers[i])}</th>")).Append("</tr></thead>");
        }

        foreach (var row in all)
        {
            table.Append("<tr>").AppendJoin(string.Empty, shown.Select(i => $"<td>{(i < row.Length ? row[i] : string.Empty)}</td>")).Append("</tr>\n");
        }

        return table.Append("</table>").ToString();
    }

    public override string ToString() =>
        $"<!DOCTYPE html>\n<html lang=\"fr\">\n<head>\n<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width\">\n<title>{Text(Title)}</title>\n<style>\n{Style}\n</style>\n</head>\n<body>\n{_body}</body>\n</html>\n";
}
