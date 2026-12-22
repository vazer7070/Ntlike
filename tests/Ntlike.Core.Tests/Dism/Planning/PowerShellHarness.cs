using System.Diagnostics;
using System.Globalization;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.Dism;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Dism.Planning;

/// <summary>
/// Exécute les fonctions PowerShell des modèles DISM avec <c>pwsh</c> et un faux dism.exe : un script shell qui
/// consigne ses arguments (un par ligne, appels séparés par <c>--</c>), affiche une sortie préparée, crée le fichier
/// <c>/DestinationImageFile</c> (vide, ou copie de <c>destination.bin</c>) et se termine avec le code demandé. Hors Windows uniquement (le faux outil est un
/// script <c>/bin/sh</c>) ; les chemins sont ceux du système de test.
/// </summary>
internal sealed class PowerShellHarness : IDisposable
{
    private const string FakeDismScript = """
        #!/bin/sh
        for argument in "$@"; do
            printf '%s\n' "$argument" >> "$NTL_FAKE_DIR/calls.txt"
            case "$argument" in
                /DestinationImageFile:*)
                    if [ -f "$NTL_FAKE_DIR/destination.bin" ]; then
                        cat "$NTL_FAKE_DIR/destination.bin" > "${argument#/DestinationImageFile:}"
                    else
                        : > "${argument#/DestinationImageFile:}"
                    fi ;;
            esac
        done
        printf '%s\n' '--' >> "$NTL_FAKE_DIR/calls.txt"
        if [ -f "$NTL_FAKE_DIR/output.txt" ]; then
            cat "$NTL_FAKE_DIR/output.txt"
        fi
        exit "${NTL_FAKE_EXIT:-0}"
        """;

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ntlike-dism-ps-");

    public PowerShellHarness()
    {
        File.WriteAllText(FakeDism, FakeDismScript.Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(FakeDism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// <c>pwsh</c> et <c>/bin/sh</c> sont disponibles (hors Windows). Avec <c>NTLIKE_REQUIRE_PWSH=1</c> (CI),
    /// l'absence de <c>pwsh</c> fait échouer le test au lieu de l'ignorer.
    /// </summary>
    public static bool Available
    {
        get
        {
            if (OperatingSystem.IsWindows() || !File.Exists("/bin/sh"))
            {
                return false;
            }

            if (ScriptChecks.PowerShellAvailable)
            {
                return true;
            }

            if (Environment.GetEnvironmentVariable("NTLIKE_REQUIRE_PWSH") == "1")
            {
                throw new InvalidOperationException("pwsh est requis (NTLIKE_REQUIRE_PWSH=1) mais introuvable.");
            }

            return false;
        }
    }

    public string Root => _directory.FullName;

    public string FakeDism => Path.Combine(Root, "fake-dism.sh");

    public string DismLog => Path.Combine(Root, "dism.log");

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>Crée un fichier (et ses dossiers) avec le contenu donné.</summary>
    public string CreateFile(string content, params string[] parts)
    {
        var path = PathOf(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>Crée un fichier binaire (et ses dossiers).</summary>
    public string CreateFile(byte[] content, params string[] parts)
    {
        var path = PathOf(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Sortie affichée par le faux dism.exe à chaque appel.</summary>
    public void SetDismOutput(string text) => File.WriteAllText(PathOf("output.txt"), text);

    /// <summary>
    /// Exécute <paramref name="body"/> après les variables (<c>$NtlDism</c>, <c>$NtlDismLog</c>, puis celles données)
    /// et les fonctions communes, dans un <c>try</c> : une exception produit la ligne <c>ERROR:message</c>.
    /// </summary>
    public PowerShellRun Run(string body, int dismExitCode = 0, IReadOnlyDictionary<string, object?>? variables = null)
    {
        var script = new StringBuilder()
            .Append("$NtlDism = ").Append(ImagePlanner.PowerShellLiteral(FakeDism)).Append('\n')
            .Append("$NtlDismLog = ").Append(ImagePlanner.PowerShellLiteral(DismLog)).Append('\n');
        foreach (var (name, value) in variables ?? new Dictionary<string, object?>())
        {
            script.Append('$').Append(name).Append(" = ").Append(ImagePlanner.PowerShellValue(value)).Append('\n');
        }

        script.Append(EmbeddedTemplates.ReadText("Dism/Common.ps1")).Append('\n')
            .Append("try {\n").Append(body).Append("\n}\ncatch {\n    Write-Output ('ERROR:' + $_.Exception.Message)\n}\n");
        return RunScript(script.ToString(), dismExitCode);
    }

    /// <summary>Exécute un script complet (par exemple celui d'une action du plan).</summary>
    public PowerShellRun RunScript(string script, int dismExitCode = 0)
    {
        var path = PathOf("test.ps1");
        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        File.Delete(PathOf("calls.txt"));

        var start = new ProcessStartInfo("pwsh", ["-NoProfile", "-NonInteractive", "-File", path])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Root,
        };
        start.Environment["NTL_FAKE_DIR"] = Root;
        start.Environment["NTL_FAKE_EXIT"] = dismExitCode.ToString(CultureInfo.InvariantCulture);
        start.Environment["NO_COLOR"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Impossible de lancer pwsh.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Script PowerShell trop long.");
        }

        return new PowerShellRun(process.ExitCode, output.Result, error.Result, ReadCalls());
    }

    public void Dispose() => _directory.Delete(recursive: true);

    private List<IReadOnlyList<string>> ReadCalls()
    {
        var calls = new List<IReadOnlyList<string>>();
        var path = PathOf("calls.txt");
        if (!File.Exists(path))
        {
            return calls;
        }

        var current = new List<string>();
        foreach (var line in File.ReadAllLines(path))
        {
            if (line == "--")
            {
                calls.Add(current);
                current = [];
            }
            else
            {
                current.Add(line);
            }
        }

        return calls;
    }
}

/// <summary>Résultat d'un script : code de sortie, sorties et appels du faux dism.exe.</summary>
internal sealed record PowerShellRun(int ExitCode, string Output, string Error, IReadOnlyList<IReadOnlyList<string>> Calls)
{
    private IEnumerable<string> Lines => Output.Split('\n').Select(l => l.TrimEnd('\r'));

    /// <summary>Lignes <c>R:valeur</c> écrites par le corps du test.</summary>
    public IReadOnlyList<string> Results => Lines.Where(l => l.StartsWith("R:", StringComparison.Ordinal)).Select(l => l[2..]).ToList();

    /// <summary>Première ligne du message de l'exception interceptée, ou null.</summary>
    public string? Failure => Lines.FirstOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal))?[6..];

    public void AssertSucceeded() =>
        Assert.True(ExitCode == 0 && Failure is null, $"Échec du script (code {ExitCode}) :\n{Output}\n{Error}");
}
