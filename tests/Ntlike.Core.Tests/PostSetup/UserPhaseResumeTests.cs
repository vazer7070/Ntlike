using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Script de chaque utilisateur coupé par la fermeture de sa session (redémarrage final de la phase système, coupure de courant). Windows
/// ne dit pas si Active Setup le relancera : il doit reprendre dans les deux cas, et rien ne reste ensuite.
/// </summary>
public class UserPhaseResumeTests
{
    private const string Script = PostSetupPaths.UserFirstLogonScriptName;

    private const string RunValue = "NTLikeUserFirstLogonResume";

    /// <summary>Horodatage de construction de <see cref="Context"/>.</summary>
    private const string Stamp = "20261201-100000";

    private const string Marker = "UserFirstLogon-" + Stamp + ".done";

    /// <summary>« Cut » ferme la session une seule fois à cet endroit : ni bloc finally, ni journal.</summary>
    private const string Cut = """
        function Cut {
            $path = Join-Path $TestRoot 'cut'
            if ([System.IO.File]::Exists($path)) { return }
            [System.IO.File]::WriteAllText($path, 'x')
            [Environment]::Exit(99)
        }
        function Get-WinEvent { [CmdletBinding()] param($FilterHashtable, $MaxEvents, [switch]$Oldest) throw 'Aucun événement' }

        """;

    /// <summary>La phase système travaille encore : la session est coupée pendant l'attente.</summary>
    private const string CutWhileWaiting = Cut + "function Start-Sleep { param([int]$Seconds, [int]$Milliseconds) if ($Seconds -ge 5) { Cut } }";

    /// <summary>Le premier script du preset a commencé : la session est coupée.</summary>
    private const string CutInAScript = Cut + "$TestScriptItem = ${function:Invoke-NtlikeScriptItem}; function Invoke-NtlikeScriptItem { param([hashtable]$Item) Cut; & $TestScriptItem -Item $Item }";

    private const string CutInTheSecondScript = Cut + "$TestScriptItem = ${function:Invoke-NtlikeScriptItem}; function Invoke-NtlikeScriptItem { param([hashtable]$Item) if ($Item.Key -like '02-*') { Cut }; & $TestScriptItem -Item $Item }";

    private const string CutBeforeTheHook = Cut + "$TestStep = ${function:Invoke-NtlikeStepBlock}; function Invoke-NtlikeStepBlock { param([scriptblock]$Block, [switch]$Sensitive) if ($script:NtlikeCurrentStep.Name -like '*Classes') { Cut }; & $TestStep -Block $Block -Sensitive:$Sensitive }";

    private const string CutAfterTheMarker = Cut + "$TestMark = ${function:Set-NtlikeRunMarker}; function Set-NtlikeRunMarker { param([string]$Path) & $TestMark -Path $Path; Cut }";

    private const string CutBeforeTheValueGoes = Cut + "$TestValue = ${function:Set-NtlikeRunValue}; function Set-NtlikeRunValue { param([string]$Value) if (-not $Value) { Cut }; & $TestValue -Value $Value }";

    /// <summary>Ce qui lance le script à l'ouverture de session suivante.</summary>
    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var moment in new[] { "attente", "script", "second script", "extrait", "témoin écrit", "fin" })
            {
                foreach (var launch in new[] { "Run", "Active Setup", "les deux" })
                {
                    data.Add(moment, launch);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ClosedSession_LosesNothingWhateverStartsTheScriptAgain(string moment, string launch)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(moment switch
        {
            "attente" => CutWhileWaiting,
            "script" => CutInAScript,
            "second script" => CutInTheSecondScript,
            "extrait" => CutBeforeTheHook,
            "témoin écrit" => CutAfterTheMarker,
            _ => CutBeforeTheValueGoes,
        });

        // La tâche de lancement de la phase système est en place tant que celle-ci n'est pas finie.
        if (moment == "attente")
        {
            File.Delete(sandbox.Payload("State", "PostSetup.done"));
        }

        Assert.Equal(99, sandbox.Run(Script, user: "testeur").ExitCode);
        Assert.Equal([RunValue], sandbox.RunValues("testeur"));
        SystemPhaseDone(sandbox);

        var runs = Logon(sandbox, launch);

        Assert.All(runs, r => Assert.True(r.ExitCode == 0, r.StandardOutput + r.StandardError));
        Assert.Equal(["01-un.ps1", "02-deux.ps1", "classes"], Calls(sandbox, "testeur"));
        Assert.Empty(sandbox.RunValues("testeur"));
        Assert.Equal([Marker], Files(sandbox, "testeur"));

        // L'avancement est effacé juste avant que le résultat soit écrit : coupée entre les deux, la phase est finie sans résultat.
        List<(string Name, string Status)> expected = moment == "fin"
            ? []
            : [("Attente de la fin de l'installation", "Succeeded"), ("Script 01 : Un", "Succeeded"), ("Script 02 : Deux", "Succeeded"), ("Extrait (fin) : Classes", "Succeeded"), ("Redémarrage", "Succeeded")];
        Assert.Equal(expected, Results(sandbox));

        // Une ouverture de session de plus ne refait rien, et n'efface pas le résultat que lit le rapport de l'ordinateur.
        Assert.Equal(0, sandbox.Run(Script, user: "testeur").ExitCode);
        Assert.Equal(3, Calls(sandbox, "testeur").Count);
        Assert.Equal(expected, Results(sandbox));
    }

    /// <summary>Un mois plus tard, sans phase système : la reprise est armée pendant le script, puis plus rien ne reste. Chaque compte a la sienne.</summary>
    [Fact]
    public void EachAccount_HasItsOwnProgress()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(CutInTheSecondScript);
        Assert.Equal(99, sandbox.Run(Script, user: "testeur").ExitCode);

        Assert.Equal(0, sandbox.Run(Script, user: "visiteur").ExitCode);

        Assert.Equal(["01-un.ps1", "02-deux.ps1", "classes"], Calls(sandbox, "visiteur"));
        Assert.Empty(sandbox.RunValues("visiteur"));
        Assert.Equal([Marker], Files(sandbox, "visiteur"));
        Assert.Equal(["01-un.ps1"], Calls(sandbox, "testeur"));
        Assert.Equal([RunValue], sandbox.RunValues("testeur"));
        Assert.False(Directory.Exists(sandbox.Payload("State")) && Directory.EnumerateFiles(sandbox.Payload("State"), "UserFirstLogon*").Any(), "L'avancement d'un utilisateur ne va pas dans le dossier commun.");

        Assert.Equal(0, sandbox.Run(Script, resume: true, user: "testeur").ExitCode);
        Assert.Equal(["01-un.ps1", "02-deux.ps1", "classes"], Calls(sandbox, "testeur"));
        Assert.Empty(sandbox.RunValues("testeur"));
    }

    /// <summary>La phase est finie, mais une valeur Run ou un avancement illisible est resté : tout part, sans rien refaire.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void FinishedPhase_RemovesWhatCouldStartItAgain(bool resume, bool progress)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = Create(Cut);
        Assert.Equal(0, sandbox.Run(Script, user: "testeur").ExitCode);
        sandbox.AddRunValue("testeur", RunValue);
        if (progress)
        {
            File.WriteAllText(Path.Combine(sandbox.Root, "localappdata-testeur", "NTLike", "UserFirstLogon.resume.json"), "{");
        }

        Assert.Equal(0, sandbox.Run(Script, resume, user: "testeur").ExitCode);

        Assert.Equal(3, Calls(sandbox, "testeur").Count);
        Assert.Empty(sandbox.RunValues("testeur"));
        Assert.Equal([Marker], Files(sandbox, "testeur"));
        Assert.Equal(5, sandbox.Steps("UserFirstLogon").Count);
    }

    /// <summary>
    /// La session peut être fermée par quelqu'un d'autre : redémarrage d'une autre phase de NTLike ou d'un autre compte, fermeture sans
    /// redémarrage. Le script coupé recommence alors. S'il a demandé lui-même le redémarrage, il n'est pas rejoué, comme dans les autres phases.
    /// </summary>
    [Theory]
    [InlineData("", "", true)]
    [InlineData("NTLike: redemarrage apres la post-installation", @"AUTORITE NT\Système", true)]
    [InlineData("NTLike: redemarrage pendant la post-installation", @"PC-01\testeur", true)]
    [InlineData("Maintenance", @"PC-01\Administrateur", true)]
    [InlineData("", @"PC-01\testeur", false)]
    public void CutScript_StartsAgainUnlessItRestartedTheComputer(string comment, string account, bool again)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var events = account.Length == 0 ? "throw 'Aucun événement'" : $$"""
            if ($FilterHashtable.Id -ne 1074) { throw 'Aucun événement' }
                $values = @('C:\Windows\System32\shutdown.exe (PC-01)', 'PC-01', 'x', '0x800000ff', 'Redémarrer', '{{comment}}', '{{account}}')
                return [pscustomobject]@{ ProviderName = 'User32'; Properties = @($values | ForEach-Object { [pscustomobject]@{ Value = $_ } }) }
            """;
        using var sandbox = Create(CutInAScript.Replace("throw 'Aucun événement'", events, StringComparison.Ordinal) + "\r\nfunction Get-NtlikeCurrentUser { return 'PC-01\\testeur' }");
        Assert.Equal(99, sandbox.Run(Script, user: "testeur").ExitCode);

        var run = sandbox.Run(Script, resume: true, user: "testeur");

        Assert.Equal(again ? 0 : 1, run.ExitCode);
        Assert.Equal(again ? ["01-un.ps1", "02-deux.ps1", "classes"] : ["02-deux.ps1", "classes"], Calls(sandbox, "testeur"));
        Assert.Empty(sandbox.RunValues("testeur"));
    }

    /// <summary>La valeur Run est celle du compte, même pour un administrateur élevé, et tient dans les 260 caractères que Windows accepte.</summary>
    [Fact]
    public void RunValue_IsShortEnoughAndNamesItsScript()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var restart = EmbeddedTemplates.ReadText("PostSetup/Restart.ps1").ReplaceLineEndings("\n");
        var run = PowerShellRunner.Run("""
            function Get-NtlikeProgressPath { }

            """ + restart[restart.IndexOf("function Get-NtlikeResumeTaskName", StringComparison.Ordinal)..restart.IndexOf("function Start-NtlikeResumeTask", StringComparison.Ordinal)] + """

            function Test-NtlikeElevated { return $true }
            function Test-Path { param($LiteralPath) return $true }
            function New-ItemProperty { param($LiteralPath, $Name, $Value, $PropertyType, [switch]$Force) Write-Host "$LiteralPath|$Name|$Value|$PropertyType" }
            function Join-Path { param($Path, $ChildPath) return "$Path\$ChildPath" }
            $env:SystemRoot = 'C:\WINDOWS'
            $NtlikeRoot = 'C:\WINDOWS\Setup\NTLike'
            $script:NtlikeContext = 'User'
            $script:NtlikeScriptName = 'UserFirstLogon'
            Register-NtlikeResume
            """);

        var parts = run.StandardOutput.Trim().Split('|');
        Assert.True(parts.Length == 4, run.StandardOutput + run.StandardError);
        Assert.Equal((@"HKCU:\Software\Microsoft\Windows\CurrentVersion\Run", RunValue, "String"), (parts[0], parts[1], parts[3]));
        Assert.StartsWith("\"C:\\WINDOWS\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" ", parts[2], StringComparison.Ordinal);
        Assert.EndsWith(" -File \"C:\\WINDOWS\\Setup\\NTLike\\Scripts\\UserFirstLogon.ps1\" -Resume", parts[2], StringComparison.Ordinal);
        Assert.InRange(parts[2].Length, 1, 259);
    }

    /// <summary>Ouverture de session : Active Setup, puis les valeurs Run du compte, ou les deux ensemble.</summary>
    private static List<PowerShellRun> Logon(PostSetupSandbox sandbox, string launch) => launch switch
    {
        "Run" => [sandbox.Run(Script, resume: true, user: "testeur")],
        "Active Setup" => [sandbox.Run(Script, user: "testeur")],
        _ => [.. Task.WhenAll(new[] { false, true }.Select(r => Task.Run(() => sandbox.Run(Script, resume: r, user: "testeur")))).GetAwaiter().GetResult()],
    };

    /// <summary>Preset à deux scripts et un extrait par utilisateur, sur un poste dont la phase système est finie.</summary>
    private static PostSetupSandbox Create(string doubles)
    {
        const string record = "[System.IO.File]::AppendAllText((Join-Path $env:LOCALAPPDATA 'calls.txt'), {0} + \"`n\")";
        var context = Context(NewPreset(p =>
        {
            p.PostSetup.WaitForNetwork = false;
            p.PostSetup.CleanupAnswerFiles = false;
            p.PostSetup.RebootWhenDone = true;
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Un", Phase = PostSetupPhase.EveryUserFirstLogon, Content = string.Format(System.Globalization.CultureInfo.InvariantCulture, record, "(Split-Path -Leaf $PSCommandPath)") });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Deux", Phase = PostSetupPhase.EveryUserFirstLogon, Content = string.Format(System.Globalization.CultureInfo.InvariantCulture, record, "(Split-Path -Leaf $PSCommandPath)") });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Système", Content = "$null = 1" });
        }));
        context.Contributions.UserFirstLogonHooks.Add(Hook("Classes", string.Format(System.Globalization.CultureInfo.InvariantCulture, record, "'classes'")));
        var sandbox = new PostSetupSandbox(context, doubles);
        SystemPhaseDone(sandbox);
        return sandbox;
    }

    private static void SystemPhaseDone(PostSetupSandbox sandbox)
    {
        Directory.CreateDirectory(sandbox.Payload("State"));
        File.WriteAllText(sandbox.Payload("State", "PostSetup.done"), Stamp);
    }

    private static List<(string Name, string Status)> Results(PostSetupSandbox sandbox) =>
        File.Exists(Path.Combine(sandbox.Logs, "UserFirstLogon.result.json")) ? sandbox.Steps("UserFirstLogon") : [];

    private static List<string> Calls(PostSetupSandbox sandbox, string user)
    {
        var path = Path.Combine(sandbox.Root, "localappdata-" + user, "calls.txt");
        return File.Exists(path) ? [.. File.ReadAllLines(path)] : [];
    }

    /// <summary>Ce que la phase laisse dans le profil, journaux mis à part.</summary>
    private static List<string> Files(PostSetupSandbox sandbox, string user) =>
        [.. Directory.EnumerateFiles(Path.Combine(sandbox.Root, "localappdata-" + user, "NTLike")).Select(f => Path.GetFileName(f))];
}
