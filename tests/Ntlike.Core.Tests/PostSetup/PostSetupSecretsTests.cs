using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Catalog;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.EndToEnd;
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

        Assert.Contains("$ntlSecret.Password = $ntlItem.Password", certificates);
        Assert.DoesNotContain("-ArgumentList $ntlItem.Password", certificates);
        Assert.DoesNotContain("ConvertTo-SecureString", certificates);
    }

    /// <summary>Le mot de passe de l'ouverture automatique est lu et écrit dans le Registre par .NET seulement.</summary>
    [Fact]
    public void LogonPassword_IsWrittenWithoutACmdlet()
    {
        var script = Preview(NewPreset(p => p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = "Write-Output 'ok'" }))).FileContent(PostSetupPaths.PostSetupScriptName);
        foreach (var name in new[] { "Set-NtlikeLogonValue", "Get-NtlikeLogonValue", "Get-NtlikeRegistryValue", "Open-NtlikeRegistryKey" })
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

    // ----- Arguments secrets -----

    /// <summary>
    /// Windows PowerShell écrit toujours sa ligne de commande dans un journal : elle ne contient jamais le secret. Le script reçoit
    /// pourtant ses arguments comme avec <c>-File</c>, et rend son code de sortie.
    /// </summary>
    [Theory]
    [InlineData("-Cle {secret} -Silencieux -Mode:rapide \"deux mots\" fin", "param([string]$Cle, [string]$Mode, [switch]$Silencieux, [string]$Texte)", "$Cle|$Mode|$Silencieux|$Texte|$args", "SECRET|rapide|True|deux mots|fin")]
    [InlineData("-Silencieux:$false -c", "[CmdletBinding()]\nparam([Alias('c')][string]$Cle, [switch]$Silencieux)", "$Cle|$Silencieux", "SECRET|False")]
    [InlineData("/cle={secret} \"C:\\Mes outils\\\\\" -x \\\"a \"b\"\"c\"", "", "$($args -join '|')", "/cle=SECRET|C:\\Mes outils\\|-x|\"a|b\"c")]
    [InlineData(null, "param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Tout)", "$($Tout -join '|')", "SECRET")]
    public void SecretArguments_StayOutOfThePowerShellCommandLine(string? arguments, string parameters, string shown, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var content = parameters + "\n[System.IO.File]::WriteAllText((Join-Path $env:ProgramData ((Split-Path -Leaf $PSCommandPath) + '.txt')), [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes(\"" + shown + "\")))\n"
            + "[System.IO.File]::AppendAllText((Join-Path $env:ProgramData 'lines.txt'), [Environment]::CommandLine + \"`n\")\n";
        using var sandbox = new PostSetupSandbox(Context(NewPreset(p =>
        {
            (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
            p.PostSetup.Software.Add(new SoftwareItem { Name = "Logiciel", Kind = SoftwareKind.PowerShell, Source = @"D:\Installers\logiciel.ps1", Arguments = arguments, SecretArguments = SecretValue.FromPlain(Secret), SuccessExitCodes = [6] });
            p.PostSetup.Scripts.Add(new ScriptItem { Name = "Script", Content = content, SecretArguments = SecretValue.FromPlain(Secret) });
        })));
        sandbox.Write(@"Software\01-logiciel\logiciel.ps1", content + "exit 6\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, sandbox.Log());
        string Received(string script) => Encoding.Unicode.GetString(Convert.FromBase64String(File.ReadAllText(Path.Combine(sandbox.Root, "programdata", script + ".txt"))));
        Assert.Equal(expected.Replace("SECRET", Secret, StringComparison.Ordinal), Received("logiciel.ps1"));
        Assert.Equal(Secret, Received("01-script.ps1").Split('|').First(v => v.Length > 0));
        var lines = File.ReadAllLines(Path.Combine(sandbox.Root, "programdata", "lines.txt"));
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.DoesNotContain(Secret, l));
        Assert.Empty(sandbox.FilesContaining(Secret));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(sandbox.Root, "temp"), "ntlike-*.ps1"));
        Assert.Contains("Contrôle des secrets : aucun ne reste aux emplacements connus.", sandbox.Log());
    }

    /// <summary>
    /// Windows enregistre des lignes de commande : toujours celle de Windows PowerShell, les autres si l'audit le demande. Le contrôle
    /// final dit où est le secret, seulement s'il y est.
    /// </summary>
    [Theory]
    [InlineData(SoftwareKind.Command, "exit 0 & powershell.exe -File \"C:\\Mes outils\\x.ps1\" {secret}", false, false, true)]
    [InlineData(SoftwareKind.Command, "exit 0 & outil.exe {secret}", false, false, false)]
    [InlineData(SoftwareKind.Command, "exit 0 & outil.exe {secret}", true, true, false)]
    [InlineData(SoftwareKind.PowerShell, "{secret}", true, false, false)]
    public void SecretArguments_RecordedByWindowsAreTold(SoftwareKind kind, string arguments, bool audited, bool security, bool powerShell)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        const string spaced = "Pa55 Ntlike \"Secret\" 7419";
        using var sandbox = new PostSetupSandbox(
            Context(NewPreset(p =>
            {
                (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
                p.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = kind, Source = kind == SoftwareKind.Command ? null : @"D:\Installers\outil.ps1", Arguments = arguments, SecretArguments = SecretValue.FromPlain(spaced) });
            })),
            EventLogs + "$TestAudit = $" + (audited ? "true" : "false"));
        sandbox.Write(@"Software\01-outil\outil.ps1", "exit 0\n");

        var run = sandbox.Run();

        Assert.True(run.ExitCode == 0, sandbox.Log());
        Assert.Equal(security, sandbox.Log().Contains("Secret encore présent : Journal Sécurité (événement 4688", StringComparison.Ordinal));
        Assert.Equal(powerShell, sandbox.Log().Contains("Secret encore présent : Journal Windows PowerShell (événement 400", StringComparison.Ordinal));
        Assert.Equal(!security && !powerShell, sandbox.Log().Contains("Contrôle des secrets : aucun ne reste", StringComparison.Ordinal));
        Assert.DoesNotContain(spaced, sandbox.Log());
    }

    /// <summary>Windows note un script qu'il juge suspect sans aucune stratégie : le contrôle lit le journal, il ne devine pas.</summary>
    [Theory]
    [InlineData("01-sensible.ps1", true)]
    [InlineData("02-autre.ps1", false)]
    public void SensitiveScript_LoggedByPowerShellIsTold(string logged, bool told)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = new PostSetupSandbox(
            Context(NewPreset(p =>
            {
                (p.PostSetup.WaitForNetwork, p.PostSetup.CleanupAnswerFiles) = (false, false);
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Sensible", Content = "exit 0", ContainsSecret = true });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Autre", Content = "exit 0" });
            })),
            EventLogs);
        sandbox.SetSetup("EnableScriptBlockLogging", "1");
        var folder = logged.StartsWith("01", StringComparison.Ordinal) ? "Secrets" : "Custom";
        sandbox.Computer(@"events\Microsoft-Windows-PowerShell_Operational", "4104|" + sandbox.Payload("Scripts", folder, logged).ToUpperInvariant() + "\n");

        sandbox.Run();

        Assert.Equal(told, sandbox.Log().Contains("Secret encore présent : Journal Microsoft-Windows-PowerShell/Operational", StringComparison.Ordinal));
        Assert.Equal(!told, sandbox.Log().Contains("Contrôle des secrets : aucun ne reste", StringComparison.Ordinal));
    }

    /// <summary>Journaux de Windows du poste simulé (dossier events) : une ligne de commande y est écrite comme Windows le fait.</summary>
    private const string EventLogs = """
        $TestAudit = $false
        $TestStart = (Get-Command Start-NtlikeMaskedProcess).ScriptBlock
        function Add-TestEvent { param([string]$Log, [string]$Text) $null = [System.IO.Directory]::CreateDirectory((Join-Path $TestRoot 'events')); [System.IO.File]::AppendAllText((Join-Path $TestRoot ('events/' + $Log)), $Text + "`n") }
        function Get-NtlikeEventText {
            param([hashtable]$Filter)
            $path = Join-Path $TestRoot ('events/' + $Filter.LogName.Replace('/', '_'))
            if (-not [System.IO.File]::Exists($path)) { return }
            foreach ($line in [System.IO.File]::ReadAllLines($path)) { if ($Filter.Id -contains [int]$line.Split('|')[0]) { $line.Substring($line.IndexOf('|') + 1) } }
        }
        function Start-NtlikeMaskedProcess {
            param([string]$FilePath, [string]$ArgumentList, [string]$WorkingDirectory)
            if ($TestAudit) { Add-TestEvent 'Security' ('4688|"' + $FilePath + '" ' + $ArgumentList) }
            if ($ArgumentList -match 'powershell\.exe') { Add-TestEvent 'Windows PowerShell' ('400|HostApplication=' + $ArgumentList.Replace('"', '')) }
            elseif ($FilePath -eq (Get-NtlikePowerShellPath)) { Add-TestEvent 'Windows PowerShell' ('400|HostApplication=' + $FilePath + ' ' + $ArgumentList.Replace('"', '')) }
            if ($FilePath -like '*cmd.exe') { $FilePath = Get-NtlikePowerShellPath; $ArgumentList = '-NoProfile -Command "exit 0"' }
            & $TestStart -FilePath $FilePath -ArgumentList $ArgumentList -WorkingDirectory $WorkingDirectory
        }

        """;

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

    /// <summary>
    /// Clone d'une image capturée : sa post-installation est partie avec la machine de référence. Le script du kit de capture masque les
    /// mots de passe dès la fin de l'installation, attend la première ouverture de session, puis la dernière automatique, et rend
    /// compte. L'état de la machine de référence, resté dans l'image, ne compte pas.
    /// </summary>
    [Fact]
    public void Clone_ErasesTheSecretsOfTheCapturedImage()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithClone(AnswerFile(autoLogon: true));
        var lsa = Path.Combine(sandbox.Root, "lsa-DefaultPassword");
        sandbox.Write(@"State\Deferred.json", "{\"Attempts\":1,\"Cleanup\":\"Done\",\"CleanupSince\":1,\"LogonSeen\":1,\"Items\":[]}");
        sandbox.Write(@"State\SecretTraces.txt", "journal de la machine de référence");
        var marker = Path.Combine(sandbox.Root, "programdata", "NTLike", "State", "FirstLogon.done");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "x");

        // SetupComplete.cmd : Windows n'a pas fini.
        sandbox.SetSetup("windeploy", "1");
        Assert.Equal(PostSetupScriptGenerator.CloneWaitingExitCode, sandbox.Run(CloneName).ExitCode);
        Assert.Equal(Places.Length, sandbox.FilesContaining(Encoded).Count);

        // Tâche du premier démarrage : l'OOBE finit pendant qu'elle attend, et la session s'ouvre aussitôt.
        File.WriteAllText(lsa, "x");
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("AutoLogonCount", "1");
        Assert.Equal(PostSetupScriptGenerator.CloneWaitingExitCode, sandbox.Run(CloneName, trigger: "Startup").ExitCode);
        Assert.Empty(sandbox.FilesContaining(Encoded));
        Assert.All(Places, p => Assert.True(File.Exists(sandbox.Computer(p)), p));
        Assert.True(File.Exists(lsa));

        // Une demi-heure après l'ouverture de session, une ouverture automatique reste à faire.
        Assert.Equal(PostSetupScriptGenerator.CloneWaitingExitCode, sandbox.Run(CloneName, trigger: "Startup").ExitCode);
        Assert.All(Places, p => Assert.False(File.Exists(sandbox.Computer(p)), p));
        Assert.True(File.Exists(lsa));
        Assert.DoesNotContain("Contrôle des secrets", sandbox.Log("CloneSetup"));

        sandbox.SetWinlogon("AutoAdminLogon", "0");
        sandbox.SetWinlogon("AutoLogonCount", "0");
        Assert.Equal(0, sandbox.Run(CloneName, trigger: "Startup").ExitCode);
        Assert.False(File.Exists(lsa));
        Assert.Contains("Contrôle des secrets : aucun ne reste aux emplacements connus.", sandbox.Log("CloneSetup"));
        Assert.DoesNotContain("machine de référence", sandbox.Log("CloneSetup"));
        Assert.DoesNotContain(Secret, sandbox.AllLogs().Aggregate(string.Empty, (a, b) => a + b));
    }

    /// <summary>Sans commande de première session, tout part dès SetupComplete.cmd, ou au premier démarrage avec une clé OEM.</summary>
    [Theory]
    [InlineData("SetupComplete")]
    [InlineData("Startup")]
    public void Clone_DoesNotKeepAnAnswerFileThatNobodyReads(string trigger)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithClone(AnswerFile(autoLogon: false, command: false));
        sandbox.SetSetup("windeploy", "1");

        var run = sandbox.Run(CloneName, trigger: trigger);

        Assert.All(Places, p => Assert.False(File.Exists(sandbox.Computer(p)), p));
        Assert.True(run.ExitCode == (trigger == "Startup" ? 0 : PostSetupScriptGenerator.CloneWaitingExitCode), run.StandardOutput + run.StandardError);
        Assert.Equal(0, sandbox.Run(CloneName, trigger: "Startup").ExitCode);
    }

    /// <summary>Fichiers gardés à la demande de l'administrateur : seul le mot de passe de l'ouverture automatique part, et le journal dit ce qui reste.</summary>
    [Fact]
    public void Clone_KeepsTheAnswerFilesOnRequest()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithClone(AnswerFile(autoLogon: true), cleanup: false);
        var lsa = Path.Combine(sandbox.Root, "lsa-DefaultPassword");
        File.WriteAllText(lsa, "x");
        sandbox.SetWinlogon("AutoAdminLogon", "0");

        Assert.Equal(0, sandbox.Run(CloneName, trigger: "Startup").ExitCode);

        Assert.False(File.Exists(lsa));
        Assert.All(Places, p => Assert.Equal(AnswerFile(autoLogon: true), File.ReadAllText(sandbox.Computer(p))));
        Assert.Contains("Secret encore présent : ", sandbox.Log("CloneSetup"));
    }

    private const string CloneName = "NTLikeClone.ps1";

    private static PostSetupSandbox WithClone(string content, bool cleanup = true)
    {
        var sandbox = WithAnswerFiles(content);
        var script = PostSetupScriptGenerator.CloneScript("Essai", DateTimeOffset.UnixEpoch, null, cleanup);
        ScriptChecks.AssertPowerShell51(script);
        sandbox.Write(@"Scripts\" + CloneName, PostSetupSandbox.Redirect(script, sandbox.PayloadRoot, sandbox.Logs, sandbox.Root, """
            function Start-NtlikePause { param([int]$Seconds) [System.IO.File]::Delete((Join-Path (Join-Path $TestRoot 'setup') 'windeploy')); [System.IO.File]::WriteAllText((Join-Path $TestRoot 'session'), 'x') }
            function Test-NtlikeLogonSince { param([long]$SinceTicks) return [System.IO.File]::Exists((Join-Path $TestRoot 'session')) }
            """), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return sandbox;
    }

    /// <summary>
    /// Avec un autre déclencheur que SetupComplete.cmd, la session peut s'ouvrir avant la phase ou pendant elle : elle compte, et les
    /// fichiers partent au passage suivant de la tâche au lieu d'attendre une autre session.
    /// </summary>
    [Theory]
    [InlineData("Startup", "attente", true)]
    [InlineData("Startup", "phase", true)]
    [InlineData("PostOobe", "phase", true)]
    [InlineData("SetupComplete", "phase", false)]
    public void AnswerFiles_LeaveAfterASessionOpenedDuringThePhase(string trigger, string opened, bool deleted)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(
            AnswerFile(autoLogon: true),
            configure: p => p.PostSetup.Scripts[0].Content = opened == "phase" ? OpenSession : "exit 0",
            doubles: SessionDoubles + (opened == "attente" ? "function Start-NtlikePause { param([int]$Seconds) " + OpenSession + " }\n" : string.Empty));

        Assert.Equal(0, sandbox.Run(trigger: trigger).ExitCode);
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);

        Assert.All(Places, p => Assert.Equal(!deleted, File.Exists(sandbox.Computer(p))));
    }

    /// <summary>FirstLogon.ps1 a fini : la première session a eu lieu, même si Windows n'a pas noté son profil.</summary>
    [Fact]
    public void AnswerFiles_LeaveWhenTheFirstSessionIsOver()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: true));
        var marker = Path.Combine(sandbox.Root, "programdata", "NTLike", "State", "FirstLogon.done");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "x");

        Assert.Equal(0, sandbox.Run(trigger: "Startup").ExitCode);

        Assert.All(Places, p => Assert.False(File.Exists(sandbox.Computer(p)), p));
        Assert.Contains("Contrôle des secrets : aucun ne reste", sandbox.Log());
    }

    /// <summary>La jonction qui attend le réseau garde son mot de passe : le journal ne dit pas que plus rien ne reste.</summary>
    [Fact]
    public void PasswordOfAWaitingJoin_IsSaid()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: true));
        sandbox.Computer(@"programdata\NTLike\State\FirstLogon.done", "x");
        sandbox.Write(@"State\Waiting\DomainJoin.ps1.secrets", "x");

        Assert.Equal(0, sandbox.Run(trigger: "Startup").ExitCode);

        var log = sandbox.Log();
        Assert.Contains("Le mot de passe de jonction sert encore ; il part après la jonction.", log);
        Assert.Contains("Contrôle des secrets : aucun autre ne reste aux emplacements connus.", log);
        Assert.DoesNotContain("aucun ne reste", log);
        Assert.DoesNotContain("Secret encore présent", log);
    }

    private const string OpenSession = "[System.IO.File]::WriteAllText((Join-Path $env:TEMP 'profile'), [DateTime]::UtcNow.Ticks.ToString())";

    private const string SessionDoubles = """
        function Test-NtlikeLogonSince { param([long]$SinceTicks) $path = Join-Path $env:TEMP 'profile'; return ([System.IO.File]::Exists($path) -and ([long][System.IO.File]::ReadAllText($path) -gt $SinceTicks)) }

        """;

    /// <summary>
    /// Les fichiers de réponses restent, à la demande de l'administrateur : le mot de passe que Windows garde pour l'ouverture
    /// automatique part quand même après la dernière. D'ici là, le contrôle ne dit pas que rien ne reste.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LogonPassword_IsRemovedEvenWhenAnswerFilesAreKept(bool custom)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: true), keep: true, p =>
        {
            p.Unattend.AutoLogon.Enabled = !custom;
            p.Unattend.CustomAnswerFile = custom ? @"D:\reponses.xml" : null;
        });
        var secret = Path.Combine(sandbox.Root, "lsa-DefaultPassword");

        sandbox.SetSetup("windeploy", "1");
        Assert.Equal(0, sandbox.Run().ExitCode);
        Assert.DoesNotContain("Contrôle des secrets", sandbox.Log());
        Assert.DoesNotContain("Secret encore présent", sandbox.Log());

        // Windows n'a pas fini : l'ouverture automatique n'est pas encore prête, et la tâche reste.
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.DoesNotContain("TACHE SUPPRIMEE", sandbox.Log("Deferred"));

        sandbox.SetSetup("windeploy", null);
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("AutoLogonCount", "1");
        File.WriteAllText(secret, "x");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.True(File.Exists(secret));
        Assert.DoesNotContain("TACHE SUPPRIMEE", sandbox.Log("Deferred"));

        sandbox.SetWinlogon("AutoAdminLogon", "0");
        sandbox.SetWinlogon("AutoLogonCount", "0");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);
        Assert.False(File.Exists(secret));
        Assert.Contains("TACHE SUPPRIMEE", sandbox.Log("Deferred"));
        Assert.All(Places, p => Assert.Equal(AnswerFile(autoLogon: true), File.ReadAllText(sandbox.Computer(p))));
        Assert.Contains("Secret encore présent : ", sandbox.Log("Deferred"));
    }

    /// <summary>Un fichier de réponses de l'administrateur sans ouverture automatique : rien à attendre, le contrôle a lieu aussitôt.</summary>
    [Fact]
    public void LogonPassword_IsNotAwaitedWithoutAutomaticLogon()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(AnswerFile(autoLogon: false), keep: true, p => p.Unattend.CustomAnswerFile = @"D:\reponses.xml");

        Assert.Equal(0, sandbox.Run().ExitCode);

        Assert.Contains("Secret encore présent : ", sandbox.Log());
        Assert.DoesNotContain("sera supprimé après la dernière", sandbox.Log());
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

    /// <summary>
    /// Tout le poste, avec l'outil des essais réels : le secret est aussi cherché sous ses formes codées, dans la charge utile, les
    /// journaux et les fichiers de réponses. Une coupure au milieu de la phase, sa reprise, puis la fin de la première session.
    /// </summary>
    [Fact]
    public void InterruptedInstallation_LeavesNoFormOfTheSecretOnTheComputer()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        using var sandbox = WithAnswerFiles(
            AnswerFile(autoLogon: true),
            configure: p =>
            {
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Avant", Content = "Write-Output '" + Secret + "'", ContainsSecret = true });
                p.PostSetup.Scripts.Add(new ScriptItem { Name = "Après", Content = "Write-Output '" + Secret + "'", ContainsSecret = true });
            },
            doubles: """
                $progress = ${function:Save-NtlikeProgress}
                function Save-NtlikeProgress {
                    param([int]$Running = 0, [int]$Tries = 1)
                    & $progress -Running $Running -Tries $Tries
                    $path = Join-Path $TestRoot 'cut'
                    if (($script:NtlikeDoneSteps.Count -eq 2) -and (-not [System.IO.File]::Exists($path))) { [System.IO.File]::WriteAllText($path, 'x'); [Environment]::Exit(99) }
                }
                """);
        sandbox.SetWinlogon("AutoAdminLogon", "1");
        sandbox.SetWinlogon("AutoLogonCount", "1");
        sandbox.SetWinlogon("DefaultPassword", Secret);

        Assert.Equal(99, sandbox.Run().ExitCode);
        var cut = FindSecretsTests.Search(sandbox.Root, Secret);
        Assert.Contains("windows/Panther/unattend-original.xml", cut);
        Assert.Contains("winlogon/DefaultPassword", cut);
        Assert.Single(cut, p => p.StartsWith("payload/", StringComparison.Ordinal));

        var resumed = sandbox.Run(resume: true);
        Assert.True(resumed.ExitCode == 0, resumed.StandardOutput + resumed.StandardError);
        Assert.DoesNotContain(FindSecretsTests.Search(sandbox.Root, Secret), p => p.StartsWith("payload/", StringComparison.Ordinal));

        // La première session s'est ouverte et a fini : la tâche de report passe.
        File.WriteAllText(Path.Combine(sandbox.Root, "session"), "x");
        var marker = Path.Combine(sandbox.Root, "programdata", "NTLike", "State", "FirstLogon.done");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "x");
        sandbox.SetWinlogon("AutoAdminLogon", "0");
        sandbox.SetWinlogon("AutoLogonCount", "0");
        Assert.Equal(0, sandbox.Run(PostSetupPaths.DeferredScriptName).ExitCode);

        Assert.Empty(FindSecretsTests.Search(sandbox.Root, Secret));
        Assert.Contains("Contrôle des secrets : aucun ne reste", sandbox.Log("Deferred"));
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
        Assert.Equal(kept, sandbox.Log("Deferred").Contains("Secret encore présent : Secret LSA DefaultPassword (ouverture automatique sans fin)", StringComparison.Ordinal));
        Assert.All(sandbox.AllLogs(), l => Assert.DoesNotContain(Secret, l));
    }

    private static PostSetupSandbox WithAnswerFiles(string content, bool keep = false, Action<Preset>? configure = null, string doubles = "")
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

            """ + doubles);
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
