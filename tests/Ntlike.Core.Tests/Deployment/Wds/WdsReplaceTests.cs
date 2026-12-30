using System.Text.RegularExpressions;
using Ntlike.Core.Deployment;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Deployment.Wds;

/// <summary>Remplacer une image de WDS : l'ancienne reste servie tant que la nouvelle n'est pas entrée. Scripts exécutés par <c>pwsh</c>, WDS simulé.</summary>
public sealed class WdsReplaceTests
{
    /// <summary>Magasin d'images de WDS ; NTL_FAIL est le nom de fichier que l'import refuse.</summary>
    private const string Server = """
        $script:store = @([pscustomobject]@{ ImageName = 'Ancienne'; FileName = '@@FILE@@'; Architecture = 'X64' })
        function Say { param([string]$Text) [Console]::Out.WriteLine($Text) }
        function Get-Service { return [pscustomobject]@{ Status = 'Running' } }
        function Import-Module { }
        function Get-CimInstance { return [pscustomobject]@{ BuildNumber = '20348' } }
        function Get-WdsInstallImageGroup { return 'NTLike' }
        function Get-WdsInstallImage { param($ImageGroup, $FileName, $ErrorAction) return $script:store | Where-Object { -not $FileName -or $_.FileName -eq $FileName } }
        function Get-WdsBootImage { param($ErrorAction) return $script:store }
        function Add-Image { param($Path, $NewImageName, $NewFileName)
            if ($script:store | Where-Object { $_.FileName -eq $NewFileName }) { throw "nom déjà pris : $NewFileName" }
            if ($env:NTL_FAIL -eq $NewFileName) { throw 'espace disque insuffisant' }
            $script:store += [pscustomobject]@{ ImageName = $NewImageName; FileName = $NewFileName; Architecture = 'X64' } }
        function Import-WdsInstallImage { param($Path, $ImageGroup, $ImageName, $NewImageName, $NewFileName, $NewDescription, $UnattendFile) Add-Image $Path $NewImageName $NewFileName }
        function Import-WdsBootImage { param($Path, $NewImageName, $NewFileName, $NewDescription) Add-Image $Path $NewImageName $NewFileName }
        function Remove-WdsInstallImage { param($ImageGroup, $ImageName, $FileName) Say "RETRAIT|$FileName"; $script:store = @($script:store | Where-Object { $_.FileName -ne $FileName }) }
        function Remove-WdsBootImage { param($ImageName, $Architecture, $FileName) Say "RETRAIT|$FileName"; $script:store = @($script:store | Where-Object { $_.FileName -ne $FileName }) }

        """;

    [Theory]
    [InlineData(@"WDS\Import-NtlikeInstallImage.ps1", false)]
    [InlineData(@"WDS\Import-NtlikeInstallImage.ps1", true)]
    [InlineData(@"WDS\Import-NtlikeBootImage.ps1", false)]
    [InlineData(@"WDS\Import-NtlikeBootImage.ps1", true)]
    public void The_served_image_stays_until_the_new_one_is_in(string name, bool fails)
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        var script = DeploymentPlanner.CreateArtifacts(Deploy.Global(Deploy.Preset(p => (p.Deployment.Wds.Enabled, p.Deployment.Wds.ImportBootImage) = (true, true))))
            .ToList().OutputFile(name).Content;
        var file = Regex.Match(script, @"\[string\]\$FileName = '([^']+)'").Groups[1].Value;
        var added = Path.GetFileNameWithoutExtension(file) + "-nouveau.wim";
        using var directory = new TempDirectory();
        new TestWim().Image("Professional", "10.0.26200.1").Save(directory.Combine("image.wim"));
        File.WriteAllText(directory.Combine("wds.ps1"), script, new System.Text.UTF8Encoding(true));
        var run = ScriptRuntime.Run(Server.Replace("@@FILE@@", file, StringComparison.Ordinal) + $$"""
            $env:NTL_FAIL = '{{(fails ? added : "")}}'
            $code = 0
            try { . '{{directory.Combine("wds.ps1")}}' -ImagePath '{{directory.Combine("image.wim")}}' -Replace } catch { Say "ERREUR|$($_.Exception.Message)"; $code = 4 }
            foreach ($image in $script:store) { Say "SERVIE|$($image.ImageName)|$($image.FileName)" }
            exit $code
            """, directory, []);

        var lines = run.Output.Split('\n', StringSplitOptions.TrimEntries).Where(l => l.Contains('|', StringComparison.Ordinal)).ToList();
        if (fails)
        {
            Assert.Equal(["ERREUR|espace disque insuffisant", $"SERVIE|Ancienne|{file}"], lines);
            Assert.Equal(4, run.ExitCode);
            return;
        }

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.Equal([$"RETRAIT|{file}", $"RETRAIT|{added}"], lines[..2]);
        Assert.EndsWith("|" + file, Assert.Single(lines[2..]), StringComparison.Ordinal);
        Assert.DoesNotContain("nouvelle", lines[^1], StringComparison.Ordinal);
    }
}
