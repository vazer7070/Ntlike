using System.Text;
using System.Text.Json;
using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Tests.Deployment.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Poste simulé dans un dossier temporaire : écrit la charge utile de l'édition courante, puis exécute réellement
/// PostSetup.ps1, FirstLogon.ps1, UserFirstLogon.ps1 ou Deferred.ps1 avec <c>pwsh</c>. La racine, les journaux et les variables d'environnement
/// sont redirigés ; le redémarrage et la tâche de reprise sont remplacés par des fichiers témoins.
/// </summary>
internal sealed class PostSetupSandbox : IDisposable
{
    private const string PayloadPrefix = PayloadConventions.RootInImage + @"\";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-postsetup-");

    /// <summary>
    /// Doublures communes : les processus « Windows PowerShell » sont lancés avec <c>pwsh</c>, le redémarrage intermédiaire ajoute
    /// une ligne à restarts.txt, la tâche de reprise est le fichier &lt;script&gt;.resume (enregistrée, jamais démarrée), la tâche de
    /// report démarrée à la fin de la première session est le fichier deferred.txt, la clé Winlogon est le dossier winlogon. Les
    /// valeurs de HKLM\SYSTEM\Setup sont les fichiers du dossier setup, avec user (session sur place), remote-user (session à distance) et windeploy ; les déclencheurs
    /// sont launch-task et launch-firstboot, le secret LSA lsa-DefaultPassword, la clé volatile d'un redémarrage dû restart-mark,
    /// celle d'un redémarrage intermédiaire progress-mark, celle du redémarrage final final-mark.
    /// </summary>
    private const string CommonDoubles = """
        function Invoke-NtlikeRestart { Write-NtlikeLog -Message ('Redémarrage simulé (demandé : {0})' -f $script:NtlikeRebootRequested) }
        function Get-NtlikePowerShellPath { return (Get-Process -Id $PID).Path }
        function Invoke-NtlikeShutdown { param([string]$Comment) Protect-NtlikeAutoLogon -BeforeRestart; [System.IO.File]::Delete((Join-Path $TestRoot 'restart-mark')); [System.IO.File]::AppendAllText((Join-Path $TestRoot 'restarts.txt'), $script:NtlikeScriptName + "`n") }
        function Get-NtlikeLogonValue {
            param([string]$Name)
            $path = Join-Path (Join-Path $TestRoot 'winlogon') $Name
            if ([System.IO.File]::Exists($path)) { return [System.IO.File]::ReadAllText($path) }
            return $null
        }
        function Set-NtlikeLogonValue {
            param([string]$Name, $Value)
            $path = Join-Path (Join-Path $TestRoot 'winlogon') $Name
            if ($null -eq $Value) { if ([System.IO.File]::Exists($path)) { [System.IO.File]::Delete($path) }; return }
            if (($Value -is [int]) -ne ($Name -like '*Count')) { throw ('Type de la valeur {0}' -f $Name) }
            [System.IO.File]::WriteAllText($path, [string]$Value)
        }
        function Get-NtlikeUptime {
            # Un redémarrage simulé change la durée de fonctionnement, pas l'horloge.
            $path = Join-Path $TestRoot 'restarts.txt'
            if (-not [System.IO.File]::Exists($path)) { return 0 }
            return (3600000 * [System.IO.File]::ReadAllLines($path).Count)
        }
        function Set-NtlikeRestartMark { param([switch]$Progress, [switch]$Final) [System.IO.File]::WriteAllText((Join-Path $TestRoot $(if ($Final) { 'final-mark' } elseif ($Progress) { 'progress-mark' } else { 'restart-mark' })), [string](Get-NtlikeUptime)) }
        function Test-NtlikeRestartMark {
            param([switch]$Progress)
            if (-not $Progress) { return [System.IO.File]::Exists((Join-Path $TestRoot 'restart-mark')) }
            # Un redémarrage simulé change la durée de fonctionnement : la clé volatile disparaît avec lui.
            $path = Join-Path $TestRoot 'progress-mark'
            if (-not [System.IO.File]::Exists($path)) { return $false }
            $running = (Get-NtlikeUptime) - [int][System.IO.File]::ReadAllText($path)
            return (($running -ge 0) -and ($running -lt 3600000))
        }
        function Get-NtlikeFinalRestartUptime {
            $path = Join-Path $TestRoot 'final-mark'
            if ([System.IO.File]::Exists($path)) { return [int][System.IO.File]::ReadAllText($path) }
            return $null
        }
        function Get-NtlikeSetupValue {
            param([string]$Key, [string]$Name)
            $path = Join-Path (Join-Path $TestRoot 'setup') $Name
            if ([System.IO.File]::Exists($path)) { return [System.IO.File]::ReadAllText($path) }
            return $null
        }
        function Remove-NtlikeSetupValue { param([string]$Name) [System.IO.File]::Delete((Join-Path (Join-Path $TestRoot 'setup') $Name)) }
        $TestAnswerFiles = (Get-Command Get-NtlikeAnswerFiles).ScriptBlock.ToString().Replace('$env:SystemRoot', '(Join-Path $TestRoot ''windows'')').Replace('$env:SystemDrive', '(Join-Path $TestRoot ''drive'')')
        Set-Item -Path function:Get-NtlikeAnswerFiles -Value ([ScriptBlock]::Create($TestAnswerFiles))
        function Test-NtlikeSetupProcess { return [System.IO.File]::Exists((Join-Path (Join-Path $TestRoot 'setup') 'windeploy')) }
        function Get-NtlikeConsoleUser {
            $path = Join-Path (Join-Path $TestRoot 'setup') 'user'
            if ([System.IO.File]::Exists($path)) { return [System.IO.File]::ReadAllText($path) }
            return $null
        }
        function Get-NtlikeSessionUser {
            foreach ($name in @('user', 'remote-user')) {
                $path = Join-Path (Join-Path $TestRoot 'setup') $name
                if ([System.IO.File]::Exists($path)) { ([System.IO.File]::ReadAllText($path) -split '\\')[-1] }
            }
        }
        function Test-NtlikeLaunchRegistered { return [System.IO.File]::Exists((Join-Path $TestRoot 'launch-task')) }
        function Remove-NtlikeLaunchTask { [System.IO.File]::Delete((Join-Path $TestRoot 'launch-task')) }
        function Remove-NtlikeFirstBootValue { [System.IO.File]::Delete((Join-Path $TestRoot 'launch-firstboot')) }
        function Remove-NtlikeLogonSecret {
            $path = Join-Path $TestRoot 'lsa-DefaultPassword'
            if (-not [System.IO.File]::Exists($path)) { return 2 }
            [System.IO.File]::Delete($path)
            return 0
        }
        # Chemins des témoins : leurs barres obliques inversées ne séparent pas les dossiers sous Linux.
        $script:NtlikeRunMarker = $script:NtlikeRunMarker.Replace('\', [System.IO.Path]::DirectorySeparatorChar)
        $script:NtlikeFirstLogonMarker = $script:NtlikeFirstLogonMarker.Replace('\', [System.IO.Path]::DirectorySeparatorChar)
        # Phase de chaque utilisateur : vraies fonctions de reprise, seule la valeur Run du compte est un fichier du dossier Run de son profil.
        $TestRegister = ${function:Register-NtlikeResume}
        $TestUnregister = ${function:Unregister-NtlikeResume}
        function Set-NtlikeRunValue {
            param([string]$Value)
            $path = Join-Path (Join-Path $env:LOCALAPPDATA 'Run') ('NTLike{0}Resume' -f $script:NtlikeScriptName)
            if (-not $Value) { if ([System.IO.File]::Exists($path)) { [System.IO.File]::Delete($path) }; return }
            $null = [System.IO.Directory]::CreateDirectory((Split-Path -Parent $path))
            [System.IO.File]::WriteAllText($path, $Value)
        }
        function Register-NtlikeResume { if ($script:NtlikeContext -eq 'User') { & $TestRegister; return } [System.IO.File]::WriteAllText((Join-Path $TestRoot ($script:NtlikeScriptName + '.resume')), 'x') }
        function Unregister-NtlikeResume { if ($script:NtlikeContext -eq 'User') { & $TestUnregister; return } Remove-Item -LiteralPath (Join-Path $TestRoot ($script:NtlikeScriptName + '.resume')) -ErrorAction SilentlyContinue }
        function Start-NtlikeResumeTask { return $false }
        # Le travail reste dans le processus du test, sauf avec Enable-TestWindow.
        $TestWithoutWindow = ${function:Start-NtlikeWithoutWindow}
        function Start-NtlikeWithoutWindow { return $false }
        function Enable-TestWindow {
            # Vrai relais vers un processus sans fenêtre, dont chaque demande est notée dans relais.txt.
            Set-Item -Path function:script:Start-NtlikeWithoutWindow -Value {
                param([string]$Path, [string]$Arguments)
                [System.IO.File]::AppendAllText((Join-Path $TestRoot 'relais.txt'), ('{0} {1}' -f (Split-Path -Leaf $Path), $Arguments) + "`n")
                return (& $TestWithoutWindow -Path $Path -Arguments $Arguments)
            }
        }
        function Start-NtlikeDeferredTask { [System.IO.File]::AppendAllText((Join-Path $TestRoot 'deferred.txt'), [string](Test-NtlikeMutexInUse -Name 'NTLike-FirstLogon') + "`n") }
        """;

    private static readonly string[] Patched = [PostSetupPaths.PostSetupScriptName, PostSetupPaths.FirstLogonScriptName, PostSetupPaths.UserFirstLogonScriptName, PostSetupPaths.DeferredScriptName];

    private readonly string _doubles;

    /// <param name="context">Contexte de l'édition, contributions des modules comprises.</param>
    /// <param name="doubles">
    /// Code PowerShell ajouté après la bibliothèque et avant les étapes (doublures de commandes Windows). <c>$TestRoot</c> y
    /// désigne le dossier temporaire du poste simulé.
    /// </param>
    public PostSetupSandbox(PlanContext context, string doubles = "")
    {
        _doubles = doubles.ReplaceLineEndings("\r\n");
        PayloadRoot = Create("payload");
        Logs = Create("logs");
        var preview = PostSetupPlanner.Preview(context, includeSensitiveContent: true);
        foreach (var file in preview.Files.Where(f => f.PathInImage.StartsWith(PayloadPrefix, StringComparison.OrdinalIgnoreCase)))
        {
            var content = Patched.Contains(file.FileName) ? Redirect(file.Content, PayloadRoot, Logs, Root, _doubles)
                : file.FileName == ComputerReportScript.FileName ? ReportSandbox.Redirect(file.Content, PayloadRoot, Logs, Root, ReportSandbox.Doubles)
                : file.Content;
            Write(file.PathInImage[PayloadPrefix.Length..], content, EncodingFor(file.Encoding));
        }
    }

    /// <summary>Dossier temporaire du poste simulé (<c>$TestRoot</c>).</summary>
    public string Root => _root.FullName;

    public string PayloadRoot { get; }

    public string Logs { get; }

    /// <summary>Chemin local d'un élément de la charge utile.</summary>
    public string Payload(params string[] parts) => Path.Combine([PayloadRoot, .. parts]);

    /// <summary>Écrit un fichier de la charge utile (chemin relatif Windows, ex. <c>Deploy\FOG\agent.msi</c>).</summary>
    public void Write(string relativePath, string content, Encoding? encoding = null)
    {
        var path = Payload(relativePath.Split('\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Nombre de redémarrages intermédiaires demandés.</summary>
    public int Restarts => File.Exists(Path.Combine(Root, "restarts.txt")) ? File.ReadAllLines(Path.Combine(Root, "restarts.txt")).Length : 0;

    /// <summary>Vrai si la reprise du script est enregistrée (tâche planifiée simulée).</summary>
    public bool ResumeRegistered(string script = "PostSetup") => File.Exists(Path.Combine(Root, script + ".resume"));

    /// <summary>Valeurs Run du compte (<c>HKCU</c>) que la phase de chaque utilisateur a écrites.</summary>
    public IReadOnlyList<string> RunValues(string user)
    {
        var folder = Path.Combine(Root, "localappdata-" + user, "Run");
        return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f))] : [];
    }

    public void AddRunValue(string user, string name) =>
        File.WriteAllText(Path.Combine(Create(Path.Combine("localappdata-" + user, "Run")), name), "x");

    /// <summary>Démarrages de la tâche de report demandés par FirstLogon.ps1 ; vrai si son verrou était encore tenu.</summary>
    public IReadOnlyList<bool> DeferredStarts
    {
        get
        {
            var path = Path.Combine(Root, "deferred.txt");
            if (!File.Exists(path))
            {
                return [];
            }

            // Le script peut être en train de l'écrire.
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(bool.Parse)];
        }
    }

    /// <summary>Exécute le script, puis le reprend après chaque redémarrage intermédiaire ; renvoie toutes les exécutions.</summary>
    public IReadOnlyList<PowerShellRun> RunWithRestarts(string script = PostSetupPaths.PostSetupScriptName)
    {
        var runs = new List<PowerShellRun>();
        int before;
        do
        {
            before = Restarts;
            runs.Add(Run(script, resume: runs.Count > 0));
            Assert.True(runs.Count < 20, "Boucle de redémarrages.");
        }
        while (Restarts > before);

        return runs;
    }

    /// <summary>Valeur de la clé Winlogon ; null si elle est absente.</summary>
    public string? Winlogon(string name) => File.Exists(WinlogonPath(name)) ? File.ReadAllText(WinlogonPath(name)) : null;

    public void SetWinlogon(string name, string? value)
    {
        Create("winlogon");
        if (value is null)
        {
            File.Delete(WinlogonPath(name));
        }
        else
        {
            File.WriteAllText(WinlogonPath(name), value);
        }
    }

    private string WinlogonPath(string name) => Path.Combine(Root, "winlogon", name);

    /// <summary>
    /// Écran d'ouverture de session d'un démarrage : ouvre la session comme Winlogon, au sens le plus strict de sa documentation (le
    /// nombre baisse à chaque ouverture ; à zéro, tout s'arrête et le mot de passe est oublié). False : l'écran attend quelqu'un.
    /// </summary>
    public bool OpenSession(string computer)
    {
        var domain = Winlogon("DefaultDomainName");
        var opened = Winlogon("AutoAdminLogon") == "1" && Winlogon("AutoLogonCount") != "0" && Winlogon("DefaultPassword") is not null
            && (string.IsNullOrEmpty(domain) || domain == "." || domain == computer);
        if (Winlogon("AutoLogonCount") is { } count)
        {
            var left = Math.Max(0, int.Parse(count, System.Globalization.CultureInfo.InvariantCulture) - 1);
            SetWinlogon("AutoLogonCount", left.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (left == 0)
            {
                SetWinlogon("AutoAdminLogon", "0");
                SetWinlogon("DefaultPassword", null);
            }
        }

        return opened;
    }

    /// <summary>Valeur de l'installation de Windows (<c>ImageState</c>, <c>OOBEInProgress</c>…), <c>user</c> ou <c>windeploy</c> ; null l'enlève.</summary>
    public void SetSetup(string name, string? value)
    {
        var path = Path.Combine(Create("setup"), name);
        if (value is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllText(path, value);
        }
    }

    /// <summary>Windows redémarre de lui-même : il perd ses clés volatiles.</summary>
    public void RestartWindows()
    {
        File.Delete(Path.Combine(Root, "restart-mark"));
        File.Delete(Path.Combine(Root, "progress-mark"));
        File.Delete(Path.Combine(Root, "final-mark"));
    }

    /// <summary>Déclencheurs autres que SetupComplete.cmd, tels que la construction les écrit.</summary>
    public void RegisterLaunch()
    {
        File.WriteAllText(Path.Combine(Root, "launch-task"), "x");
        File.WriteAllText(Path.Combine(Root, "launch-firstboot"), "x");
    }

    /// <summary>Déclencheurs encore en place : « task », « firstboot ».</summary>
    public IReadOnlyList<string> Launchers => new[] { "task", "firstboot" }.Where(n => File.Exists(Path.Combine(Root, "launch-" + n))).ToList();

    /// <summary>Fichier du dossier Windows ou de la racine du disque système du poste simulé (ex. <c>windows\Panther\unattend.xml</c>).</summary>
    public string Computer(string relativePath, string? content = null)
    {
        var path = Path.Combine([Root, .. relativePath.Split('\\')]);
        if (content is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        return path;
    }

    public PowerShellRun Run(string script = PostSetupPaths.PostSetupScriptName, bool resume = false, string? trigger = null, string? user = null)
    {
        var temp = Create("temp");
        var environment = new Dictionary<string, string>
        {
            ["TEMP"] = temp,
            ["TMP"] = temp,
            ["ProgramData"] = Create("programdata"),
            ["LOCALAPPDATA"] = Create(user is null ? "localappdata" : "localappdata-" + user),
        };
        if (user is not null)
        {
            environment["USERNAME"] = user;
        }

        if (!OperatingSystem.IsWindows())
        {
            environment["SystemRoot"] = Create("windows");
        }

        return PowerShellRunner.RunFile(Payload("Scripts", script), environment, resume, trigger);
    }

    public string Log(string name = "PostSetup") => File.ReadAllText(Path.Combine(Logs, name + ".log"));

    public JsonElement Result(string name = "PostSetup")
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Logs, name + ".result.json")));
        return document.RootElement.Clone();
    }

    /// <summary>Nom et état de chaque étape, d'après le fichier .result.json du script.</summary>
    public List<(string Name, string Status)> Steps(string name = "PostSetup") =>
        Result(name).GetProperty("steps").EnumerateArray()
            .Select(s => (s.GetProperty("name").GetString()!, s.GetProperty("status").GetString()!))
            .ToList();

    /// <summary>Message de chaque étape, dans l'ordre de <see cref="Steps"/>.</summary>
    public List<string?> Messages(string name = "PostSetup") =>
        Result(name).GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("message").GetString()).ToList();

    /// <summary>Contenu de tous les fichiers du dossier des journaux, transcriptions comprises.</summary>
    public IEnumerable<string> AllLogs() =>
        Directory.EnumerateFiles(Logs, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();

    /// <summary>Fichiers du poste simulé qui contiennent un texte, en UTF-8, en UTF-16, ou au début d'une ligne de secrets (UTF-8 en Base64).</summary>
    public IReadOnlyList<string> FilesContaining(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var patterns = new[] { bytes, Encoding.Unicode.GetBytes(text), Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes, 0, bytes.Length - (bytes.Length % 3))) };
        return Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => File.ReadAllBytes(f) is var content && patterns.Any(p => p.Length > 0 && content.AsSpan().IndexOf(p) >= 0))
            .Select(f => Path.GetRelativePath(Root, f))
            .ToList();
    }

    public void Dispose()
    {
        try
        {
            _root.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Dossier temporaire : un fichier encore ouvert n'empêche pas le test d'aboutir.
        }
    }

    private static Encoding EncodingFor(TextFileEncoding encoding) => encoding switch
    {
        TextFileEncoding.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
        TextFileEncoding.Ascii => Encoding.ASCII,
        TextFileEncoding.Utf16LeBom => new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
        _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
    };

    private string Create(string name) => Directory.CreateDirectory(Path.Combine(_root.FullName, name)).FullName;

    /// <summary>Redirige la racine et les journaux d'un script vers un poste simulé, simule le redémarrage et ajoute les doublures.</summary>
    /// <param name="script">Script généré.</param>
    /// <param name="payloadRoot">Racine de la charge utile ; null = celle du script.</param>
    /// <param name="logs">Dossier des journaux.</param>
    /// <param name="testRoot">Valeur de <c>$TestRoot</c>.</param>
    /// <param name="doubles">Doublures propres au test.</param>
    public static string Redirect(string script, string? payloadRoot, string logs, string testRoot, string doubles = "")
    {
        var lines = script.Split("\r\n").ToList();
        if (payloadRoot is not null)
        {
            Replace(lines, "$NtlikeRoot = ", "$NtlikeRoot = " + PowerShellLiteral.Quote(payloadRoot));
        }

        Replace(lines, "$NtlikeLogDir = ", "$NtlikeLogDir = " + PowerShellLiteral.Quote(logs));

        // Un verrou par poste simulé : d'autres essais tournent sur la même machine.
        var machine = Path.GetFileName(testRoot);
        Replace(lines, "$script:NtlikeMutexPrefixes = ", $@"$script:NtlikeMutexPrefixes = @('Global\{machine}-', 'Local\{machine}-')");
        if (!OperatingSystem.IsWindows())
        {
            // Un code de sortie Unix tient sur un octet : 3010 devient 194 et 1641 devient 105.
            Replace(lines, "        $code = [int]$process.ExitCode", "        $code = [int]$process.ExitCode; if ($code -eq 194) { $code = 3010 }; if ($code -eq 105) { $code = 1641 }");
        }

        var execution = lines.IndexOf("# ----- Exécution -----");
        Assert.True(execution > 0);
        lines.InsertRange(
            execution,
            [
                "$TestRoot = " + PowerShellLiteral.Quote(testRoot),
                .. CommonDoubles.ReplaceLineEndings("\r\n").Split("\r\n"),
                .. doubles.Split("\r\n"),
            ]);
        return string.Join("\r\n", lines);
    }

    private static void Replace(List<string> lines, string prefix, string replacement)
    {
        var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
        lines[index] = replacement;
    }
}
