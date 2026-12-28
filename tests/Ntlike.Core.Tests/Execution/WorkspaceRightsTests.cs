using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Un autre compte de l'ordinateur ne peut ni lire ni changer ce que NTLike écrit dans l'espace de travail.</summary>
public sealed class WorkspaceRightsTests : IDisposable
{
    private readonly TempDirectory _directory = new("ntlike-droits-");

    private string Root => _directory.Combine("NTLike");

    public void Dispose() => _directory.Dispose();

    // ----- Moteur -----

    /// <summary>Système de fichiers en mémoire qui note les dossiers réservés.</summary>
    private sealed class RecordingFileSystem(IFileSystem inner, List<string> operations, string? note = null) : IFileSystem
    {
        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void CreateDirectory(string path)
        {
            operations.Add("créer " + path);
            inner.CreateDirectory(path);
        }

        public void WriteAllText(string path, string content, TextFileEncoding encoding) => inner.WriteAllText(path, content, encoding);

        public string ReadAllText(string path) => inner.ReadAllText(path);

        public void Copy(string source, string destination, bool recurse, bool overwrite) => inner.Copy(source, destination, recurse, overwrite);

        public void Delete(string path, bool recurse) => inner.Delete(path, recurse);

        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => inner.EnumerateFiles(directory, searchPattern, recurse);

        public string? RestrictDirectory(string path, bool contents)
        {
            operations.Add((contents ? "réserver avec contenu " : "réserver ") + path);
            return note;
        }
    }

    private static async Task<List<string>> Run(ExecutionOptions options, InMemoryFileSystem files, params PlanAction[] actions)
    {
        var operations = new List<string>();
        var executor = new PlanExecutor(new FakeProcessRunner(), new RecordingFileSystem(files, operations), new FakeDismService());
        Assert.True((await executor.ExecuteAsync(TestPlans.Plan(TestPlans.Step("etape", actions)), options)).Success);
        return operations;
    }

    [Fact]
    public async Task Folders_are_restricted_before_anything_is_written_in_them()
    {
        var operations = await Run(
            new ExecutionOptions(),
            new InMemoryFileSystem().AddFile(@"C:\NTLike\Media\sources\install.wim").AddDirectory(@"C:\NTLike\Mount\Install").AddDirectory(@"C:\NTLike\Documents"),
            new CreateDirectoryAction(@"C:\NTLike\Output\FOG"),
            new WriteTextFileAction(@"C:\NTLike\Media\autounattend.xml", "<x/>") { Sensitive = true },
            new PowerShellAction("exit 0"),
            new WriteTextFileAction(@"C:\Ailleurs\note.txt", "x"));

        Assert.Equal(
            [
                @"réserver avec contenu C:\NTLike\Media",
                @"réserver C:\NTLike\Mount",
                @"réserver avec contenu C:\NTLike\Output",
                @"créer C:\NTLike\Output\FOG",
                @"réserver avec contenu C:\NTLike\Temp",
                @"créer C:\NTLike\Temp\Scripts",
                @"créer C:\Ailleurs",
            ],
            operations);
    }

    [Fact]
    public async Task Simulation_restricts_nothing() =>
        Assert.Empty(await Run(new ExecutionOptions { WhatIf = true }, new InMemoryFileSystem().AddDirectory(@"C:\NTLike\Media"), new CreateDirectoryAction(@"C:\NTLike\Output")));

    [Fact]
    public async Task A_disk_without_rights_gives_one_line_in_the_log()
    {
        var log = _directory.Combine("journal.log");
        var files = new InMemoryFileSystem().AddDirectory(@"C:\NTLike\Media").AddDirectory(@"C:\NTLike\Output").AddDirectory(@"C:\NTLike\Temp");
        var executor = new PlanExecutor(new FakeProcessRunner(), new RecordingFileSystem(files, [], "Droits non pris en charge."), new FakeDismService());

        var result = await executor.ExecuteAsync(TestPlans.Plan(TestPlans.Step("etape", new CreateDirectoryAction(@"C:\NTLike\Logs"))), new ExecutionOptions { LogFile = log });

        Assert.True(result.Success, result.Error);
        Assert.Single(File.ReadAllLines(log), l => l.Contains("Droits non pris en charge.", StringComparison.Ordinal));
    }

    // ----- Fichier tenu -----

    [Fact]
    public void A_held_file_is_new_and_cannot_be_changed_while_it_is_used()
    {
        var path = _directory.Combine("etape.ps1");
        File.WriteAllText(path, "préparé par un autre");

        using (new PhysicalFileSystem().WriteHeldText(path, "exit 0 # é", TextFileEncoding.Utf8Bom))
        {
            Assert.Equal(TextFileEncodings.GetBytes("exit 0 # é", TextFileEncoding.Utf8Bom, path), File.ReadAllBytes(path));
            Assert.Throws<IOException>(() => new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None));
        }

        File.WriteAllText(path, "libre");
    }

    // ----- Script exporté -----

    [Fact]
    public void Exported_script_compiles_the_rights_with_the_compiler_of_Windows_PowerShell()
    {
        if (!ScriptRuntime.Available())
        {
            return;
        }

        var script = new PowerShellScriptExporter().Export(TestPlans.Plan(TestPlans.Step("etape", new MessageAction("Bonjour"))), new ScriptExportOptions { RequireAdministrator = false });
        const string start = "$script:NtlFolderRightsSource = @'";
        var from = script.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from > 0);
        var source = script[from..(script.IndexOf("\n'@", from, StringComparison.Ordinal) + 3)];

        var run = ScriptRuntime.Run(
            source + "\r\nAdd-Type -TypeDefinition $script:NtlFolderRightsSource -IgnoreWarnings -CompilerOptions '/langversion:5'\r\n'type : ' + [Ntlike.Core.Execution.FolderRights].FullName\r\n",
            _directory,
            []);

        Assert.True(run.ExitCode == 0 && run.Output.Contains("type : Ntlike.Core.Execution.FolderRights", StringComparison.Ordinal), run.ToString());
    }

    // ----- Vrais droits (Windows) -----

    [SupportedOSPlatform("windows")]
    private static string Sid(WellKnownSidType type) => new SecurityIdentifier(type, null).Value;

    /// <summary>Comptes auxquels un élément accorde un accès, avec les droits de chacun.</summary>
    [SupportedOSPlatform("windows")]
    private static Dictionary<string, FileSystemRights> Granted(string path)
    {
        FileSystemSecurity security = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
        return security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow)
            .GroupBy(r => r.IdentityReference.Value)
            .ToDictionary(g => g.Key, g => g.Aggregate((FileSystemRights)0, (all, r) => all | r.FileSystemRights));
    }

    [SupportedOSPlatform("windows")]
    private static void AssertRestricted(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var granted = Granted(path);
        Assert.Equal(FileSystemRights.FullControl, granted[Sid(WellKnownSidType.LocalSystemSid)]);
        Assert.Equal(FileSystemRights.FullControl, granted[Sid(WellKnownSidType.BuiltinAdministratorsSid)]);
        if (!identity.IsSystem)
        {
            Assert.Equal(elevated ? FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize : FileSystemRights.FullControl, granted[identity.User!.Value]);
        }

        Assert.Equal(identity.IsSystem ? 2 : 3, granted.Count);
    }

    /// <summary>Un dossier où tout le monde peut écrire, comme ceux qu'un disque C: donne à ses utilisateurs.</summary>
    [SupportedOSPlatform("windows")]
    private static void Open(string path)
    {
        var directory = Directory.CreateDirectory(path);
        var security = directory.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void A_new_workspace_is_restricted_as_a_whole()
    {
        Open(_directory.FullName);

        Assert.Null(new PhysicalFileSystem().RestrictDirectory(Path.Combine(Root, "Logs"), contents: true));
        Directory.CreateDirectory(Path.Combine(Root, "Media", "sources"));
        File.WriteAllText(Path.Combine(Root, "Media", "autounattend.xml"), "x");

        AssertRestricted(Root);
        AssertRestricted(Path.Combine(Root, "Logs"));
        AssertRestricted(Path.Combine(Root, "Media", "sources"));
        AssertRestricted(Path.Combine(Root, "Media", "autounattend.xml"));
        Assert.Contains(Sid(WellKnownSidType.AuthenticatedUserSid), Granted(_directory.FullName).Keys);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void A_download_creates_a_restricted_workspace_and_leaves_other_folders_alone()
    {
        Open(_directory.FullName);
        var chosen = _directory.Combine("Partage");

        WorkspaceFolders.Prepare(Path.Combine(Root, "Images", "Windows 11"), Root);
        WorkspaceFolders.Prepare(chosen, Root);

        AssertRestricted(Root);
        AssertRestricted(Path.Combine(Root, "Images"));
        Assert.False(Directory.Exists(chosen));
    }

    private PlanAction[] ExistingWorkspace()
    {
        foreach (var file in new[] { @"Media\sources\install.wim", @"Temp\Scripts\ancien.ps1", @"Documents\note.txt", @"Mount\Install\Windows\explorer.exe" })
        {
            var path = Path.Combine([Root, .. file.Split('\\')]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }

        Directory.CreateDirectory(Path.Combine(Root, "Mount", "Boot"));
        return [new WriteTextFileAction(WinPath.Combine(Root, "Output", "secret.xml"), "x"), new PowerShellAction("exit 0")];
    }

    [SupportedOSPlatform("windows")]
    private void AssertExistingWorkspaceIsRestricted()
    {
        AssertRestricted(Path.Combine(Root, "Media"));
        AssertRestricted(Path.Combine(Root, "Media", "sources", "install.wim"));
        AssertRestricted(Path.Combine(Root, "Temp", "Scripts"));
        AssertRestricted(Path.Combine(Root, "Temp", "Scripts", "ancien.ps1"));
        AssertRestricted(Path.Combine(Root, "Output", "secret.xml"));
        AssertRestricted(Path.Combine(Root, "Mount"));
        AssertRestricted(Path.Combine(Root, "Mount", "Boot"));

        // Rien d'autre n'est touché : la racine, les dossiers de l'utilisateur, une image montée.
        var everyone = Sid(WellKnownSidType.AuthenticatedUserSid);
        Assert.Contains(everyone, Granted(Root).Keys);
        Assert.Contains(everyone, Granted(Path.Combine(Root, "Documents", "note.txt")).Keys);
        Assert.Contains(everyone, Granted(Path.Combine(Root, "Mount", "Install")).Keys);
        Assert.Contains(everyone, Granted(Path.Combine(Root, "Mount", "Install", "Windows", "explorer.exe")).Keys);
    }

    private BuildPlan ExistingWorkspacePlan() => new() { Layout = new WorkspaceLayout(Root), Steps = [TestPlans.Step("etape", ExistingWorkspace())] };

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public async Task An_existing_workspace_has_only_its_own_folders_restricted()
    {
        Open(Root);
        var executor = new PlanExecutor(new ProcessRunner(), new PhysicalFileSystem(), new FakeDismService());

        var result = await executor.ExecuteAsync(ExistingWorkspacePlan());

        Assert.True(result.Success, result.Error);
        AssertExistingWorkspaceIsRestricted();
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void The_exported_script_gives_the_same_rights()
    {
        Open(Root);
        var plan = ExistingWorkspacePlan();
        var file = _directory.Combine("construction.ps1");
        File.WriteAllText(file, new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { RequireAdministrator = false }), new System.Text.UTF8Encoding(true));

        // Réserver le verrou du script à cet essai, même si le test DISM s'exécute en parallèle.
        var start = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{file}\"")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        start.Environment["ProgramData"] = _directory.Combine("ProgramData");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, output);
        AssertExistingWorkspaceIsRestricted();
        Assert.DoesNotContain("AVERT", File.ReadAllText(Path.Combine(Root, "Logs", "ntlike-script.log")), StringComparison.Ordinal);
    }
}
