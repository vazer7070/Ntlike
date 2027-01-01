<#
.SYNOPSIS
  Sonde temporaire : processeurs laissés à dism.exe, console et requêtes de Windows PowerShell 5.1 avec un faux %SystemRoot%, tâche lancée par un événement.
.DESCRIPTION
  À lancer par PowerShell 7 sur un ordinateur jetable. Rien n'est installé ; la tâche et la source d'événements d'essai sont supprimées à la fin.
#>
[CmdletBinding()]
param(
    [string] $WorkDirectory = (Join-Path ([IO.Path]::GetTempPath()) 'ntlike-sonde'),
    [string] $Repository = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string[]] $Parts = @('processeurs', 'console', 'requetes', 'tache'),
    # Moteur des scripts joués ; remplacé quand la sonde elle-même est essayée ailleurs.
    [string] $Shell = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe",
    # Programme observé à la place de dism.exe, pour le même essai.
    [string] $Program,
    [string] $ProgramArguments
)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($true)
$null = New-Item -ItemType Directory -Force -Path $WorkDirectory, (Join-Path $WorkDirectory 'Windows')
$clock = [Diagnostics.Stopwatch]::StartNew()
function Write-Title([string] $Text) { Write-Host ("`n=== [{0:mm\:ss}] {1} ===" -f $clock.Elapsed, $Text) }

# --- Processeurs laissés à DISM ---

if ('processeurs' -in $Parts) {
    Write-Title 'Processeurs laissés à DISM'
    Add-Type -TypeDefinition @'
#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class Sonde
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Basic { public long A, B; public uint Flags; public UIntPtr C, D; public uint E; public UIntPtr Mask; public uint F, G; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Extended { public Basic Basic; public ulong A, B, C, D, E, F; public UIntPtr G, H, I, J; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rate { public uint Flags; public uint Value; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup { public int Size; public string A, B, C; public int D, E, F, G, H, I, J, Flags; public short Show, K; public IntPtr L, Input, Output, Error; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Information { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Extended value, int size);
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetInformationJobObject")] private static extern bool SetRate(IntPtr job, int kind, ref Rate value, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int kind, ref Extended value, int size, IntPtr length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool CreateProcessW(string program, StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr environment, string folder, ref Startup startup, out Information information);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessAffinityMask(IntPtr process, out UIntPtr mask, out UIntPtr system);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetProcessAffinityMask(IntPtr process, UIntPtr mask);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private static string Result(bool good) { return good ? "oui" : "NON, erreur " + Marshal.GetLastWin32Error(); }

    public static string Own()
    {
        bool inside;
        IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out inside);
        UIntPtr mask, system;
        GetProcessAffinityMask(GetCurrentProcess(), out mask, out system);
        var text = "sonde : masque " + mask + " de " + system + ", dans un job : " + inside;
        if (inside)
        {
            var limits = new Extended();
            var read = QueryInformationJobObject(IntPtr.Zero, 9, ref limits, Marshal.SizeOf<Extended>(), IntPtr.Zero);
            text += ", limites lues : " + Result(read) + ", drapeaux 0x" + limits.Basic.Flags.ToString("X") + ", masque " + limits.Basic.Mask;
        }

        return text;
    }

    /// <summary>Lance la ligne avec les moyens demandés, séparés par « + », et rend le récit.</summary>
    public static string Run(string ways, string line, string[] others)
    {
        var way = new HashSet<string>(ways.Split('+'));
        var story = new StringBuilder();
        var startup = new Startup { Size = Marshal.SizeOf<Startup>() };
        Information information;
        UIntPtr own, system;
        GetProcessAffinityMask(GetCurrentProcess(), out own, out system);
        if (way.Contains("herite")) { story.Append("sonde réduite : ").Append(Result(SetProcessAffinityMask(GetCurrentProcess(), (UIntPtr)1))).Append(" ; "); }
        var clock = Stopwatch.StartNew();
        var started = CreateProcessW(null, new StringBuilder(line), IntPtr.Zero, IntPtr.Zero, false, 0x08000000u | (way.Contains("suspendu") ? 4u : 0u), IntPtr.Zero, null, ref startup, out information);
        var error = Result(started);
        if (way.Contains("herite")) { SetProcessAffinityMask(GetCurrentProcess(), own); }
        if (!started) { return story.Append("lancé : ").Append(error).ToString(); }
        if (way.Contains("affinite")) { story.Append("affinité : ").Append(Result(SetProcessAffinityMask(information.Process, (UIntPtr)1))).Append(" ; "); }
        var job = IntPtr.Zero;
        if (way.Contains("job") || way.Contains("debit"))
        {
            job = CreateJobObjectW(IntPtr.Zero, null);
            if (way.Contains("job"))
            {
                var limits = new Extended { Basic = new Basic { Flags = 0x2010u | (way.Contains("sous") ? 0x4000u : 0u), Mask = (UIntPtr)1 } };
                story.Append("job : limites ").Append(Result(SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<Extended>())));
            }

            if (way.Contains("debit"))
            {
                // 1 processeur sur n, en centièmes de pour cent ; activé, plafond strict.
                var rate = new Rate { Flags = 5, Value = (uint)(10000 / Environment.ProcessorCount) };
                story.Append("débit : ").Append(Result(SetRate(job, 15, ref rate, Marshal.SizeOf<Rate>())));
            }

            story.Append(", rattaché ").Append(Result(AssignProcessToJobObject(job, information.Process)));
            if (way.Contains("job"))
            {
                var read = new Extended();
                QueryInformationJobObject(job, 9, ref read, Marshal.SizeOf<Extended>(), IntPtr.Zero);
                story.Append(", relu 0x").Append(read.Basic.Flags.ToString("X")).Append('/').Append(read.Basic.Mask);
            }

            story.Append(" ; ");
        }

        if (way.Contains("suspendu")) { story.Append("repris ").Append(ResumeThread(information.Thread)).Append(" ; "); }
        story.Append('+').Append(clock.ElapsedMilliseconds).Append(" ms réglé");
        CloseHandle(information.Thread);
        Watch(story, clock, information.Process, job, others);
        uint code;
        GetExitCodeProcess(information.Process, out code);
        story.Append(" ; fin à ").Append((clock.ElapsedMilliseconds / 1000.0).ToString("0.0")).Append(" s, code ").Append(code);
        CloseHandle(information.Process);
        if (job != IntPtr.Zero) { CloseHandle(job); }
        return story.ToString();
    }

    /// <summary>Note chaque changement de masque du programme et des autres noms, puis le temps de calcul par seconde.</summary>
    public static void Watch(StringBuilder story, Stopwatch clock, IntPtr process, IntPtr job, string[] others)
    {
        string last = null;
        var seen = new Dictionary<int, string>();
        var times = new Dictionary<int, double>();
        var turn = 0;
        while (true)
        {
            var ended = WaitForSingleObject(process, 5) == 0;
            if (ended) { break; }
            UIntPtr mask, system;
            if (GetProcessAffinityMask(process, out mask, out system))
            {
                bool inside;
                IsProcessInJob(process, job, out inside);
                var now = mask + (inside ? " (dans le job)" : " (hors du job)");
                if (now != last) { last = now; story.Append(" ; +").Append(clock.ElapsedMilliseconds).Append(" ms masque ").Append(now); }
            }

            if (turn++ % 10 != 0) { continue; }
            foreach (var name in others)
            {
                foreach (var other in Process.GetProcessesByName(name))
                {
                    using (other)
                    {
                        try
                        {
                            bool inside;
                            IsProcessInJob(other.Handle, job, out inside);
                            var now = other.ProcessorAffinity + (inside ? " (dans le job)" : " (hors du job)");
                            times[other.Id] = other.TotalProcessorTime.TotalSeconds;
                            string before;
                            if (!seen.TryGetValue(other.Id, out before) || before != now) { seen[other.Id] = now; story.Append(" ; +").Append(clock.ElapsedMilliseconds).Append(" ms ").Append(name).Append(' ').Append(now); }
                        }
                        catch (Exception) { }
                    }
                }
            }
        }

        long creation, exit, kernel, user;
        if (GetProcessTimes(process, out creation, out exit, out kernel, out user))
        {
            var used = (kernel + user) / 1e7;
            var elapsed = (exit - creation) / 1e7;
            story.Append(" ; calcul ").Append(used.ToString("0.0")).Append(" s en ").Append(elapsed.ToString("0.0")).Append(" s = ").Append((used / elapsed).ToString("0.00")).Append(" processeur");
            foreach (var time in times) { story.Append(", autre ").Append(time.Value.ToString("0.0")).Append(" s"); }
        }
    }
}
'@
    Write-Host ([Sonde]::Own())

    # La classe du produit, telle quelle.
    $source = [IO.File]::ReadAllText((Join-Path $Repository 'src/Ntlike.Core/Execution/ChildProcesses.cs'))
    Add-Type -TypeDefinition ("#nullable enable`nusing System;`n" + $source.Replace('internal sealed class', 'public sealed class'))

    $dism = if ($Program) { $Program } else { Join-Path $env:SystemRoot 'System32\dism.exe' }
    $capture = Join-Path $WorkDirectory 'capture'
    $null = New-Item -ItemType Directory -Force -Path $capture
    $size = 0
    foreach ($file in Get-ChildItem -LiteralPath $PSHOME -Filter '*.dll' -File | Sort-Object Length -Descending) {
        if ($size -gt 40MB) { break }
        Copy-Item -LiteralPath $file.FullName -Destination $capture
        $size += $file.Length
    }
    Write-Host ("à capturer : {0:N0} Mo" -f ($size / 1MB))
    $wim = 0
    $lines = [ordered]@{
        capture = { $script:wim++; '/Capture-Image /ImageFile:"{0}" /CaptureDir:"{1}" /Name:essai /Compress:max /English /LogPath:"{2}"' -f (Join-Path $WorkDirectory "essai$wim.wim"), $capture, (Join-Path $WorkDirectory 'dism.log') }
        fonctions = { '/Online /Get-Features /English /LogPath:"{0}"' -f (Join-Path $WorkDirectory 'dism.log') }
    }
    foreach ($kind in $lines.Keys) {
        Write-Host "--- $kind"
        $ways = if ($kind -eq 'capture') { 'rien', 'affinite', 'job', 'affinite+job', 'suspendu+job', 'herite+job', 'suspendu+debit' } else { 'rien', 'suspendu+job', 'herite+job', 'suspendu+debit' }
        foreach ($way in $ways) {
            $arguments = if ($Program) { $ProgramArguments } else { & $lines[$kind] }
            Write-Host ("{0,-22} {1}" -f $way, [Sonde]::Run($way, "`"$dism`" $arguments", @('DismHost')))
        }

        # Comme NTLike : Process.Start avec les sorties redirigées, puis la classe du produit.
        $start = [Diagnostics.ProcessStartInfo]::new($dism, $(if ($Program) { $ProgramArguments } else { & $lines[$kind] }))
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $timer = [Diagnostics.Stopwatch]::StartNew()
        $process = [Diagnostics.Process]::Start($start)
        $family = [Ntlike.Core.Execution.ChildProcesses]::Attach($process, 1)
        $story = [Text.StringBuilder]::new("+$($timer.ElapsedMilliseconds) ms réglé")
        $process.StandardInput.Close()
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        [Sonde]::Watch($story, $timer, $process.Handle, [IntPtr]::Zero, @('DismHost'))
        $process.WaitForExit()
        $null = $output.Result, $errors.Result
        $family.Dispose()
        Write-Host ("{0,-22} {1} ; fin à {2:N1} s, code {3}" -f 'produit', $story, $timer.Elapsed.TotalSeconds, $process.ExitCode)
    }
}

# --- Scripts joués par Windows PowerShell 5.1 comme dans les bancs d'essai ---

$engine = [IO.File]::ReadAllText((Join-Path $Repository 'tests/Shared/PowerShellEngine.cs')).Replace("`r", '')
$prepare = [regex]::Match($engine, '(?s)public const string Prepare = """\n(.*?)\n\s*""" \+ RestoreVariables;').Groups[1].Value
if (-not $prepare) { throw 'Amorce des bancs introuvable.' }
$encoding = '[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)'

# Joue chaque script par un programme neuf, quatre à la fois ; rend le texte écrit après « RESULTAT| ».
function Invoke-Scripts([object[]] $Runs) {
    foreach ($run in $Runs) {
        $run.File = Join-Path $WorkDirectory ($run.Name -replace '[^\w-]', '_')
        [IO.File]::WriteAllText($run.File + '.ps1', $run.Script + "`nexit 0`n", $utf8)
        [IO.File]::WriteAllText($run.File + '-lanceur.ps1', "param([string]`$Path)`n" + $run.Launcher + "`n& `$Path`nexit `$LASTEXITCODE`n", $utf8)
    }
    $Runs | ForEach-Object -ThrottleLimit 4 -Parallel {
        $start = [Diagnostics.ProcessStartInfo]::new($using:Shell)
        foreach ($argument in '-NoLogo', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ($_.File + '-lanceur.ps1'), ($_.File + '.ps1')) { $start.ArgumentList.Add($argument) }
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
        $null = $start.Environment.Remove('PSModulePath')
        $process = [Diagnostics.Process]::Start($start)
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(90000)) { $process.Kill($true); $_.Answer = 'sans réponse après 90 secondes'; return }
        if (-not $output.Wait(15000)) { $_.Answer = 'sortie jamais fermée'; return }
        $lines = @($output.Result -split "\r?\n" | Where-Object { $_ })
        $_.Answer = (($lines -join ' / ') -replace '\s+', ' ')
        if ($errors.Wait(5000) -and $errors.Result.Trim()) { $_.Answer += ' // ERREUR ' + ($errors.Result.Trim() -replace '\s+', ' ') }
        if ($process.ExitCode) { $_.Answer += " // code $($process.ExitCode)" }
    }
}

# Erreur entière, écrite par l'hôte : il marche avec un faux dossier.
$tell = @'
function Tell([string]$Name, [scriptblock]$Action) {
    try { $value = & $Action; Write-Host ($Name + ' : OK ' + ($value -join ' ')) }
    catch { $text = $_.Exception.ToString(); Write-Host ($Name + ' : NON ' + $text.Substring(0, [Math]::Min(1400, $text.Length))) }
}

'@
$false_ = Join-Path $WorkDirectory 'Windows'
$setFalse = "`$env:SystemRoot = '$false_'`n"

if ('console' -in $Parts) {
    Write-Title 'Console sous un faux dossier'
    $launchers = [ordered]@{
        'lanceur actuel' = "$encoding`n$prepare"
        'avec une écriture' = "$encoding`n$prepare`n[Console]::Out.Write(''); [Console]::Error.Write('')"
        'avec les pages de codes' = "$encoding`n$prepare`n`$null = [Text.Encoding]::GetEncoding(437); `$null = [Text.Encoding]::GetEncoding(1252)"
        'avec mscorlib lu' = "$encoding`n$prepare`n`$null = [object].Assembly.GetManifestResourceNames()"
        'sans encodage' = $prepare
    }
    $operations = [ordered]@{
        ligne = { Tell 'ligne' { [Console]::Out.WriteLine('a') } }
        fonction = { function Write-It { param([string]$Message, [string]$Level = 'Info') [Console]::Out.WriteLine('LOG|' + $Level + '|' + $Message) }; Tell 'fonction' { Write-It -Message 'texte' } }
        erreur = { Tell 'erreur' { [Console]::Error.WriteLine('a') } }
        memoire = { Tell 'memoire' { $s = New-Object IO.MemoryStream; $s.Write([byte[]](1, 2, 3), 0, 3); $s.Length } }
        synchronise = { Tell 'synchronise' { $w = [IO.TextWriter]::Synchronized((New-Object IO.StringWriter)); $w.WriteLine('x'); $w.GetType().Name } }
        encodeur = { Tell 'encodeur' { $w = New-Object IO.StreamWriter((New-Object IO.MemoryStream), (New-Object Text.UTF8Encoding($false))); $w.WriteLine('x'); $w.Flush(); $w.BaseStream.Length } }
    }
    $runs = foreach ($launcher in $launchers.Keys) {
        foreach ($operation in $operations.Keys) {
            [pscustomobject]@{ Name = "console $launcher $operation"; Launcher = $launchers[$launcher]; Script = $tell + $setFalse + $operations[$operation].ToString(); File = ''; Answer = '' }
        }
    }
    Invoke-Scripts $runs
    foreach ($run in $runs) { Write-Host ('{0,-46} {1}' -f $run.Name, $run.Answer) }
}

# --- Requêtes avec un corps ---

if ('requetes' -in $Parts) {
    Write-Title 'Requêtes avec un corps'
    Add-Type -TypeDefinition @'
#nullable disable
#pragma warning disable SYSLIB0057
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

public sealed class SondeServeur
{
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly X509Certificate2 certificate;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    public readonly List<string> Journal = new List<string>();

    public SondeServeur(bool secure)
    {
        if (secure)
        {
            using (var key = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("localhost");
                request.CertificateExtensions.Add(names.Build());
                using (var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)))
                {
                    certificate = new X509Certificate2(made.Export(X509ContentType.Pkcs12), (string)null, X509KeyStorageFlags.DefaultKeySet);
                }
            }
        }

        listener.Start();
        Task.Run(Accept);
    }

    public string Url { get { return (certificate == null ? "http" : "https") + "://localhost:" + ((IPEndPoint)listener.LocalEndpoint).Port; } }

    private void Note(string text) { lock (Journal) { Journal.Add(clock.ElapsedMilliseconds + " " + text); } }

    private async Task Accept()
    {
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            var ignored = Task.Run(async () =>
            {
                try { using (client) { await Serve(client.GetStream()); } }
                catch (Exception ex) { Note("erreur du serveur : " + ex.GetBaseException().Message); }
            });
        }
    }

    private async Task Serve(Stream stream)
    {
        if (certificate != null)
        {
            var tls = new SslStream(stream);
            await tls.AuthenticateAsServerAsync(certificate);
            stream = tls;
        }

        var text = string.Empty;
        var buffer = new byte[8192];
        var parts = new List<int>();
        while (true)
        {
            var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end >= 0)
            {
                var length = text.Substring(0, end).Split("\r\n").Where(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Select(h => int.Parse(h.Substring(15))).FirstOrDefault();
                if (text.Length >= end + 4 + length) { break; }
            }

            var count = await stream.ReadAsync(buffer, 0, buffer.Length);
            if (count == 0) { Note("fermé par le client après " + string.Join("+", parts) + " octets : " + text.Split("\r\n")[0]); return; }
            parts.Add(count);
            text += Encoding.Latin1.GetString(buffer, 0, count);
        }

        Note("reçu " + string.Join("+", parts) + " : " + text.Split("\r\n")[0] + (text.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0 ? " (attend 100)" : string.Empty));
        var body = Encoding.UTF8.GetBytes("{\"id\":7}");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(body);
        if (stream is SslStream) { await ((SslStream)stream).ShutdownAsync(); }
    }
}
'@
    $certificateCheck = [IO.File]::ReadAllText((Join-Path $Repository 'src/Ntlike.Core/Templates/Deployment/Fog-ServerCertificate.ps1'))
    $captureText = [IO.File]::ReadAllText((Join-Path $Repository 'src/Ntlike.Core/Templates/Deployment/Fog-PrepareCapture.ps1')).Replace('@@SERVER_CERTIFICATE@@', '')
    $functions = foreach ($name in 'Read-NtlikeFogResponse', 'Invoke-NtlikeFogApi') {
        $start = $captureText.IndexOf("function $name {")
        if ($start -lt 0) { throw "$name introuvable." }
        $captureText.Substring($start, $captureText.IndexOf("`n}", $start) + 2 - $start)
    }
    $body = '@{ name = ''Poste NTLike''; path = ''poste''; osID = 9 }'
    $steps = @'
$request = New-NtlikeFogRequest -Uri ($script:FogApiBase + 'essai') -Check $script:FogCheck
$request.Method = 'POST'
$bytes = [Text.Encoding]::UTF8.GetBytes('{"name":"Poste NTLike"}')
$request.ContentType = 'application/json; charset=utf-8'
$request.ContentLength = $bytes.Length
Tell 'flux' { $script:stream = $request.GetRequestStream(); $script:stream.GetType().FullName }
'@
    $operations = [ordered]@{
        'GET' = 'Tell ''GET'' { (Invoke-NtlikeFogApi -Method Get -Route ''essai'').id }'
        'POST du produit' = "Tell 'POST' { (Invoke-NtlikeFogApi -Method Post -Route 'essai' -Body $body).id }"
        'PUT du produit' = "Tell 'PUT' { (Invoke-NtlikeFogApi -Method Put -Route 'essai' -Body $body).id }"
        'POST par étapes' = $steps + "`nTell 'écrit' { `$script:stream.Write(`$bytes, 0, `$bytes.Length) }`nTell 'fermé' { `$script:stream.Close() }`nTell 'réponse' { Read-NtlikeFogResponse `$request.GetResponse() }"
        'POST copié' = $steps + "`nTell 'écrit' { (New-Object IO.MemoryStream(,`$bytes)).CopyTo(`$script:stream) }`nTell 'fermé' { `$script:stream.Close() }`nTell 'réponse' { Read-NtlikeFogResponse `$request.GetResponse() }"
        'POST sans Expect' = "[Net.ServicePointManager]::Expect100Continue = `$false`nTell 'POST' { (Invoke-NtlikeFogApi -Method Post -Route 'essai' -Body $body).id }"
    }
    $servers = @{ http = [SondeServeur]::new($false); https = [SondeServeur]::new($true) }
    $runs = foreach ($scheme in 'http', 'https') {
        $url = $servers[$scheme].Url
        foreach ($folder in 'vrai', 'faux') {
            foreach ($operation in $operations.Keys) {
                $check = if ($scheme -eq 'https') { "`$script:FogCheck = New-NtlikeFogCertificateCheck -Server '$url' -AcceptAny`n" } else { "`$script:FogCheck = `$null`n" }
                $script = "try { [void][Net.WebRequest]::Create('$url/premier').GetResponse() } catch { }`n" + $tell + $certificateCheck + "`n" + ($functions -join "`n") + "`n" `
                    + $(if ($folder -eq 'faux') { $setFalse }) + "`$script:FogApiBase = '$url/fog/'`n`$script:FogToken = 'jeton'`n" + $check + $operations[$operation]
                [pscustomobject]@{ Name = "$scheme $folder $operation"; Launcher = "$encoding`n$prepare"; Script = $script; File = ''; Answer = '' }
            }
        }
    }
    Invoke-Scripts $runs
    foreach ($run in $runs) { Write-Host ('{0,-32} {1}' -f $run.Name, $run.Answer) }
    foreach ($scheme in 'http', 'https') { Write-Host "--- reçu en $scheme"; $servers[$scheme].Journal | Group-Object { $_ -replace '^\d+ ' } | ForEach-Object { Write-Host ('{0} x {1}' -f $_.Count, $_.Name) } }
}

# --- Tâche lancée par un événement de WDS ---

if ('tache' -in $Parts) {
    Write-Title 'Tâche lancée par un événement de WDS'
    Add-Type -AssemblyName System.Diagnostics.EventLog -ErrorAction SilentlyContinue
    $task = 'NTLike-WDS-essai'
    $mark = Join-Path $WorkDirectory 'tache.txt'
    $action = Join-Path $WorkDirectory 'tache.ps1'
    [IO.File]::WriteAllText($action, "param([switch]`$Refresh)`n[IO.File]::AppendAllText('$mark', ('{0:HH:mm:ss} {1} {2} {3}' -f (Get-Date), [Security.Principal.WindowsIdentity]::GetCurrent().User.Value, `$Refresh, `$PSCommandPath) + [Environment]::NewLine)`nStart-Sleep -Seconds 3`n", $utf8)
    $query = '<QueryList><Query Id="0" Path="Application"><Select Path="Application">*[System[Provider[@Name=''BINLSVC''] and EventID=1305]]</Select></Query></QueryList>'
    $xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$([Security.SecurityElement]::Escape($query))</Subscription>
      <Delay>PT15S</Delay>
    </EventTrigger>
    <TimeTrigger>
      <Repetition>
        <Interval>PT1H</Interval>
      </Repetition>
      <StartBoundary>2027-01-01T00:20:00</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>$([Security.SecurityElement]::Escape($Shell))</Command>
      <Arguments>$([Security.SecurityElement]::Escape("-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$action`" -Refresh"))</Arguments>
    </Exec>
  </Actions>
</Task>
"@
    $file = Join-Path $WorkDirectory 'tache.xml'
    [IO.File]::WriteAllText($file, $xml, [Text.Encoding]::Unicode)
    Write-Host ("création : " + (& schtasks.exe /Create /TN $task /XML $file /F 2>&1 | Out-String).Trim() + " (code $LASTEXITCODE)")
    try {
        & schtasks.exe /Query /TN $task /V /FO LIST 2>&1 | Where-Object { $_.Trim() } | Write-Host
        $made = -not [Diagnostics.EventLog]::SourceExists('BINLSVC')
        if ($made) { [Diagnostics.EventLog]::CreateEventSource('BINLSVC', 'Application') }
        foreach ($wait in 0, 4) {
            Start-Sleep -Seconds $wait
            [Diagnostics.EventLog]::WriteEntry('BINLSVC', 'Combined BCD file generated successfully (essai).', 'Information', 1305)
            Write-Host ('événement écrit à {0:HH:mm:ss}' -f (Get-Date))
        }
        $limit = (Get-Date).AddSeconds(35)
        while ((Get-Date) -lt $limit -and -not (Test-Path -LiteralPath $mark)) { Start-Sleep -Milliseconds 500 }
        Start-Sleep -Seconds 6
        if (Test-Path -LiteralPath $mark) { Get-Content -LiteralPath $mark | ForEach-Object { Write-Host "lancée : $_" } } else { Write-Host 'jamais lancée' }
        & schtasks.exe /Query /TN $task /V /FO LIST 2>&1 | Where-Object { $_ -match 'Result|Status|Last Run' } | Write-Host
    }
    finally {
        Write-Host ("suppression : " + (& schtasks.exe /Delete /TN $task /F 2>&1 | Out-String).Trim() + " (code $LASTEXITCODE)")
        if ($made) { [Diagnostics.EventLog]::DeleteEventSource('BINLSVC') }
    }
}
Write-Title 'Fin'
exit 0
