using System.Globalization;
using System.Text;
using System.Text.Json;
using Ntlike.Core.Catalog;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Contrôle fait dans la machine (<c>Templates/Trials/Guest.ps1</c>), avec un faux registre et une fausse recherche.</summary>
public sealed class GuestScriptTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-controle-");

    public void Dispose() => _folder.Delete(recursive: true);

    /// <summary>Les secrets sont cherchés dans ce que la construction et l'installation ont écrit, pas dans tous les fichiers de Windows.</summary>
    [UnixPowerShellTheory]
    [InlineData(-72, -72)]
    [InlineData(-1, -12)]
    [InlineData(null, null)]
    public void Secrets_AreSearchedSinceTheBuildOfTheImage(int? built, int? expected)
    {
        // Sans l'identité de la construction, rien ne dit de quand datent les fichiers de l'image : tout est lu.
        var date = built is { } hours ? new BuildIdentity("x", "x", DateTimeOffset.Now.AddHours(hours), "1").DateText : string.Empty;
        Assert.Equal(expected is { } since ? DateTime.UtcNow.AddHours(since) : DateTime.MinValue, Since(date), TimeSpan.FromMinutes(3));
    }

    [UnixPowerShellFact]
    public void Secrets_AreAllSearched_WhenTheDateOfTheBuildIsNotOne() => Assert.Equal(DateTime.MinValue, Since("hier"));

    private DateTime Since(string date)
    {
        var guest = EmbeddedTemplates.ReadText("Trials/Guest.ps1").TrimStart('\uFEFF')
            .Replace(@"[Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\' + $Key, $Name, $null)", @"$(if (($Key -eq 'SOFTWARE\NTLike\Build') -and ($Name -eq 'Date')) { $env:NTL_TEST_DATE })", StringComparison.Ordinal)
            .Replace(@"($env:SystemDrive + '\')", "'/'", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_folder.FullName, "Guest.ps1"), guest, new UTF8Encoding(true));
        File.WriteAllText(
            Path.Combine(_folder.FullName, "Find-Secrets.ps1"),
            "param([hashtable]$Secrets, [datetime]$Since = [datetime]::MinValue)\n[pscustomobject]@{ Secret = [string]$Secrets.Compte; Lieu = $Since.ToUniversalTime().ToString('o'); Forme = [string]$Since.Ticks }");
        var run = PowerShellRunner.Run(
            $"$env:SystemRoot = '{_folder.FullName}'\nfunction Get-CimInstance {{ [pscustomobject]@{{ Caption = 'Windows'; Version = '10.0.26200'; InstallDate = (Get-Date) }} }}\n& '{Path.Combine(_folder.FullName, "Guest.ps1")}'",
            new Dictionary<string, string> { ["NTL_SECRET_NAME_0"] = "Compte", ["NTL_SECRET_0"] = "Cherche-55", ["NTL_TEST_DATE"] = date });
        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var line = run.StandardOutput.Split('\n').Last(l => l.StartsWith("##ntlike result ", StringComparison.Ordinal)).Trim();
        using var facts = JsonDocument.Parse(Convert.FromBase64String(line["##ntlike result ".Length..]));
        var found = facts.RootElement.GetProperty("secrets")[0];
        Assert.Equal("Cherche-55", found.GetProperty("secret").GetString());
        return found.GetProperty("form").GetString() == "0" ? DateTime.MinValue : DateTime.Parse(found.GetProperty("place").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    }
}
