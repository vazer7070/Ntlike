using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Installed;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Media.Usb;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Trials;

namespace Ntlike.Core.Tests.Trials;

/// <summary>Machines d'essai par le vrai script d'Hyper-V, avec un faux module Hyper-V qui garde son état d'un script à l'autre.</summary>
public sealed class HyperVTrialHostTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-essai-");
    private readonly HyperVWorld _world;

    public HyperVTrialHostTests() => _world = new HyperVWorld(_folder.FullName);

    private HyperVTrialHost Host => new(_world, _world.Files, new TestTools { PowerShellPath = "pwsh" });

    private WorkspaceLayout Layout => new(_folder.FullName);

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void Scripts_AreValidForWindowsPowerShell()
    {
        Assert.Empty(ScriptChecks.PowerShell51Problems(HyperVTrialHost.Script("Create", new() { ["NtlName"] = "l'essai", ["NtlCopies"] = new[] { "a", "b" } })));
        foreach (var file in new[] { "Guest.ps1", "Maintenance.ps1", "Find-Secrets.ps1" })
        {
            Assert.Empty(ScriptChecks.PowerShell51Problems(Core.Catalog.EmbeddedTemplates.ReadText("Trials/" + file)));
        }
    }

    [UnixPowerShellFact]
    public async Task Status_SaysWhatIsMissing_AndEnablingNeverRestartsTheComputer()
    {
        var ready = await Host.ReadStatusAsync(Layout);
        Assert.Equal((TrialHostState.Ready, "Entreprise", null), (ready.State, Assert.Single(ready.Switches).Name, ready.Problem));

        _world.Set("Edition", "'Core'");
        Assert.Contains("n'a pas Hyper-V", (await Host.ReadStatusAsync(Layout)).Problem, StringComparison.Ordinal);
        _world.Set("Edition", "'Professional'");
        _world.Set("Service", "$null");
        _world.Set("Feature", "'Disabled'");
        Assert.Equal(TrialHostState.NotEnabled, (await Host.ReadStatusAsync(Layout)).State);
        _world.Set("Hypervisor", "$false");
        Assert.Equal(TrialHostState.NoVirtualization, (await Host.ReadStatusAsync(Layout)).State);
        _world.Set("Hypervisor", "$true");

        Assert.True(await Host.EnableAsync(Layout));
        Assert.Equal(["activer Microsoft-Hyper-V-All redémarrage=False"], _world.Calls().Distinct());
        Assert.Equal(TrialHostState.RestartRequired, (await Host.ReadStatusAsync(Layout)).State);
    }

    [UnixPowerShellFact]
    public async Task IsoMachine_IsCreatedStartedAndErased_WithItsOwnMarkOnly()
    {
        var machine = Machine() with { AnswerFile = Write("Essais/x/1/reponses/autounattend.xml", "<unattend/>"), DataDisk = new TrialDataDisk(120, First: true), AsksForKey = true };
        Assert.Empty(await Host.CreateAsync(machine, Layout));
        Assert.Equal(
        [
            "disque systeme.vhdx 80 Go",
            "disque donnees.vhdx 120 Go",
            "attacher donnees.vhdx ReadWrite",
            "détacher donnees.vhdx",
            "créer génération 2 mémoire 4096 commutateur ",
            $"processeurs {Math.Min(2, Environment.ProcessorCount)} points de contrôle Disabled False",
            "Secure Boot On MicrosoftWindows, ordre image.iso, systeme.vhdx",
            "TPM",
        ], _world.Calls());

        // Le témoin du second disque ne change pas tant que rien ne l'écrit.
        var before = await Host.FingerprintAsync(machine, Layout);
        Assert.Contains("temoin.bin", before, StringComparison.Ordinal);
        Assert.Equal(before, await Host.FingerprintAsync(machine, Layout));
        File.AppendAllText(Path.Combine(_folder.FullName, "faux", "volume-donnees.vhdx", "temoin.bin"), "x");
        Assert.NotEqual(before, await Host.FingerprintAsync(machine, Layout));

        _world.ClearCalls();
        Assert.Null(await Host.StartAsync(machine, fromMedia: true, Layout));
        Assert.Equal(["démarrer sur image.iso", "démarrée", "touche 32"], _world.Calls().Distinct());
        await Host.StopAsync(machine, cut: true, Layout);
        await Host.StopAsync(machine, cut: false, Layout);
        Assert.Equal("coupée", _world.Calls()[^1]);

        var found = Assert.Single(await Host.FindAsync(Layout));
        Assert.Equal((machine.Name, true, false), (found.Name, found.Busy, found.Kept));
        await Host.RemoveAsync(machine, Layout);
        Assert.Equal("effacée " + machine.Name, _world.Calls()[^1]);
        Assert.False(Directory.Exists(Path.Combine(_folder.FullName, "Essais", "x")));
        Assert.Empty(await Host.FindAsync(Layout));
    }

    /// <summary>Windows peut laisser hors connexion un disque qu'il attache : il est mis en ligne, et son témoin reste lisible ; sinon c'est dit.</summary>
    [UnixPowerShellFact]
    public async Task OfflineDisk_IsPutOnline_OrSaid()
    {
        var machine = Machine() with { DataDisk = new TrialDataDisk(120, First: true) };
        _world.Set("Offline", "$true");
        await Host.CreateAsync(machine, Layout);
        Assert.Equal(["attacher donnees.vhdx ReadWrite", "en ligne", "inscriptible", "détacher donnees.vhdx"], _world.Calls().Skip(2).Take(4));

        // Lu seulement, il garde sa protection.
        _world.ClearCalls();
        Assert.Contains("temoin.bin", await Host.FingerprintAsync(machine, Layout), StringComparison.Ordinal);
        Assert.Equal(["attacher donnees.vhdx ReadOnly", "en ligne", "détacher donnees.vhdx"], _world.Calls());

        _world.Fail = "Set-Disk";
        var error = await Assert.ThrowsAsync<TrialHostException>(() => Host.FingerprintAsync(machine, Layout));
        Assert.Contains("hors connexion", error.Message + error.Detail, StringComparison.Ordinal);
    }

    [UnixPowerShellTheory]
    [InlineData("'noir', 'message', 'message', 'noir', 'logo'", 3)]
    [InlineData("'logo', 'message', 'logo'", 2)]
    [InlineData("'noir'", 15)]
    [InlineData("", 15)]
    public async Task Keys_StopAsSoonAsThePromptIsGone(string screens, int keys)
    {
        // Au-delà, elles arriveraient dans l'installation de Windows, où elles ouvrent « Lien vers le support technique ».
        var machine = Machine() with { AsksForKey = true };
        await Host.CreateAsync(machine, Layout);
        _world.Set("Screens", $"@({screens})");
        _world.ClearCalls();
        await Host.StartAsync(machine, fromMedia: true, Layout);
        Assert.Equal(keys, _world.Calls().Count(c => c == "touche 32"));

        // Redémarrée sur son disque, elle ne demande plus rien.
        await Host.StopAsync(machine, cut: true, Layout);
        _world.ClearCalls();
        await Host.StartAsync(machine, fromMedia: false, Layout);
        Assert.DoesNotContain("touche 32", _world.Calls());
    }

    [Fact]
    public async Task PowerShellThatCannotStart_IsSaid()
    {
        // Absent, ou interdit par une stratégie : le vrai lanceur en fait la même exception.
        var host = new HyperVTrialHost(new ProcessRunner(), _world.Files, new TestTools { PowerShellPath = Path.Combine(_folder.FullName, "absent") });
        var error = await Assert.ThrowsAsync<TrialHostException>(() => host.ReadStatusAsync(Layout));
        Assert.Equal("Windows PowerShell n'a pas pu être lancé.", error.Message);
        Assert.Contains("absent", error.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DiskStillHeld_IsErasedAMomentLater_AndKeepsItsMarkOtherwise()
    {
        // Juste après l'effacement de la machine, Hyper-V ou un antivirus peut tenir un disque encore un instant.
        var folder = Path.Combine(_folder.FullName, "Essais", "x", "1");
        var files = new HeldFiles(_world.Files) { Held = "systeme.vhdx", Tries = 2 };
        var waits = 0;
        Task Wait(TimeSpan time)
        {
            waits++;
            return Task.CompletedTask;
        }

        void Prepare()
        {
            Directory.CreateDirectory(Path.Combine(folder, "Virtual Machines"));
            foreach (var name in new[] { "donnees.vhdx", "systeme.vhdx", Path.Combine("Virtual Machines", "x.vmcx") })
            {
                File.WriteAllText(Path.Combine(folder, name), "x");
            }

            File.WriteAllText(Path.Combine(folder, TrialMark.FileName), new TrialMark { Name = Machine().Name, Folder = Machine().Folder }.ToJson());
        }

        Prepare();
        await TrialFolders.DeleteAsync(files, Machine().Folder, Wait);
        Assert.Equal(2, waits);
        Assert.False(Directory.Exists(Path.GetDirectoryName(folder)));

        // Toujours tenu : le reste est effacé, et la marque permet de le retrouver.
        Prepare();
        files.Tries = int.MaxValue;
        await Assert.ThrowsAsync<TrialHostException>(() => TrialFolders.DeleteAsync(files, Machine().Folder, Wait));
        Assert.Equal([TrialMark.FileName, "systeme.vhdx"], Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(Machine().Name, Assert.Single(TrialFolders.Find(files, Layout)).Name);

        files.Tries = 0;
        await TrialFolders.DeleteAsync(files, Machine().Folder, Wait);
        Assert.False(Directory.Exists(folder));
    }

    [UnixPowerShellFact]
    public async Task AnotherMachine_IsNeverTouched_EvenWithTheNameOfATrial()
    {
        // Machine de l'utilisateur, nommée comme un essai, sans la marque de NTLike.
        _world.Set("Machines", "@{ 'NTLike-Essai-perso' = @{ Name = 'NTLike-Essai-perso'; Id = [guid]::NewGuid().ToString(); State = 'Running'; Notes = 'à moi'; Path = ''; Memory = 1GB; Drives = @(); Dvds = @() }; 'Serveur' = @{ Name = 'Serveur'; Id = [guid]::NewGuid().ToString(); State = 'Running'; Notes = '##ntlike-trial {\"name\":\"Serveur\"}'; Path = ''; Memory = 1GB; Drives = @(); Dvds = @() } }");
        Assert.Empty(await Host.FindAsync(Layout));
        foreach (var name in new[] { "NTLike-Essai-perso", "Serveur" })
        {
            var machine = Machine() with { Name = name };
            Assert.Contains("n'est pas une machine d'essai", (await Assert.ThrowsAsync<TrialHostException>(() => Host.StopAsync(machine, cut: true, Layout))).Message, StringComparison.Ordinal);
            await Assert.ThrowsAsync<TrialHostException>(() => Host.RemoveAsync(machine, Layout));
        }

        Assert.Empty(_world.Calls());
    }

    [UnixPowerShellFact]
    public async Task MachineThatCouldNotBeErased_IsNoLongerAtWork_AndAFailedKeepIsNotKept()
    {
        var machine = Machine();
        await Host.CreateAsync(machine, Layout);
        Assert.True(Assert.Single(await Host.FindAsync(Layout)).Busy);

        // L'effacement échoue : l'essai est fini quand même, la machine peut être effacée depuis la page.
        _world.Fail = "Remove-VM";
        await Assert.ThrowsAsync<TrialHostException>(() => Host.RemoveAsync(machine, Layout));
        _world.Fail = null;
        Assert.False(Assert.Single(await Host.FindAsync(Layout)).Busy);
        await Host.RemoveAsync(machine, Layout);

        await Host.CreateAsync(machine, Layout);
        _world.Fail = "Mark";
        await Assert.ThrowsAsync<TrialHostException>(() => Host.KeepAsync(machine, Layout));
        _world.Fail = null;
        Assert.True(Assert.Single(await Host.FindAsync(Layout)) is { Kept: false, Busy: false });
        Assert.DoesNotContain("\"kept\":true", File.ReadAllText(_world.Local(machine.Folder + @"\essai.json")), StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public async Task InterruptedTrial_IsFound_AndAKeptMachineStays()
    {
        var (cut, kept) = (Machine(), Machine(2));
        await Host.CreateAsync(cut, Layout);
        await Host.CreateAsync(kept, Layout);
        File.WriteAllText(_world.Local(kept.AnswerDisc), "mots de passe");
        await Host.KeepAsync(kept, Layout);
        Assert.False(File.Exists(_world.Local(kept.AnswerDisc)));

        // Le programme de ces machines n'existe plus.
        var next = new HyperVTrialHost(_world, _world.Files, new TestTools { PowerShellPath = "pwsh" }) { IsAlive = _ => false };
        var found = await next.FindAsync(Layout);
        Assert.Equal([(cut.Name, false, false), (kept.Name, true, false)], found.OrderBy(f => f.Name).Select(f => (f.Name, f.Kept, f.Busy)));
        var runner = new TrialRunner(next, new NoDisk(), _world.Files, new TrialStore(_world.Files));
        Assert.Equal(cut.Name, Assert.Single(await runner.CleanAsync(Layout)).Name);
        Assert.False(Directory.Exists(_world.Local(cut.Folder)));
        Assert.True(File.Exists(_world.Local(kept.SystemDisk)));

        // Machine effacée à la main : son dossier, lui, est retrouvé.
        _world.Set("Machines", "@{}");
        Assert.Equal(kept.Name, Assert.Single(await next.FindAsync(Layout)).Name);
        await next.RemoveAsync((await next.FindAsync(Layout))[0], Layout);
        Assert.False(Directory.Exists(_world.Local(kept.Folder)));
    }

    [UnixPowerShellFact]
    public async Task Disk_IsNeverModified_AndAFailedCreationLeavesNoMachine()
    {
        var disk = Machine() with { Media = TrialMediaKind.Disk, MediaPath = _world.Windows("image.vhdx"), AnswerFile = Write("Essais/x/1/reponses/unattend.xml", "<unattend/>") };
        Directory.CreateDirectory(Path.Combine(_folder.FullName, "faux", "volume-systeme.vhdx", "Windows", "System32"));
        await Host.CreateAsync(disk, Layout);
        Assert.Equal("disque systeme.vhdx enfant de image.vhdx", _world.Calls()[0]);
        Assert.True(File.Exists(Path.Combine(_folder.FullName, "faux", "volume-systeme.vhdx", "Windows", "Panther", "unattend.xml")));
        await Host.RemoveAsync(disk, Layout);

        // Un disque Linux est lu une fois la machine éteinte : il est copié.
        _world.ClearCalls();
        var linux = Machine() with { System = PresetSystem.Linux, Media = TrialMediaKind.Disk, MediaPath = _world.Windows("image.vhdx"), Hardware = new TrialHardware { MemoryMb = 2048, Processors = 1, DiskSizeGb = 20, SecureBoot = TrialSecureBoot.MicrosoftUefiCa, Tpm = true, Switch = "Entreprise" } };
        _world.Fail = "TPM";
        Assert.Equal("Sans puce TPM : Pas de gardien local.", Assert.Single(await Host.CreateAsync(linux, Layout)));
        Assert.Equal("copie de image.vhdx", _world.Calls()[0]);
        Assert.Contains("créer génération 2 mémoire 2048 commutateur Entreprise", _world.Calls());
        Assert.Contains("Secure Boot On MicrosoftUEFICertificateAuthority, ordre systeme.vhdx", _world.Calls());
        await Host.RemoveAsync(linux, Layout);

        _world.Fail = "New-VM";
        Assert.Equal("La machine virtuelle est refusée.", (await Assert.ThrowsAsync<TrialHostException>(() => Host.CreateAsync(Machine(), Layout))).Message);
    }

    [UnixPowerShellFact]
    public async Task LowMemory_IsReducedForAnInstallationThatAcceptsIt()
    {
        _world.Set("Memory", "3000");
        await Host.CreateAsync(Machine(), Layout);
        Assert.Equal("2816 Mo de mémoire au lieu de 4096", await Host.StartAsync(Machine(), fromMedia: true, Layout));
    }

    [UnixPowerShellFact]
    public async Task LowMemory_IsReduced_AndSaid()
    {
        _world.Set("Memory", "3000");
        await Host.CreateAsync(Machine(), Layout);

        // Une installation qui exige sa mémoire la garde ; une fois faite, Windows démarre avec moins.
        var strict = Machine() with { LeastMemoryMb = 4096 };
        await Assert.ThrowsAsync<TrialHostException>(() => Host.StartAsync(strict, fromMedia: true, Layout));
        Assert.Equal("2816 Mo de mémoire au lieu de 4096", await Host.StartAsync(strict, fromMedia: false, Layout));
    }

    [UnixPowerShellFact]
    public async Task Guest_AnswersWithTheAccountOfThePreset_AndPasswordsStayOutOfScripts()
    {
        var machine = Machine();
        await Host.CreateAsync(machine, Layout);
        await Host.StartAsync(machine, fromMedia: false, Layout);
        TrialAccount[] accounts = [new("ancien", "Faux-1234"), new("admin", "Secret-9876")];
        _world.Set("Refused", "@('.\\ancien:Faux-1234', 'ancien:Faux-1234')");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(_world.Local(machine.LogDirectory.Replace("%SystemRoot%", _folder.FullName, StringComparison.Ordinal))).FullName, "PostSetup.log"), "en cours");

        var state = await Host.ReadAsync(machine, accounts, Layout);
        Assert.Equal((TrialGuestAnswer.Ok, "Windows 11 Pro 10.0.26200", "PC-ESSAI", "00155D010203"), (state.Answer, state.System, state.Name, state.Address));
        Assert.True(state.Guest is { PostSetupRunning: true, PostSetupDone: false, User: @"PC\admin" });
        Assert.Contains("session .\\admin", _world.Calls());

        // Le travail reçoit ses fichiers, ses arguments et ses secrets, puis rien ne reste.
        var update = Write("kb.msu", "x");
        var json = await Host.RunAsync(machine, accounts, new TrialGuestJob
        {
            Main = "main.ps1",
            Arguments = "-Name \"été\"",
            Files = new Dictionary<string, string>
            {
                ["main.ps1"] = "param($Name) $text = [Environment]::GetEnvironmentVariable('NTL_SECRET_0'); $r = @{ name = $Name; secret = $text.Length; files = @(Get-ChildItem -LiteralPath $PSScriptRoot | ForEach-Object Name) }; [Console]::Out.WriteLine('bavard'); [Console]::Out.WriteLine('##ntlike result ' + [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $r -Compress))))",
            },
            Copies = [update],
            Secrets = new Dictionary<string, string> { ["Mot de passe"] = "Cherche-55" },
        }, Layout);
        Assert.Contains("\"secret\":10", json, StringComparison.Ordinal);
        Assert.Contains("été", json, StringComparison.Ordinal);
        Assert.Contains("kb.msu", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.GetDirectories(_folder.FullName), d => Path.GetFileName(d).StartsWith(TrialMachine.Prefix, StringComparison.Ordinal));
        Assert.DoesNotContain(Directory.GetFiles(_folder.FullName, "*.ps1", SearchOption.AllDirectories), f => !f.Contains("faux", StringComparison.Ordinal));
        Assert.DoesNotContain(_world.Scripts, s => s.Contains("9876", StringComparison.Ordinal) || s.Contains("Cherche-55", StringComparison.Ordinal));

        var error = await Assert.ThrowsAsync<TrialHostException>(() => Host.RunAsync(machine, accounts, new TrialGuestJob { Main = "main.ps1", Files = new Dictionary<string, string> { ["main.ps1"] = "Write-Output 'avant la fin'; exit 3" } }, Layout));
        Assert.Contains("code 3", error.Message + error.Detail, StringComparison.Ordinal);

        _world.Set("Refused", "@('*')");
        Assert.Equal(TrialGuestAnswer.Unreachable, (await Host.ReadAsync(machine, accounts, Layout)).Answer);
        Assert.Equal(TrialGuestAnswer.NoAccount, (await Host.ReadAsync(machine, [], Layout)).Answer);
        _world.Set("Machines", "@{}");
        Assert.False((await Host.ReadAsync(machine, accounts, Layout)).Exists);
    }

    /// <summary>
    /// Redémarrage final : la clé volatile dit s'il est encore à venir, quelle que soit l'horloge de la machine. Sans elle, un témoin daté du
    /// futur est celui d'un redémarrage passé : l'essai n'attend pas sa limite de temps.
    /// </summary>
    [UnixPowerShellFact]
    public async Task FinalRestart_IsPendingUntilWindowsRestarts_WhateverTheClockSays()
    {
        var machine = Machine();
        await Host.CreateAsync(machine, Layout);
        await Host.StartAsync(machine, fromMedia: false, Layout);
        TrialAccount[] accounts = [new("admin", "Secret-9876")];
        var mark = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder.FullName, "Setup", "NTLike", "State")).FullName, "PostSetup.restart");
        File.WriteAllText(mark, "x");
        async Task<bool> Pending(int? minutes, TimeSpan dated)
        {
            File.SetLastWriteTimeUtc(mark, DateTime.UtcNow + dated);
            _world.Set("Registry", minutes is { } since ? $"@{{ 'SOFTWARE\\NTLikeFinalRestart|Uptime' = ([Environment]::TickCount - {since * 60000}) }}" : "@{}");
            return (await Host.ReadAsync(machine, accounts, Layout)).Guest!.RestartPending;
        }

        Assert.True(await Pending(0, TimeSpan.FromHours(-7)));
        Assert.True(await Pending(0, TimeSpan.FromHours(7)));
        Assert.False(await Pending(11, TimeSpan.Zero));
        Assert.True(await Pending(null, TimeSpan.Zero));
        Assert.False(await Pending(null, TimeSpan.FromHours(7)));
        Assert.False(await Pending(null, TimeSpan.FromHours(-7)));
    }

    [UnixPowerShellFact]
    public async Task GuestScriptThatDoesNotEnd_IsStopped_SaidAsItIs_AndLeavesNothing()
    {
        var machine = Machine();
        await Host.CreateAsync(machine, Layout);
        await Host.StartAsync(machine, fromMedia: false, Layout);
        var job = new TrialGuestJob
        {
            Main = "main.ps1",
            Files = new Dictionary<string, string> { ["main.ps1"] = "[System.IO.File]::WriteAllText('" + _folder.FullName + "/numero', [string]$PID); [System.Threading.Thread]::Sleep(60000)" },
            Timeout = TimeSpan.FromSeconds(4),
        };
        var error = await Assert.ThrowsAsync<TrialHostException>(() => Host.RunAsync(machine, [new("admin", "Secret-9876")], job, Layout));
        Assert.Equal("Le script de la machine n'était pas fini après 4 s.", error.Message);
        Assert.DoesNotContain(Directory.GetDirectories(_folder.FullName), d => Path.GetFileName(d).StartsWith(TrialMachine.Prefix, StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(_folder.FullName, "numero")), System.Globalization.CultureInfo.InvariantCulture)));

        // Hyper-V a plus de temps que le script de la machine : c'est à lui de l'arrêter et d'effacer son dossier.
        Assert.True(_world.Timeouts[^1] > job.Timeout + TimeSpan.FromMinutes(5));
    }

    private TrialMachine Machine(int number = 1) => new()
    {
        Name = $"{TrialMachine.Prefix}20261229-100000-ABCDEF-{number}",
        Folder = _world.Windows($"Essais/x/{number}"),
        MediaPath = _world.Windows("image.iso"),
        Hardware = new TrialHardware { MemoryMb = 4096, Processors = 2, DiskSizeGb = 80, SecureBoot = TrialSecureBoot.Windows, Tpm = true },
    };

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return _world.Windows(name);
    }

    /// <summary>Un fichier résiste à ses premiers effacements ; celui d'un dossier efface tout le reste avant d'échouer, comme sous Windows.</summary>
    private sealed class HeldFiles(IFileSystem inner) : IFileSystem
    {
        public required string Held { get; init; }

        public int Tries { get; set; }

        public bool FileExists(string path) => inner.FileExists(path);

        public bool DirectoryExists(string path) => inner.DirectoryExists(path);

        public void CreateDirectory(string path) => inner.CreateDirectory(path);

        public void WriteAllText(string path, string content, TextFileEncoding encoding) => inner.WriteAllText(path, content, encoding);

        public string ReadAllText(string path) => inner.ReadAllText(path);

        public void Copy(string source, string destination, bool recurse, bool overwrite) => inner.Copy(source, destination, recurse, overwrite);

        public IEnumerable<string> EnumerateFiles(string directory, string searchPattern, bool recurse) => inner.EnumerateFiles(directory, searchPattern, recurse);

        public void Delete(string path, bool recurse)
        {
            var contents = inner.DirectoryExists(path) ? inner.EnumerateFiles(path, "*", recurse: true).ToList() : [path];
            if (Tries > 0 && contents.Exists(f => f.EndsWith(Held, StringComparison.Ordinal)))
            {
                Tries--;
                contents.Where(f => !f.EndsWith(Held, StringComparison.Ordinal)).ToList().ForEach(f => inner.Delete(f, recurse: false));
                throw new IOException("Le fichier est utilisé par un autre processus : " + Held);
            }

            inner.Delete(path, recurse);
        }
    }

    private sealed class NoDisk : ITrialDiskReader
    {
        public Task<TrialDiskReading> ReadAsync(TrialPlan plan, string disk, string reason, IPlanInputs? inputs = null, IReadOnlyDictionary<string, string>? searched = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }
}

/// <summary>Lance les vrais scripts sous pwsh, précédés du faux module Hyper-V ; les chemins y prennent la forme de cet ordinateur.</summary>
internal sealed partial class HyperVWorld : IProcessRunner
{
    private readonly string _root, _fake, _module;
    private readonly ProcessRunner _runner = new(Encoding.UTF8);

    public HyperVWorld(string root)
    {
        _root = root;
        _fake = Directory.CreateDirectory(Path.Combine(root, "faux")).FullName;
        _module = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Here())!, "FakeHyperV.ps1"));
        File.WriteAllText(Path.Combine(root, "image.iso"), "iso");
        File.WriteAllText(Path.Combine(root, "image.vhdx"), "disque");
        if (!OperatingSystem.IsWindows())
        {
            // Windows PowerShell de la machine.
            var shell = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "System32", "WindowsPowerShell", "v1.0")).FullName, "powershell.exe");
            File.WriteAllText(shell, "#!/bin/sh\nexec pwsh \"$@\"\n");
            var kill = Path.Combine(root, "System32", "taskkill.exe");
            File.WriteAllText(kill, "#!/bin/sh\nkill -9 \"$2\"\n");
            foreach (var program in new[] { shell, kill })
            {
                File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    public string? Fail { get; set; }

    public IFileSystem Files { get; } = LocalPathFileSystem.ForThisComputer();

    /// <summary>Scripts lancés.</summary>
    public List<string> Scripts { get; } = [];

    /// <summary>Leurs limites de temps.</summary>
    public List<TimeSpan?> Timeouts { get; } = [];

    public string Windows(string name) => Path.Combine(_root, name).Replace('/', '\\');

    public string Local(string path) => LocalPathFileSystem.PathForThisComputer(path);

    public async Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        var path = Local(Regex.Match(request.Arguments, "-File \"([^\"]+)\"").Groups[1].Value);
        var script = File.ReadAllText(path);
        Scripts.Add(script + request.Arguments);
        Timeouts.Add(request.Timeout);
        var prefix = Regex.Escape(_root.Replace('/', '\\'));
        script = Regex.Replace(script, prefix + @"[^'\r\n]*", m => m.Value.Replace('\\', '/'));
        script = script.Replace(@"'C:\Windows\Temp\NTLike-Essai-'", $"'{_root}/NTLike-Essai-'", StringComparison.Ordinal);

        // Ce que Linux n'a pas : compte de Windows et registre.
        script = script.Replace("[System.Security.Principal.WindowsIdentity]::GetCurrent()", "$null", StringComparison.Ordinal)
            .Replace(@"[Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\' + $Key, $Name, $null)", "if ($Fake.Registry) { $Fake.Registry[$Key + '|' + $Name] }", StringComparison.Ordinal);
        return await RunTextAsync(_module + "\n" + script, request.Environment, outputLine, cancellationToken);
    }

    /// <summary>Change l'état du faux Hyper-V.</summary>
    public void Set(string name, string value) => Do($"$Fake.{name} = {value}; Save-Fake");

    public void ClearCalls() => Do("$Fake.Calls = @(); Save-Fake");

    public IReadOnlyList<string> Calls() => [.. Do("$Fake.Calls").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)];

    private string Do(string command)
    {
        var result = RunTextAsync(_module + "\n" + command, null, null, default).GetAwaiter().GetResult();
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result.StandardOutput;
    }

    private async Task<ProcessResult> RunTextAsync(string script, IReadOnlyDictionary<string, string>? environment, Action<string>? outputLine, CancellationToken cancellationToken)
    {
        var file = Path.Combine(_fake, Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(file, "try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }\n" + script, new UTF8Encoding(true));
        var all = new Dictionary<string, string>(environment ?? new Dictionary<string, string>()) { ["NTL_FAKE"] = _fake, ["NTL_FAKE_FAIL"] = Fail ?? string.Empty, ["SystemRoot"] = _root };
        return await _runner.RunAsync(new ProcessRequest("pwsh", $"-NoLogo -NoProfile -NonInteractive -File \"{file}\"") { Environment = all }, outputLine, cancellationToken);
    }

    private static string Here([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;
}
