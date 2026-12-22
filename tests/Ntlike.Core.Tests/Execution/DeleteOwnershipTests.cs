using System.Runtime.Versioning;
using System.Security.AccessControl;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Utilities;
using static Ntlike.Core.Tests.Execution.ScriptRuntime;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Suppression avec prise de possession (<see cref="DeletePathAction.TakeOwnership"/>) d'un dossier qui contient des liens. Les
/// jonctions d'une image Windows ont une cible absolue (<c>C:\Users\Public\Music</c>…) : <c>takeown /R</c> et <c>icacls /T</c>
/// pourraient les suivre jusque dans les dossiers de l'ordinateur de construction.
/// </summary>
public sealed class DeleteOwnershipTests : IDisposable
{
    private readonly TempDirectory _directory = new("ntlike-liens-");
    private readonly FakeProcessRunner _runner = new();
    private readonly RecordingObserver _observer = new();

    public DeleteOwnershipTests()
    {
        _runner.On("choice", FakeProcessRunner.Exit(255, "[O,N]?"));
    }

    public void Dispose() => _directory.Dispose();

    /// <summary>Dossier de l'ordinateur, hors de l'image, visé par les liens.</summary>
    private string Host => _directory.Combine("ordinateur", "Music");

    private string Kept => Path.Combine(Host, "à garder.txt");

    private string Documents => _directory.Combine("image", "Documents");

    private string TopLevelLink => _directory.Combine("image", "Lien");

    private Task<ExecutionResult> Execute(IFileSystem files, params PlanAction[] actions) =>
        new PlanExecutor(_runner, files, new FakeDismService()).ExecuteAsync(TestPlans.Plan(TestPlans.Step("suppression", actions)), observer: _observer);

    /// <summary>Image avec un lien à chaque niveau ; faux si le système refuse de créer des liens.</summary>
    private bool CreateImage()
    {
        Directory.CreateDirectory(Host);
        File.WriteAllText(Kept, "données de l'ordinateur");
        Directory.CreateDirectory(Path.Combine(Documents, "sous", "profond"));
        File.WriteAllText(Path.Combine(Documents, "a.txt"), "a");
        File.WriteAllText(Path.Combine(Documents, "sous", "b.txt"), "b");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(Documents, "My Music"), Host);
            Directory.CreateSymbolicLink(Path.Combine(Documents, "sous", "profond", "Ma musique"), Host);
            File.CreateSymbolicLink(Path.Combine(Documents, "sous", "fichier lié.txt"), Kept);
            Directory.CreateSymbolicLink(TopLevelLink, Host);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static IEnumerable<string> LinksIn(string directory) =>
        new DirectoryInfo(directory).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = false })
            .SelectMany(e => e.LinkTarget is not null ? [e.FullName] : e is DirectoryInfo d ? LinksIn(d.FullName) : []);

    [Fact]
    public void Links_of_a_folder_are_removed_at_every_level_and_their_targets_are_kept()
    {
        if (!CreateImage())
        {
            return;
        }

        var files = new PhysicalFileSystem();

        Assert.Equal(4, LinksIn(_directory.Combine("image")).Count());
        Assert.True(files.IsLink(TopLevelLink));
        Assert.True(files.IsLink(Path.Combine(Documents, "sous", "fichier lié.txt")));
        Assert.False(files.IsLink(Documents));
        Assert.False(files.IsLink(Path.Combine(Documents, "a.txt")));
        Assert.False(files.IsLink(_directory.Combine("absent")));

        Assert.Null(files.DeleteLinks(Documents));

        Assert.Empty(LinksIn(Documents));
        Assert.True(File.Exists(Path.Combine(Documents, "sous", "b.txt")));
        Assert.True(Directory.Exists(Path.Combine(Documents, "sous", "profond")));
        Assert.Equal("données de l'ordinateur", File.ReadAllText(Kept));

        // Un lien, un fichier ou un chemin absent : rien à faire, et le lien n'est ni suivi ni supprimé.
        Directory.CreateSymbolicLink(Path.Combine(Host, "lien de l'ordinateur"), Documents);
        Assert.Null(files.DeleteLinks(TopLevelLink));
        Assert.Null(files.DeleteLinks(Kept));
        Assert.Null(files.DeleteLinks(_directory.Combine("absent")));
        Assert.True(files.IsLink(TopLevelLink));
        Assert.True(files.IsLink(Path.Combine(Host, "lien de l'ordinateur")));
    }

    [Fact]
    public async Task Links_are_removed_before_any_recursive_command()
    {
        if (!CreateImage())
        {
            return;
        }

        var remaining = new List<int>();
        _runner.OnAsync(r => r.FileName is "takeown.exe" or "icacls.exe", (_, _, _) =>
        {
            remaining.Add(LinksIn(Documents).Count());
            return Task.FromResult(FakeProcessRunner.Ok());
        });

        var result = await Execute(
            new PhysicalFileSystem(),
            new DeletePathAction(Documents) { TakeOwnership = true },
            new DeletePathAction(TopLevelLink) { TakeOwnership = true });

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Warnings);
        Assert.Equal([0, 0], remaining);
        Assert.Equal(
            [
                "cmd.exe /d /c \"choice <nul 2>nul\"",
                $"takeown.exe /F {CommandLine.QuoteAlways(Documents)} /A /R /D O",
                $"icacls.exe {CommandLine.QuoteAlways(Documents)} /grant *S-1-5-32-544:F /T /C /Q",
            ],
            _runner.CommandLines);
        Assert.Empty(Directory.GetFileSystemEntries(_directory.Combine("image")));
        Assert.Equal("données de l'ordinateur", File.ReadAllText(Kept));
    }

    /// <summary>
    /// Vrais <c>choice</c>, <c>takeown</c> et <c>icacls</c>, et une vraie jonction, dont la création n'exige aucun droit : ni le
    /// propriétaire ni les droits de sa cible ne changent. Sans droits d'administrateur, l'échec de <c>takeown /A</c> est toléré.
    /// </summary>
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task Windows_tools_leave_the_target_of_a_junction_unchanged()
    {
        Directory.CreateDirectory(Host);
        File.WriteAllText(Kept, "données de l'ordinateur");
        var folder = Path.Combine(Documents, "sous dossier");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var runner = new ProcessRunner();
        var files = new PhysicalFileSystem();
        var junction = Path.Combine(folder, "My Music");
        var created = await runner.RunAsync(new ProcessRequest("cmd.exe", $"/d /c mklink /J {CommandLine.QuoteAlways(junction)} {CommandLine.QuoteAlways(Host)}"));
        Assert.True(created.ExitCode == 0, created.StandardError);
        Assert.True(files.IsLink(junction));
        var before = Rights();

        var plan = TestPlans.Plan(TestPlans.Step("suppression", new DeletePathAction(Documents) { TakeOwnership = true }));
        var result = await new PlanExecutor(runner, files, new FakeDismService()).ExecuteAsync(plan);

        Assert.True(result.Success, result.Error);
        Assert.False(Directory.Exists(Documents));
        Assert.Equal("données de l'ordinateur", File.ReadAllText(Kept));
        Assert.Equal(before, Rights());

        // Propriétaire et droits de la cible et de son contenu.
        string Rights() => string.Join('\n', new FileSystemSecurity[] { new DirectoryInfo(Host).GetAccessControl(), new FileInfo(Kept).GetAccessControl() }
            .Select(security => security.GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access)));
    }

    [Fact]
    public async Task Refused_folder_gets_rights_alone_before_a_second_attempt()
    {
        const string protectedFolder = @"C:\NTLike\Mount\Install\Users\Public\Documents\Protégé";
        const string root = @"C:\NTLike\Mount\Install\Users\Public\Documents";
        var files = new RefusingFileSystem(protectedFolder, null).Add(protectedFolder);

        var result = await Execute(files, new DeletePathAction(root) { TakeOwnership = true });

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Warnings);
        Assert.Equal(
            [
                $"takeown.exe /F \"{protectedFolder}\" /A",
                $"icacls.exe \"{protectedFolder}\" /grant *S-1-5-32-544:F /C /Q",
                "cmd.exe /d /c \"choice <nul 2>nul\"",
                $"takeown.exe /F \"{root}\" /A /R /D O",
                $"icacls.exe \"{root}\" /grant *S-1-5-32-544:F /T /C /Q",
            ],
            _runner.CommandLines);
        Assert.False(files.DirectoryExists(root));
    }

    [Fact]
    public async Task Link_that_cannot_be_removed_forbids_the_recursive_commands()
    {
        const string root = @"C:\NTLike\Mount\Install\Users\Public\Documents";
        var files = new RefusingFileSystem(root, root).Add(root);

        var result = await Execute(files, new DeletePathAction(root) { TakeOwnership = true });

        Assert.True(result.Success, result.Error);
        Assert.Contains($"Un lien (jonction) contenu dans {root} n'a pas pu être supprimé", Assert.Single(result.Warnings));
        Assert.DoesNotContain(_runner.CommandLines, c => c.Contains("/R", StringComparison.Ordinal) || c.Contains("/T", StringComparison.Ordinal));
        Assert.Equal(2, _runner.CommandLines.Count(c => c == $"takeown.exe /F \"{root}\" /A"));
    }

    [Fact]
    public async Task Icacls_comes_from_the_tool_locator_in_both_modes()
    {
        const string icacls = @"C:\Windows\System32\icacls.exe";
        const string target = @"C:\NTLike\Mount\Install\Windows\notepad.exe";
        var files = new InMemoryFileSystem();
        files.AddFile(target);
        var plan = TestPlans.Plan(TestPlans.Step("suppression", new DeletePathAction(target) { TakeOwnership = true }));

        var result = await new PlanExecutor(_runner, files, new FakeDismService(), new TestTools { IcaclsPath = icacls }).ExecuteAsync(plan);

        Assert.True(result.Success, result.Error);
        Assert.Equal($"{icacls} \"{target}\" /grant *S-1-5-32-544:F /C /Q", _runner.CommandLines[^1]);

        if (!Available())
        {
            return;
        }

        Directory.CreateDirectory(Documents);
        var run = RunWithRecordedCommands(
            TestPlans.Plan(TestPlans.Step("suppression", new DeletePathAction(Documents) { TakeOwnership = true })),
            "function Test-Links { return 0 }",
            icacls);
        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.StartsWith($"{icacls} \"{Documents}\"", Lines(_directory.Combine("commandes.log"))[^1]);
    }

    [Fact]
    public void Exported_script_removes_the_links_before_any_recursive_command()
    {
        if (!Available() || !CreateImage())
        {
            return;
        }

        var plan = TestPlans.Plan(TestPlans.Step(
            "suppression",
            new DeletePathAction(Documents) { TakeOwnership = true },
            new DeletePathAction(TopLevelLink) { TakeOwnership = true }));

        var run = RunWithRecordedCommands(plan, $$"""
            function Test-Links {
                return @(Get-ChildItem -LiteralPath '{{Documents}}' -Recurse -Force | Where-Object { $_.LinkType }).Count
            }
            """);

        Assert.True(run.ExitCode == 0, run.ToString());
        Assert.DoesNotContain("AVERTISSEMENT", run.Output);
        Assert.Equal(
            [
                $"takeown.exe /F \"{Documents}\" /A /R /D O | 0",
                $"icacls.exe \"{Documents}\" /grant *S-1-5-32-544:F /T /C /Q | 0",
            ],
            Lines(_directory.Combine("commandes.log")));
        Assert.Empty(Directory.GetFileSystemEntries(_directory.Combine("image")));
        Assert.Equal("données de l'ordinateur", File.ReadAllText(Kept));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Exported_script_grants_rights_to_a_refused_folder_alone(int refusals)
    {
        if (!Available())
        {
            return;
        }

        var refused = Path.Combine(Documents, "protégé");
        Directory.CreateDirectory(refused);
        var plan = TestPlans.Plan(TestPlans.Step("suppression", new DeletePathAction(Documents) { TakeOwnership = true }));

        var run = RunWithRecordedCommands(plan, $$"""
            $script:Refusals = {{refusals}}
            function Test-Links { return $script:Refusals }
            function Remove-NtlLinks {
                param([string]$Path)
                if ($script:Refusals -gt 0) {
                    $script:Refusals--
                    return '{{refused}}'
                }
                return ''
            }
            """);

        Assert.True(run.ExitCode == 0, run.ToString());
        string[] alone = [$"takeown.exe /F \"{refused}\" /A | {refusals - 1}", $"icacls.exe \"{refused}\" /grant *S-1-5-32-544:F /C /Q | {refusals - 1}"];
        Assert.Equal(
            refusals == 1
                ? [.. alone, $"takeown.exe /F \"{Documents}\" /A /R /D O | 0", $"icacls.exe \"{Documents}\" /grant *S-1-5-32-544:F /T /C /Q | 0"]
                : [.. alone, $"takeown.exe /F \"{Documents}\" /A | 0", $"icacls.exe \"{Documents}\" /grant *S-1-5-32-544:F /C /Q | 0"],
            Lines(_directory.Combine("commandes.log")));
        Assert.Equal(refusals == 2, run.Output.Contains($"AVERTISSEMENT : Un lien (jonction) contenu dans {refused} n'a pas pu être supprimé", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Documents));
    }

    /// <summary>Exécute le script exporté ; chaque commande est consignée, suivie du nombre de liens restants, sans être lancée.</summary>
    private ScriptRun RunWithRecordedCommands(BuildPlan plan, string functions, string icacls = "icacls.exe")
    {
        var tools = new TestTools { PowerShellPath = Pwsh, IcaclsPath = icacls };
        var script = new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { RequireAdministrator = false, Tools = tools });
        return RunLocal(
            InsertBeforePlan(script, functions + $$"""

                $script:NtlYesAnswer = 'O'
                function Invoke-NtlProcess {
                    param([string]$FileName, [string]$Arguments, [string]$Description, [switch]$AllowFailure)
                    [System.IO.File]::AppendAllText('{{_directory.Combine("commandes.log")}}', $FileName + ' ' + $Arguments + ' | ' + (Test-Links) + "`n")
                }
                """),
            _directory);
    }

    /// <summary>Système de fichiers en mémoire dont <see cref="DeleteLinks"/> renvoie les réponses prévues, dans l'ordre.</summary>
    private sealed class RefusingFileSystem(params string?[] answers) : IFileSystem
    {
        private readonly InMemoryFileSystem _inner = new();
        private readonly Queue<string?> _answers = new(answers);

        public RefusingFileSystem Add(string directory)
        {
            _inner.AddDirectory(directory);
            return this;
        }

        public string? DeleteLinks(string directory) => _answers.Dequeue();

        public bool FileExists(string path) => _inner.FileExists(path);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public void CreateDirectory(string path) => _inner.CreateDirectory(path);

        public void WriteAllText(string path, string content, TextFileEncoding encoding) => _inner.WriteAllText(path, content, encoding);

        public string ReadAllText(string path) => _inner.ReadAllText(path);

        public void Copy(string source, string destination, bool recurse, bool overwrite) => _inner.Copy(source, destination, recurse, overwrite);

        public void Delete(string path, bool recurse) => _inner.Delete(path, recurse);

        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => _inner.EnumerateFiles(directory, searchPattern, recurse);
    }
}
