using System.Text.Json.Nodes;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Le JSON que les essais écrivent et lisent est celui de Windows PowerShell 5.1 (<see cref="WindowsPowerShellJson"/>).</summary>
public sealed class WindowsPowerShellJsonTests
{
    /// <summary>Une ligne par forme : son nom, une tabulation, son JSON.</summary>
    private const string Forms = """
        [Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture
        function Get-Nothing { }
        function Get-Null { $null }
        function Get-Two { 1; 2 }
        function Get-Block { , @(1, 2) }
        function Get-Whole { Write-Output -NoEnumerate @(1, 2) }
        function Get-Given { param($Value, [switch]$Flag) @{ value = $Value; flag = $Flag; asBool = [bool]$Flag } }
        $nothing = Get-Nothing
        $whole = Get-Whole
        $file = Join-Path ([IO.Path]::GetTempPath()) ('ntlike-json-' + [guid]::NewGuid().ToString('N') + '.txt')
        [IO.File]::WriteAllText($file, "un`ndeux`n")
        $forms = [ordered]@{
            'muette' = { @{ v = Get-Nothing } }
            'nulle' = { @{ v = Get-Null } }
            'muette entre parenthèses' = { @{ v = (Get-Nothing) } }
            'si sans sinon' = { @{ v = $(if ($false) { 1 }) } }
            'si nu' = { @{ v = if ($false) { 1 } } }
            'variable muette' = { @{ v = $nothing } }
            'filtre vide' = { @{ v = (1..3 | Where-Object { $_ -gt 5 }) } }
            'premier de rien' = { @{ v = @(Get-Nothing)[0] } }
            'propriété absente' = { $o = $null; @{ v = $o.rien } }
            'texte de rien' = { @{ v = [string](Get-Nothing) } }
            'objet' = { [pscustomobject]@{ v = Get-Nothing } }
            'objet trié' = { [pscustomobject][ordered]@{ b = Get-Nothing; a = 1 } }
            'affectation' = { $o = [pscustomobject]@{ v = 1 }; $o.v = Get-Nothing; $o }
            'paramètre' = { Get-Given -Value (Get-Nothing) }
            'commutateur' = { Get-Given -Flag }
            'tableau de rien' = { @{ v = @(Get-Nothing) } }
            'deux' = { @{ v = Get-Two } }
            'bloc' = { @{ v = Get-Block } }
            'entier' = { @{ v = Get-Whole } }
            'entier gardé' = { @{ v = $whole } }
            'entier recopié' = { @{ v = @($whole) } }
            'New-Object' = { @{ v = New-Object object[] 2 } }
            'conversion' = { @{ v = [string[]]@('a') } }
            'liste' = { $l = New-Object 'System.Collections.Generic.List[string]'; $l.Add('a'); @{ v = $l; n = $l.ToArray() } }
            'ArrayList' = { $l = New-Object System.Collections.ArrayList; $null = $l.Add('a'); @{ v = $l } }
            'triés' = { @{ v = @(3, 1 | Sort-Object) } }
            'lignes' = { @{ v = @(Get-Content -LiteralPath $file | ForEach-Object { $_.Trim() }) } }
            'texte entier' = { @{ v = [IO.File]::ReadAllText($file) } }
            'date' = { @{ v = [datetime]::SpecifyKind([datetime]'2027-01-01', 'Utc') } }
            'énumération' = { @{ v = [DayOfWeek]::Friday } }
            'nombres' = { @{ v = @(1, 5000000000, 1.5, [decimal]2.25, [byte]7) } }
            'textes' = { @{ v = @([char]'a', [guid]'3f2504e0-4f89-11d3-9a0c-0305e82c3301', [version]'1.2', "é <&>'`t") } }
            'profondeur' = { @{ a = @{ b = @{ c = @{ d = 1 } } } } }
            'tableau profond' = { @{ a = @{ b = @{ c = @(1, 2) } } } }
            'aller et retour' = { ConvertFrom-Json '{"v":[1,2],"n":1.5,"d":"2027-01-01T00:00:00Z","o":{},"x":[],"z":null}' }
            'tableau relu' = { @{ v = ConvertFrom-Json '[1,2]' } }
        }
        foreach ($name in $forms.Keys) { "$name`t" + (ConvertTo-Json -InputObject (& $forms[$name]) -Compress) }
        "ligne de fichier`t" + (((ConvertFrom-Json (ConvertTo-Json @{ v = (Get-Content -LiteralPath $file)[0] } -Depth 1 -Compress)).v.PSObject.Properties | ForEach-Object { '"' + $_.Name + '"' } | Sort-Object) -join ',' -replace '^(.*)$', '[$1]')
        "types`t" + ((ConvertFrom-Json '{"i":1,"l":5000000000,"d":1.5,"e":1e3,"t":"2027-01-01T00:00:00Z","a":[1],"x":[],"s":"\/Date(0)\/"}').PSObject.Properties | ForEach-Object { $_.Value.GetType().Name } | ConvertTo-Json -Compress)
        "tableau d'un bloc`t" + @(ConvertFrom-Json '[1,2]').Count
        "de chaque ligne`t" + @('{"a":1}', '{"a":2}' | ConvertFrom-Json).Count
        "d'un seul document`t" + @('{"a":', '2}' | ConvertFrom-Json).a
        "par le tube`t" + (1, 2 | ConvertTo-Json -Compress)
        "clé non textuelle`t" + $(try { ConvertTo-Json @{ 1 = 2 } -Compress -ErrorAction Stop } catch { '"refusée"' })
        "commentaire`t" + $(try { ConvertFrom-Json "{ /* non */ }" -ErrorAction Stop | Out-Null; '"lu"' } catch { '"refusé"' })
        Remove-Item -LiteralPath $file

        """;

    [UnixPowerShellFact]
    public void Scripts_see_the_json_of_windows_powershell()
    {
        Assert.Null(WindowsPowerShellJson.Problem);
        var run = PowerShellRunner.Run(Forms);

        Assert.True(run.ExitCode == 0 && run.StandardError.Length == 0, run.StandardError + run.StandardOutput);
        var forms = Read(run.StandardOutput);
        Assert.Equal("""{"v":{}}""", forms["muette"]);
        Assert.Equal("""{"v":null}""", forms["nulle"]);
        Assert.Equal("""{"v":{"value":[1,2],"Count":2}}""", forms["entier"]);
        Assert.Equal("""{"v":"\/Date(1798761600000)\/"}""", forms["date"]);
        Assert.Equal("1", forms["tableau d'un bloc"]);
        Assert.Equal("""["Int32","Int64","Decimal","Double","String","Object[]","Object[]","DateTime"]""", forms["types"]);
    }

    /// <summary>L'imitation vaut ce que vaut cette comparaison : les mêmes formes, écrites et lues par le vrai Windows PowerShell 5.1.</summary>
    [WindowsFact]
    public void The_imitation_writes_what_windows_powershell_writes()
    {
        if (PowerShellEngine.Desktop is null || PowerShellEngine.Seven is null)
        {
            return;
        }

        var real = PowerShellRunner.RunWindowsPowerShell(Forms);
        var imitated = PowerShellRunner.RunSeven(Forms, new Dictionary<string, string> { ["PSModulePath"] = WindowsPowerShellJson.ModulePath() });

        Assert.True(real.StandardError.Length == 0, real.StandardError);
        Assert.True(imitated.StandardError.Length == 0, imitated.StandardError);
        var expected = Read(real.StandardOutput);
        Assert.Equal(expected.Keys, Read(imitated.StandardOutput).Keys);
        Assert.Equal(expected.Select(f => f.Key + " : " + Normal(f.Value)), Read(imitated.StandardOutput).Select(f => f.Key + " : " + Normal(f.Value)));
    }

    private static Dictionary<string, string> Read(string output) => output
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.Split('\t', 2))
        .ToDictionary(l => l[0], l => l[1]);

    /// <summary>L'ordre des clés d'une table simple est celui de ses empreintes : PowerShell 7 le change à chaque lancement.</summary>
    private static string Normal(string json) => Sorted(JsonNode.Parse(json))?.ToJsonString() ?? "null";

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        _ => node?.DeepClone(),
    };
}
