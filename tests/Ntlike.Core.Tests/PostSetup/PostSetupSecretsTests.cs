using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;
using static Ntlike.Core.Tests.PostSetup.PostSetupTestHelpers;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Aucun secret ne reste sur le poste : copies du fichier de réponses, ouverture de session automatique, extraits et contrôle
/// final. Le tableau est dans <c>docs/dev/modules/g-postsetup.md</c>.
/// </summary>
public class PostSetupSecretsTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";

    private static readonly string Encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Secret + "Password"));

    /// <summary>Emplacements où Windows garde ou cherche un fichier de réponses.</summary>
    private static readonly string[] Places =
    [
        @"windows\Panther\unattend.xml",
        @"windows\Panther\unattend-original.xml",
        @"windows\Panther\Unattend\unattend.xml",
        @"windows\Panther\UnattendGC\copie.xml",
        @"windows\System32\Sysprep\unattend.xml",
        @"windows\System32\Sysprep\Panther\ancien.xml",
        @"drive\$WINDOWS.~BT\Sources\Panther\unattend.xml",
        @"drive\unattend.xml",
        @"drive\autounattend.xml",
        @"ailleurs\reponses.xml",
    ];

    // ----- Extraits -----

    [Theory]
    [InlineData("$a = 'Pa55'", "$a = $script:NtlikeHookSecrets[0]")]
    [InlineData("$a = 'Pa55'; $b = \"dit 'Pa55'\" # 'Pa55'", "$a = $script:NtlikeHookSecrets[0]; $b = \"dit 'Pa55'\" # 'Pa55'")]
    [InlineData("f -Value 'Pa55' -Other 'l''autre'", "f -Value $script:NtlikeHookSecrets[0] -Other $script:NtlikeHookSecrets[1]")]
    [InlineData("<# 'Pa55' #>'Pa55'", "<# 'Pa55' #>$script:NtlikeHookSecrets[0]")]
    [InlineData("$t = @'\r\n'Pa55'\r\n'@\r\n'Pa55'", "$t = @'\r\n'Pa55'\r\n'@\r\n$script:NtlikeHookSecrets[0]")]
    [InlineData("$a = 'xPa55'", "$a = 'xPa55'")]
    [InlineData("\"a`\"'Pa55'\" + 'Pa55'", "\"a`\"'Pa55'\" + $script:NtlikeHookSecrets[0]")]
    public void HookSecrets_ReplacesOnlyWholeLiterals(string code, string expected)
    {
        var (text, values) = HookSecrets.Extract(code, ["Pa55", "l'autre", string.Empty]);

        Assert.Equal(expected, text);
        Assert.Equal(expected.Contains("NtlikeHookSecrets", StringComparison.Ordinal), values.Count > 0);
    }

    /// <summary>
    /// Le texte de l'extrait, que PowerShell peut journaliser (événement 4104), ne contient pas le secret ; l'extrait le reçoit
    /// pourtant intact, et rien n'en reste ensuite.
    /// </summary>
    [Theory]
    [InlineData("Pa55-Ntlike-Secret-7419")]
    [InlineData("l'été \"$env:TEMP\" `n é€")]
    [InlineData("2024-01-31T10:00:00")]
    [InlineData("’quote‘")]
    public void Hook_ReceivesItsSecretFromAFileNextToIt(string secret)
    {
        var context = Context(NewPreset(p => (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false)));
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Jonction",
            PowerShell = "$received = " + PowerShellLiteral.Quote(secret) + "\n[System.IO.File]::WriteAllText((Join-Path $TestRoot 'received'), [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($received)))",
            ContainsSecret = true,
            Secrets = [secret],
        });
        var preview = PostSetupPlanner.Preview(context, includeSensitiveContent: true);
        var hook = Assert.Single(preview.Files, f => f.FileName.StartsWith("Hook-", StringComparison.Ordinal) && f.FileName.EndsWith(".ps1", StringComparison.Ordinal));
        var values = Assert.Single(preview.Files, f => f.FileName == hook.FileName + ".secrets");
        Assert.True(hook.Sensitive && values.Sensitive);
        Assert.DoesNotContain(PowerShellLiteral.Quote(secret), hook.Content);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), values.Content);
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = new PostSetupSandbox(context);
        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.Equal(secret, Encoding.UTF8.GetString(Convert.FromBase64String(File.ReadAllText(Path.Combine(sandbox.Root, "received")))));
        Assert.False(Directory.Exists(sandbox.Payload("Scripts", "Secrets")));
        Assert.Equal(["received"], sandbox.FilesContaining(secret));
        Assert.Contains("Contrôle des secrets : aucun ne reste aux emplacements connus.", sandbox.Log());
    }

    /// <summary>
    /// Une stratégie peut faire écrire dans un journal ce que reçoit chaque applet de commande (événement 4103) : aucun secret n'y passe,
    /// ni celui d'un extrait et du processus qu'il lance, ni celui d'un logiciel. Les fonctions de NTLike, hors module, ne sont pas
    /// journalisées.
    /// </summary>
    [Fact]
    public void Secrets_NeverGoThroughACmdlet()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = NewPreset(p =>
        {
            (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Exe, Source = @"D:\Installers\outil.exe", Arguments = "-NoLogo -NoProfile -Command", SecretArguments = SecretValue.FromPlain("\"exit ('" + Secret + "'.Length - 23)\"") });
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Seul", Kind = SoftwareKind.Exe, Source = @"D:\Installers\outil.exe", SecretArguments = SecretValue.FromPlain("-NoLogo -NoProfile -Command \"exit ('" + Secret + "'.Length - 23)\"") });
        });
        var context = Context(preset);
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = "Extrait",
            PowerShell = "$password = '" + Secret + "'\n$null = Invoke-NtlikeProcess -FilePath (Get-NtlikePowerShellPath) -ArgumentList ('-NoLogo -NoProfile -Command \"exit (''' + $password + '''.Length - 23)\"')",
            ContainsSecret = true,
            Secrets = [Secret],
        });
        using var sandbox = new PostSetupSandbox(context, """
            function Get-NtlikeSoftwareFile { param([hashtable]$Item) return (Get-NtlikePowerShellPath) }
            [System.Diagnostics.Trace]::AutoFlush = $true
            Set-TraceSource -Name ParameterBinding -Option All -FilePath (Join-Path $TestRoot 'bindings.txt')
            """);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var bindings = File.ReadAllLines(Path.Combine(sandbox.Root, "bindings.txt"));
        Assert.Contains(bindings, l => l.Contains(Secret, StringComparison.Ordinal));
        Assert.Contains(bindings, l => l.EndsWith("[ForEach-Object]", StringComparison.Ordinal));
        Assert.All(ReceivedBy(bindings, Secret), command => Assert.Contains("-Ntlike", command, StringComparison.Ordinal));
        Assert.All(sandbox.AllLogs(), l => Assert.DoesNotContain(Secret, l));
        Assert.DoesNotContain(Secret, run.StandardOutput + run.StandardError);
    }

    [Fact]
    public void CertificatePassword_BecomesASecureStringWithoutACmdlet()
    {
        var certificates = EmbeddedTemplates.ReadText("Additions/Hooks/Certificates.ps1");

        Assert.Contains("[System.Net.NetworkCredential]::new('', $ntlItem.Password).SecurePassword", certificates);
        Assert.DoesNotContain("ConvertTo-SecureString", certificates);
    }

    /// <summary>Le mot de passe de l'ouverture automatique est lu et écrit dans le Registre par .NET seulement.</summary>
    [Fact]
    public void LogonPassword_IsWrittenWithoutACmdlet()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = "Write-Output 'ok'" }))).FileContent(PostSetupPaths.PostSetupScriptName);
        foreach (var name in new[] { "Set-NtlikeLogonValue", "Get-NtlikeLogonValue", "Get-NtlikeRegistryValue" })
        {
            var start = IndexOf(script, "function " + name + " {");
            var body = script[start..script.IndexOf("\r\n}\r\n", start, StringComparison.Ordinal)];
            Assert.DoesNotMatch("(New|Set|Get)-Item|ForEach-Object|Where-Object|Out-", body);
        }
    }

    /// <summary>Applets et fonctions avancées qui ont reçu le secret, d'après la trace « ParameterBinding » de PowerShell.</summary>
    private static IEnumerable<string> ReceivedBy(IReadOnlyList<string> bindings, string secret)
    {
        static int Level(string line) => line.Length - line[(line.IndexOf(" : ", StringComparison.Ordinal) + 3)..].TrimStart().Length;
        for (var i = 0; i < bindings.Count; i++)
        {
            if (!bindings[i].Contains(secret, StringComparison.Ordinal))
            {
                continue;
            }

            // L'en-tête d'une applet précède ses paramètres, moins décalé qu'eux ; une fonction simple n'en a pas.
            var header = Enumerable.Range(0, i).Reverse()
                .Where(j => bindings[j].Contains(" : ", StringComparison.Ordinal) && Level(bindings[j]) < Level(bindings[i]))
                .Select(j => Regex.Match(bindings[j], @"BIND (NAMED|POSITIONAL|PIPELINE|cmd).*\[([\w-]+)\]$"))
                .FirstOrDefault();
            if (header is { Success: true })
            {
                yield return header.Groups[2].Value;
            }
        }
    }

    // ----- Scripts personnalisés -----

    /// <summary>
    /// Un script sensible d'une phase d'ouverture de session reste dans <c>Scripts\Custom</c> après la phase système : le contrôle le
    /// nomme. FirstLogon.ps1 refait le contrôle une fois ses scripts exécutés ; celui de chaque utilisateur reste, et il le dit.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SecretScripts_OfTheSessionsAreToldWhileTheyStay(bool everyUser)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var preset = NewPreset(p =>
        {
            (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Système", Content = "$null = '" + Secret + "'", ContainsSecret = true });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Session", Content = "$null = '" + Secret + "'", ContainsSecret = true, Phase = PostSetupPhase.FirstLogon });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Ordinaire", Content = "$null = 1", Phase = PostSetupPhase.EveryUserFirstLogon });
            if (everyUser)
            {
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Chacun", Content = "$null = '" + Secret + "'", ContainsSecret = true, Phase = PostSetupPhase.EveryUserFirstLogon });
            }
        });
        using var sandbox = new PostSetupSandbox(Context(preset), "function Test-NtlikeElevated { return $true }");

        Assert.Equal(0, sandbox.Run().ExitCode);

        var expected = everyUser ? new[] { "02-session.ps1", "04-chacun.ps1" } : ["02-session.ps1"];
        Assert.Equal(expected, Told(sandbox.Log()));

        Assert.Equal(0, sandbox.Run(PostSetupPaths.FirstLogonScriptName).ExitCode);

        Assert.Equal(expected.Skip(1), Told(sandbox.Log("FirstLogon")));
        Assert.Equal(everyUser ? 1 : 0, sandbox.FilesContaining(Secret).Count);
        Assert.Equal(!everyUser, sandbox.Log("FirstLogon").Contains("Contrôle des secrets : aucun ne reste aux emplacements connus.", StringComparison.Ordinal));

        static IEnumerable<string> Told(string log) =>
            log.Split('\n').Where(l => l.Contains("Secret encore présent : ", StringComparison.Ordinal)).Select(l => Path.GetFileName(l.Trim().Replace('\\', '/')));
    }

    // ----- Fichiers de réponses -----

    /// <summary>
    /// Personne n'ouvre de session : les commandes de la première session restent, mais aucun mot de passe. Elle s'ouvre
    /// ensuite : tout part, et le secret LSA de l'ouverture automatique aussi.
    /// </summary>
    [Fact]
    public void AnswerFiles_LoseTheirPasswordsWithoutWaitingForALogon()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: true));

        // Pendant SetupComplete.cmd, Windows n'a pas fini : rien n'est touché.
        sandbox.SetSetup("windeploy", "1");
        var first = sandbox.Run();
        Assert.True(first.ExitCode == 0, first.StandardOutput + first.StandardError);
        Assert.Equal(Places.Length, sandbox.FilesContaining(Encoded).Count);

        // Démarrage suivant, sans session : la tâche de report efface les mots de passe.
        sandbox.SetSetup("windeploy", null);
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("AutoLogonCount", "1");
        File.WriteAllText(Path.Combine(sandbox.Root, "lsa-DefaultPassword"), "x");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.Empty(sandbox.FilesContaining(Encoded));
        Assert.Empty(sandbox.FilesContaining(Secret));
        Assert.All(Places, p =>
        {
            var document = XDocument.Load(sandbox.Computer(p));
            Assert.Equal(["*SENSITIVE*DATA*DELETED*", "*SENSITIVE*DATA*DELETED*", "*SENSITIVE*DATA*DELETED*", "*SENSITIVE*DATA*DELETED*"], document.Descendants().Where(e => e.Name.LocalName is "Password" or "AdministratorPassword" or "OfflineAdministratorPassword").Select(e => e.Value));
            Assert.Equal("cmd.exe /c echo ok", document.Descendants(Ns + "CommandLine").Single().Value);
            Assert.Equal("Testeur", document.Descendants(Ns + "Username").Single().Value);
        });
        Assert.True(File.Exists(Path.Combine(sandbox.Root, "lsa-DefaultPassword")));

        // La session s'est ouverte, la dernière automatique : les fichiers partent, puis le mot de passe de Windows.
        File.WriteAllText(Path.Combine(sandbox.Root, "session"), "x");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.All(Places, p => Assert.False(File.Exists(sandbox.Computer(p)), p));
        Assert.False(File.Exists(Path.Combine(sandbox.Root, "setup", "UnattendFile")));
        Assert.Contains("sera supprimé après la dernière", sandbox.Log("Deferred"));
        Assert.True(File.Exists(Path.Combine(sandbox.Root, "lsa-DefaultPassword")));

        sandbox.SetWinlogon("AutoAdminLogon", "0");
        sandbox.SetWinlogon("AutoLogonCount", "0");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.False(File.Exists(Path.Combine(sandbox.Root, "lsa-DefaultPassword")));
        Assert.Contains("Contrôle des secrets : aucun ne reste aux emplacements connus.", sandbox.Log("Deferred"));
        Assert.Contains("TACHE SUPPRIMEE", sandbox.Log("Deferred"));
    }

    /// <summary>Un fichier illisible est gardé et signalé, avant comme après l'essai suivant ; ni son contenu, ni sa valeur ne sont écrits.</summary>
    [Fact]
    public void AnswerFiles_ThatCannotBeReadAreToldByTheirPlace()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: true), keep: true);
        var broken = sandbox.Computer(@"windows\Panther\unattend.xml", "<unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><Password>" + Secret);

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        var log = sandbox.Log();
        Assert.Contains(broken + " (illisible)", log);
        Assert.Equal(Places.Length, log.Split("Secret encore présent : ").Length - 1);
        Assert.All(sandbox.AllLogs(), l => Assert.DoesNotContain(Secret, l));
        Assert.All(sandbox.AllLogs(), l => Assert.DoesNotContain(Encoded, l));
    }

    /// <summary>« Garder les fichiers de réponses » : ils restent tels quels, et le journal le dit.</summary>
    [Fact]
    public void AnswerFiles_KeptByTheAdministratorAreLeftAlone()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: false), keep: true);

        Assert.Equal(0, sandbox.Run().ExitCode);

        Assert.Equal(Places.Length, sandbox.FilesContaining(Encoded).Count);
        Assert.Equal(Places.Length, sandbox.Log().Split("Secret encore présent : ").Length - 1);
    }

    /// <summary>Avant l'OOBE, Windows doit encore lire son fichier de réponses : il part ensuite.</summary>
    [Fact]
    public void AnswerFiles_StayUntilTheEndOfTheInstallation()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: false, command: false), configure: p => p.PostSetup.Launch = PostSetupLaunch.BeforeOobe);
        sandbox.SetSetup("SystemSetupInProgress", "1");

        Assert.Equal(0, sandbox.Run(trigger: "PreOobe").ExitCode);
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.Equal(Places.Length, sandbox.FilesContaining(Encoded).Count);

        sandbox.SetSetup("SystemSetupInProgress", "0");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.All(Places, p => Assert.False(File.Exists(sandbox.Computer(p)), p));
        Assert.Empty(sandbox.FilesContaining(Encoded));
    }

    /// <summary>
    /// Une phase coupée entre deux étapes garde les secrets des étapes restantes, et rien d'autre ; après la reprise, plus aucun.
    /// </summary>
    [Fact]
    public void InterruptedPhase_LeavesNoSecretOnceResumed()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var context = Context(NewPreset(p =>
        {
            (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Sensible", Content = "$null = '" + Secret + "'", ContainsSecret = true });
        }));
        foreach (var (label, order) in new[] { ("Un", 1), ("Deux", 2) })
        {
            context.Contributions.SetupCompleteHooks.Add(new PostSetupHook { Label = label, Order = order, PowerShell = "$null = '" + Secret + label + "'", ContainsSecret = true, Secrets = [Secret + label] });
        }

        using var sandbox = new PostSetupSandbox(context, """
            $progress = ${function:Save-NtlikeProgress}
            function Save-NtlikeProgress {
                param([int]$Running = 0, [int]$Tries = 1)
                & $progress -Running $Running -Tries $Tries
                $path = Join-Path $TestRoot 'cut'
                if (($script:NtlikeDoneSteps.Count -eq 2) -and (-not [System.IO.File]::Exists($path))) { [System.IO.File]::WriteAllText($path, 'x'); [Environment]::Exit(99) }
            }
            """);

        Assert.Equal(99, sandbox.Run().ExitCode);
        Assert.Empty(sandbox.FilesContaining(Secret + "Un"));
        Assert.NotEmpty(sandbox.FilesContaining(Secret + "Deux"));

        Assert.Equal(0, sandbox.Run(resume: true).ExitCode);
        Assert.Empty(sandbox.FilesContaining(Secret));
    }

    [Theory]
    [InlineData("1", null, true)]
    [InlineData("1", "0", false)]
    [InlineData("0", null, false)]
    public void LogonPassword_IsRemovedUnlessTheAutomaticLogonNeverEnds(string active, string? count, bool kept)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: false, command: false));
        sandbox.SetWinlogon("AutoAdminLogon", active);
        sandbox.SetWinlogon("AutoLogonCount", count);
        sandbox.SetWinlogon("DefaultPassword", Secret);
        File.WriteAllText(Path.Combine(sandbox.Root, "lsa-DefaultPassword"), "x");

        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);

        Assert.Equal(kept, sandbox.Winlogon("DefaultPassword") is not null);
        Assert.Equal(kept, File.Exists(Path.Combine(sandbox.Root, "lsa-DefaultPassword")));
        Assert.Equal(kept, sandbox.Log("Deferred").Contains(@"Secret encore présent : HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon!DefaultPassword", StringComparison.Ordinal));
        Assert.All(sandbox.AllLogs(), l => Assert.DoesNotContain(Secret, l));
    }

    private static PostSetupSandbox WithAnswerFiles(string content, bool keep = false, Action<Preset>? configure = null)
    {
        var preset = NewPreset(p =>
        {
            p.Unattend.Enabled = true;
            (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, !keep);
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = "Write-Output 'ok'" });
            configure?.Invoke(p);
        });
        var sandbox = new PostSetupSandbox(Context(preset), """
            function Register-NtlikeDeferredTask { }
            function Unregister-NtlikeDeferredTask { Write-NtlikeLog -Message 'TACHE SUPPRIMEE' }
            function Test-NtlikeLogonSince { param([long]$SinceTicks) return [System.IO.File]::Exists((Join-Path $TestRoot 'session')) }
            """);
        foreach (var place in Places)
        {
            sandbox.Computer(place, content);
        }

        // Fichier d'un autre programme dans Panther : il ne nous concerne pas.
        sandbox.Computer(@"windows\Panther\autre.xml", "<autre><Password>" + "sans rapport" + "</Password></autre>");
        sandbox.SetSetup("UnattendFile", sandbox.Computer(@"ailleurs\reponses.xml"));
        return sandbox;
    }

    private static string AnswerFile(bool autoLogon, bool command = true) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="offlineServicing">
            <component name="Microsoft-Windows-Shell-Setup">
              <OfflineUserAccounts><OfflineAdministratorPassword><Value>{Encoded}</Value><PlainText>false</PlainText></OfflineAdministratorPassword></OfflineUserAccounts>
            </component>
          </settings>
          <settings pass="oobeSystem">
            <component name="Microsoft-Windows-Shell-Setup">
              <UserAccounts>
                <AdministratorPassword><Value>{Encoded}</Value><PlainText>false</PlainText></AdministratorPassword>
                <LocalAccounts><LocalAccount><Name>Testeur</Name><Password><Value>{Encoded}</Value><PlainText>false</PlainText></Password></LocalAccount></LocalAccounts>
              </UserAccounts>
              {(autoLogon ? $"<AutoLogon><Username>Testeur</Username><Password><Value>{Encoded}</Value><PlainText>false</PlainText></Password><LogonCount>1</LogonCount></AutoLogon>" : string.Empty)}
              {(command ? "<FirstLogonCommands><SynchronousCommand><Order>1</Order><CommandLine>cmd.exe /c echo ok</CommandLine></SynchronousCommand></FirstLogonCommands>" : string.Empty)}
            </component>
          </settings>
        </unattend>
        """;
}
