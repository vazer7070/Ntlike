using System.Text;
using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.PostSetup;

/// <summary>
/// Poste simulé dans un dossier temporaire : écrit la charge utile de l'édition courante, puis exécute réellement
/// PostSetup.ps1 avec <c>pwsh</c>. La racine, les journaux et les variables d'environnement sont redirigés, le redémarrage est
/// remplacé par une simulation.
/// </summary>
internal sealed class PostSetupSandbox : IDisposable
{
    private const string PayloadPrefix = PayloadConventions.RootInImage + @"\";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-postsetup-");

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
            var content = file.FileName == PostSetupPaths.PostSetupScriptName ? Patch(file.Content) : file.Content;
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

    public PowerShellRun Run()
    {
        var temp = Create("temp");
        var environment = new Dictionary<string, string>
        {
            ["TEMP"] = temp,
            ["TMP"] = temp,
            ["ProgramData"] = Create("programdata"),
            ["LOCALAPPDATA"] = Create("localappdata"),
        };
        if (!OperatingSystem.IsWindows())
        {
            environment["SystemRoot"] = Create("windows");
        }

        return PowerShellRunner.RunFile(Payload("Scripts", PostSetupPaths.PostSetupScriptName), environment);
    }

    public string Log() => File.ReadAllText(Path.Combine(Logs, "PostSetup.log"));

    public JsonElement Result()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Logs, "PostSetup.result.json")));
        return document.RootElement.Clone();
    }

    /// <summary>Nom et état de chaque étape, d'après PostSetup.result.json.</summary>
    public List<(string Name, string Status)> Steps() =>
        Result().GetProperty("steps").EnumerateArray()
            .Select(s => (s.GetProperty("name").GetString()!, s.GetProperty("status").GetString()!))
            .ToList();

    /// <summary>Contenu de tous les fichiers du dossier des journaux, transcriptions comprises.</summary>
    public IEnumerable<string> AllLogs() =>
        Directory.EnumerateFiles(Logs, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();

    /// <summary>Fichiers du poste simulé qui contiennent un texte, en UTF-8 ou en UTF-16.</summary>
    public IReadOnlyList<string> FilesContaining(string text)
    {
        var patterns = new[] { Encoding.UTF8.GetBytes(text), Encoding.Unicode.GetBytes(text) };
        return Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Where(f => File.ReadAllBytes(f) is var bytes && patterns.Any(p => bytes.AsSpan().IndexOf(p) >= 0))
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

    /// <summary>Redirige la racine et les journaux vers le poste simulé, simule le redémarrage et ajoute les doublures.</summary>
    private string Patch(string script)
    {
        var lines = script.Split("\r\n").ToList();
        Replace(lines, "$NtlikeRoot = ", "$NtlikeRoot = " + PowerShellLiteral.Quote(PayloadRoot));
        Replace(lines, "$NtlikeLogDir = ", "$NtlikeLogDir = " + PowerShellLiteral.Quote(Logs));
        var execution = lines.IndexOf("# ----- Exécution -----");
        Assert.True(execution > 0);
        lines.InsertRange(
            execution,
            [
                "function Invoke-NtlikeRestart { Write-NtlikeLog -Message ('Redémarrage simulé (demandé : {0})' -f $script:NtlikeRebootRequested) }",
                "$TestRoot = " + PowerShellLiteral.Quote(Root),
                .. _doubles.Split("\r\n"),
            ]);
        return string.Join("\r\n", lines);
    }

    private static void Replace(List<string> lines, string prefix, string replacement)
    {
        var index = Assert.Single(Enumerable.Range(0, lines.Count), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
        lines[index] = replacement;
    }
}
