using System.Text.RegularExpressions;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.Planning;

/// <summary>
/// Un script qui écrit dans un fichier choisi par le plan crée son dossier. L'oubli ne se voit pas sur les bancs, dont les dossiers existent : il arrête une
/// construction entière.
/// </summary>
public sealed partial class ScriptFolderTests
{
    /// <summary>Scripts qui n'ont pas de dossier à créer, et pourquoi.</summary>
    private static readonly Dictionary<string, string> Existing = new(StringComparer.Ordinal)
    {
        ["Commands/RunCommand.ps1:NtlScript"] = "script du preset, lu juste avant",
        ["Execution/ScriptPrelude.ps1:NtlLogPath"] = "journal ouvert par une fonction qui crée son dossier",
        ["Installed/Library.ps1:NtlLog"] = "journal ouvert par Start-NtlLog, qui crée son dossier",
        ["Installed/Recovery.ps1:NtlList"] = "à côté du dossier de montage, créé juste avant",
        ["Languages/LangIni.ps1:NtlIni"] = "lang.ini du support, lu juste avant",
        ["Media/Usb/LinuxMenu.ps1:NtlFile"] = "menu de la clé, lu juste avant",
        ["Media/Usb/LinuxMenu.ps1:NtlSums"] = "sommes de la clé, lues juste avant",
        ["Media/Usb/RawWrite.ps1:NtlHeadFile"] = "dossier créé par la première étape de la clé",
        ["PostSetup/Common.ps1:NtlikeLogFile"] = "journal ouvert par Start-NtlikeSession, qui crée son dossier",
    };

    [Fact]
    public void AScriptCreatesTheFolderOfTheFileItWrites()
    {
        var root = PresetTestFiles.InRepo("src", "Ntlike.Core", "Templates");
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.ps1", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (Match write in Write().Matches(text))
            {
                var before = text[..write.Index];
                if (!before.Contains("CreateDirectory", StringComparison.Ordinal) && !before.Contains("New-NtlikeDirectory", StringComparison.Ordinal)
                    && !before.Contains("-ItemType Directory", StringComparison.Ordinal))
                {
                    found.Add(name + ":" + write.Groups[1].Value);
                }
            }
        }

        // Dans les deux sens : une exception devenue inutile est retirée.
        Assert.Equal(Existing.Keys.Order(StringComparer.Ordinal), found);
    }

    [GeneratedRegex(@"\[(?:System\.)?IO\.File\]::(?:WriteAll|AppendAll)\w+\(\s*\(?\$(?:script:)?(Ntl\w+)")]
    private static partial Regex Write();
}
