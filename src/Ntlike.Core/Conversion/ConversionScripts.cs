using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Conversion;

/// <summary>Scripts Windows PowerShell 5.1 des conversions : variables, fonctions communes, puis corps (<c>Templates/Conversion</c>).</summary>
internal sealed class ConversionScripts(IToolLocator tools, WorkspaceLayout layout, string state)
{
    /// <summary>Fonctions reprises : celles de DISM ou celles du support, jamais les deux (elles ont des noms communs).</summary>
    public enum Library
    {
        Dism,
        Media,
    }

    public PowerShellAction Create(string description, Library library, string body, params (string Name, object? Value)[] variables) =>
        Compose(description, library, [Template("Conversion/" + body)], variables);

    /// <summary>Script du disque virtuel amorçable, sur l'image d'une source ouverte.</summary>
    public PowerShellAction CreateDisk(string description, int source, string image, string? pattern, params (string Name, object? Value)[] variables) =>
        Compose(
            description,
            Library.Media,
            [
                "$NtlImage = Resolve-NtlikeSource -Number $NtlSource -Path $NtlImageName\nif ($NtlPatternName) { $NtlSwmPattern = Resolve-NtlikeSource -Number $NtlSource -Path $NtlPatternName } else { $NtlSwmPattern = $null }\n",
                Template("Media/CreateVirtualDisk.ps1"),
            ],
            [("NtlSource", source), ("NtlImageName", image), ("NtlPatternName", pattern), .. variables]) with { OutputKind = ProcessOutputKind.Dism };

    private PowerShellAction Compose(string description, Library library, IReadOnlyList<string> bodies, IReadOnlyList<(string Name, object? Value)> variables)
    {
        var builder = new StringBuilder();
        builder.Append("# NTLike : ").Append(description.ReplaceLineEndings(" ")).Append('\n');
        builder.Append("#requires -Version 5.1\n$ErrorActionPreference = 'Stop'\n$ProgressPreference = 'SilentlyContinue'\n\n");
        Set("NtlState", state);
        Set("NtlDism", tools.DismPath);
        Set("NtlDismLog", layout.DismLogFile);
        Set("NtlReg", tools.RegPath);
        foreach (var (name, value) in variables)
        {
            Set(name, value);
        }

        if (bodies.Any(b => b.Contains("Add-NtlikeWimType", StringComparison.Ordinal)))
        {
            // Pas d'ici-chaîne : elle ferait encoder tout le script exporté.
            Set("NtlWimSource", Template("Conversion/WimContainer.cs"));
        }

        builder.Append('\n').Append(Template(library == Library.Dism ? "Dism/Common.ps1" : "Media/Common.ps1")).Append('\n').Append(Template("Conversion/Common.ps1"));
        if (bodies.Any(b => b.Contains("-NtlikeOriginal", StringComparison.Ordinal) || b.Contains("-NtlikeResult", StringComparison.Ordinal)))
        {
            builder.Append('\n').Append(Template("Conversion/Aside.ps1"));
        }

        foreach (var body in bodies)
        {
            builder.Append('\n').Append(body);
        }

        return new PowerShellAction(MediaScripts.ToCrLf(builder.ToString()))
        {
            Description = description,
            OutputKind = library == Library.Dism ? ProcessOutputKind.Dism : ProcessOutputKind.Plain,
        };

        void Set(string name, object? value) => builder.Append('$').Append(name).Append(" = ").Append(MediaScripts.Value(value)).Append('\n');
    }

    private static string Template(string name) =>
        EmbeddedTemplates.ReadText(name).TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
}
