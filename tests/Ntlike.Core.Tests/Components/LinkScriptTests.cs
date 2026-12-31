using Ntlike.Core.Catalog;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Components;

/// <summary>Jonctions et liens symboliques d'un vrai Windows : suivis, un retrait supprimerait des fichiers hors de son dossier.</summary>
public sealed class LinkScriptTests
{
    /// <summary>PowerShell 4.0 n'a pas la propriété <c>LinkType</c> : la réponse vient de l'étiquette du fichier.</summary>
    [Fact]
    public void Links_AreKnownByTheirTag()
    {
        if (!ScriptChecks.WindowsPowerShellAvailable)
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("ntlike-liens-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "cible")).FullName, "compta.txt"), "à garder");
            var run = PowerShellRunner.RunWindowsPowerShell(EmbeddedTemplates.ReadText("Components/Common.ps1") + $$"""

                $root = '{{root}}'
                cmd.exe /c mklink /J "$root\jonction" "$root\cible" | Out-Null
                cmd.exe /c mklink /D "$root\lien" "$root\cible" | Out-Null
                cmd.exe /c mklink "$root\lien.txt" "$root\cible\compta.txt" | Out-Null
                foreach ($item in @(Get-ChildItem -LiteralPath $root -Force) + @(Get-Item -LiteralPath "$root\cible\compta.txt")) {
                    Write-Host ($item.Name + ' = ' + (Test-NtlLink $item))
                }
                """);

            Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
            var lines = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.Equal(["cible = False", "compta.txt = False", "jonction = True", "lien = True", "lien.txt = True"], lines.Order(StringComparer.Ordinal));
        }
        finally
        {
            // Les liens d'abord : ils partent sans leur cible.
            foreach (var link in new DirectoryInfo(root).EnumerateFileSystemInfos().Where(i => i.LinkTarget is not null).ToList())
            {
                link.Delete();
            }

            Directory.Delete(root, recursive: true);
        }
    }
}
