using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.PostSetup;

/// <summary>
/// Fichier .reg à importer sur le poste : un script PowerShell qui contient son texte et le confie à reg.exe (un logiciel de
/// type « commande » ouvrirait la confirmation de regedit).
/// </summary>
internal static class RegFileScript
{
    public static bool IsRegFile(string path) => WinPath.GetExtension(path).Equals(".reg", StringComparison.OrdinalIgnoreCase);

    /// <summary>Script équivalent, ou null si le fichier n'est pas un .reg.</summary>
    public static ScriptItem? Create(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var content = text.Trim().ReplaceLineEndings("\r\n");
        if (!(content.StartsWith("Windows Registry Editor", StringComparison.OrdinalIgnoreCase) || content.StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase))
            || content.Contains("\r\n'@", StringComparison.Ordinal))
        {
            return null;
        }

        // L'ancien format (REGEDIT4) est lu dans la page de codes du système.
        var encoding = content.StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase) ? "Default" : "Unicode";
        return new ScriptItem
        {
            Name = WinPath.GetFileName(path),
            Kind = ScriptKind.PowerShell,
            Content = string.Join(
                "\r\n",
                "$fichier = [IO.Path]::GetTempFileName()",
                "@'",
                content,
                "",
                $"'@ | Set-Content -LiteralPath $fichier -Encoding {encoding}",
                "& reg.exe import $fichier",
                "$code = $LASTEXITCODE",
                "Remove-Item -LiteralPath $fichier",
                "exit $code",
                ""),
        };
    }
}
