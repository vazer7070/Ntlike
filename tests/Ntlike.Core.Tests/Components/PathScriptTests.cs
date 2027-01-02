using System.Globalization;
using Ntlike.Core.Components;
using Ntlike.Core.Components.System;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;

namespace Ntlike.Core.Tests.Components;

/// <summary>Retrait de fichiers d'un Windows installé : sa racine est celle d'un disque, pas un dossier.</summary>
public sealed class PathScriptTests
{
    /// <summary>« C: » sans séparateur est le dossier courant du disque : un élément du même nom y serait retiré, et celui de la racine jamais.</summary>
    [PowerShellFact]
    public void TheRootOfADrive_IsNotItsCurrentFolder()
    {
        // Pas le dossier temporaire : Windows en donne quelquefois le nom court, qu'un motif ne retrouve pas.
        var root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "racine-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var drive = Path.GetPathRoot(root)!;
            var target = Path.Combine(root, "Jeu");
            var relative = Path.GetRelativePath(drive, target);
            var current = Path.Combine(root, "ici");
            var other = Path.Combine(current, relative);
            foreach (var folder in new[] { target, other })
            {
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(folder).FullName, "jeu.exe"), "x");
            }

            var run = PwshRunner.Run($"""
                $ErrorActionPreference = 'Stop'
                {RemovalPatterns.PowerShellFunctions}
                {SystemScripts.Template("Common.ps1")}
                $patterns = @('{relative.Replace('/', '\\')}'); $protected = @(); $services = @(); $system = ''; $mount = '{drive}'
                Set-Location -LiteralPath '{current}'
                {SystemScripts.Template("Paths.ps1")}
                """);

            Assert.True(run.Succeeded, run.Output);
            Assert.False(Directory.Exists(target), run.Output);
            Assert.True(File.Exists(Path.Combine(other, "jeu.exe")), run.Output);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Séparateur final ôté d'un chemin dans un modèle, et ce qui empêche d'y prendre « C: » pour la racine du disque.</summary>
    private static readonly Dictionary<string, string> Trimmed = new(StringComparer.Ordinal)
    {
        ["Additions/AppendVariables.ps1:1"] = "compare deux entrées de PATH",
        ["Additions/NetworkDrives.ps1:2"] = "chemins de partages",
        ["Components/Paths.ps1:1"] = "sauf à la racine d'un disque",
        ["Deployment/Fog-PrepareCapture.ps1:1"] = "séparateur remis aussitôt",
        ["Deployment/Pxe-WdsBoot.ps1:3"] = "comparaison, longueur, et dossier de WDS que le texte complète toujours",
        ["Dism/CheckMounted.ps1:2"] = "compare deux dossiers de montage",
        ["Installed/Languages.ps1:1"] = "chemin avec des espaces : jamais une racine",
        ["Installed/Repair.ps1:1"] = "sauf à la racine d'un disque",
        ["Linux/export.ps1:1"] = "débuts de chemins remplacés dans un texte",
        ["PostSetup/Conditions.ps1:1"] = "clé du registre",
        ["PostSetup/Restart.ps1:1"] = "séparateur remis aussitôt",
        ["Registry/MergeOemFolder.ps1:1"] = "seul le nom du dossier est lu",
        ["Trials/Find-Secrets.ps1:1"] = "début d'une expression qui ajoute le séparateur",
    };

    [Fact]
    public void ATrimmedPath_IsNeverADriveAlone()
    {
        var root = PresetTestFiles.InRepo("src", "Ntlike.Core", "Templates");
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.ps1", SearchOption.AllDirectories))
        {
            var lines = File.ReadLines(file).Count(l => l.Contains(@".TrimEnd('\'", StringComparison.Ordinal));
            if (lines > 0)
            {
                found.Add(Path.GetRelativePath(root, file).Replace('\\', '/') + ":" + lines.ToString(CultureInfo.InvariantCulture));
            }
        }

        // Dans les deux sens : une exception devenue inutile est retirée.
        Assert.Equal(Trimmed.Keys.Order(StringComparer.Ordinal), found);
    }
}
