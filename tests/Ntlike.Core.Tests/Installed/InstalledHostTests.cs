using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Dism.Planning;
using Ntlike.Core.Tests.Execution;
using Ntlike.Core.Tests.Inventory;
using Ntlike.Core.Tests.Media;

namespace Ntlike.Core.Tests.Installed;

/// <summary>Ouverture d'un Windows installé, scripts courts et leurs réponses, copie des ruches de l'ordinateur.</summary>
public sealed class InstalledHostTests : IDisposable
{
    private static readonly WorkspaceLayout Layout = new(@"D:\NTLike");

    private static readonly InstalledWindows Windows = new() { Root = @"C:\", Online = true, Computer = "PC-12", Build = 26200, EditionId = "Professional" };

    private readonly PowerShellHarness _ps = new();
    private readonly FakeProcessRunner _runner = new();
    private readonly InMemoryFileSystem _files = new();
    private readonly InMemoryRegistryEditor _registry = new();
    private readonly StubInventory _inventory = new();

    private InstalledHost Host => new(_runner, _files, new DefaultToolLocator(), _registry, _inventory);

    public void Dispose() => _ps.Dispose();

    [Fact]
    public async Task VirtualDisk_IsAttached_Read_AndDetachedWhenItIsNotWindows()
    {
        _inventory.Keys[@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion"] = [new("EditionID", RegistryValueType.String, "Enterprise"), new("CurrentBuildNumber", RegistryValueType.String, "26100"), new("UBR", RegistryValueType.DWord, "0x1a2b")];
        _inventory.Keys[@"HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName"] = [new("ComputerName", RegistryValueType.String, "VM-7")];
        _files.AddFile(@"F:\Windows\System32\config\SOFTWARE");
        _runner.On("disk-", FakeProcessRunner.Ok(Answer("""{"root":"F:\\","attached":true,"children":["poste_1.avhdx"]}""")));

        var opened = await Host.OpenAsync(@"D:\VM\poste.vhdx", Layout);
        Assert.Equal((@"D:\VM\poste.vhdx", "VM-7", "Enterprise", "26100.6699", false), (opened.Disk!.Path, opened.Windows.Computer, opened.Windows.EditionId, opened.Windows.Version, opened.Windows.Online));

        // Lire passe par un disque enfant ; seul un plan ouvre le disque lui-même.
        Assert.StartsWith(@"D:\NTLike\Temp\Installed\lecture-", opened.Disk.Copy, StringComparison.Ordinal);
        Assert.Equal("Modifier poste.vhdx rend inutilisable : poste_1.avhdx.", opened.Disk.Warning);
        Assert.Null((await Host.ReopenAsync(opened.Disk, write: true, Layout)).Copy);
        _runner.Requests.Clear();

        // Le script est supprimé après usage, et le disque détaché quand il n'a pas de Windows.
        Assert.DoesNotContain(_files.Files.Keys, f => f.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase));
        _files.Delete(@"F:\Windows\System32\config\SOFTWARE", recurse: false);
        await Assert.ThrowsAsync<InstalledHostException>(() => Host.OpenAsync(@"D:\VM\poste.vhdx", Layout));
        Assert.Equal(2, _runner.Requests.Count);
        await Assert.ThrowsAsync<InstalledHostException>(() => Host.OpenAsync(@"G:\", Layout));
    }

    [Fact]
    public async Task ScriptErrors_KeepTheSentenceOfWindows()
    {
        _runner.On("repair-", FakeProcessRunner.Exit(1, "ligne", "Accès refusé.\r\n"));
        var error = await Assert.ThrowsAsync<InstalledHostException>(() => Host.InspectAsync(RepairKind.Wmi, Windows, Layout));
        Assert.Equal("Accès refusé.", error.Message);

        _runner.On("updates-", FakeProcessRunner.Ok("rien"));
        Assert.Contains("rien répondu", (await Assert.ThrowsAsync<InstalledHostException>(() => Host.SearchUpdatesAsync(Layout))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutWindowsPowerShell_TheErrorSaysSo()
    {
        var host = new InstalledHost(new ProcessRunner(), _files, new TestSupport.TestTools { PowerShellPath = "ntlike-programme-absent.exe" }, _registry, _inventory);
        var error = await Assert.ThrowsAsync<InstalledHostException>(() => host.InspectAsync(RepairKind.Wmi, Windows, Layout));
        Assert.Equal("Windows PowerShell n'a pas pu être lancé.", error.Message);
        Assert.Contains("ntlike-programme-absent.exe", error.Detail, StringComparison.Ordinal);
    }

    [UnixPowerShellFact]
    public void Disk_ChoosesTheVolumeOfWindows_AndDetachesOtherwise()
    {
        var disk = _ps.CreateFile("x", "vm", "poste.vhdx");
        var copy = _ps.CreateFile("ancienne", "lecture-1.vhdx");
        File.SetLastWriteTime(copy, DateTime.Now.AddDays(-1));
        copy = _ps.PathOf("lecture-2.vhdx");
        _ps.CreateFile("x", @"volumeWindows\System32\config\SOFTWARE");
        var doubles = $$"""
            $script:Attached = $env:NTL_ATTACHED
            function Get-DiskImage { param($ImagePath) [pscustomobject]@{ Attached = $script:Attached -eq (Split-Path -Path $ImagePath -Leaf); Number = 4 } }
            function Mount-DiskImage { param($ImagePath, $Access, [switch]$NoDriveLetter) $script:Attached = Split-Path -Path $ImagePath -Leaf; [Console]::Error.WriteLine('attache ' + $script:Attached + ' ' + $Access) }
            function Dismount-DiskImage { param($ImagePath) [Console]::Error.WriteLine('détache ' + (Split-Path -Path $ImagePath -Leaf)); $script:Attached = '' }
            function Set-Partition { param([Parameter(ValueFromPipeline = $true)]$Partition, $NewDriveLetter) process { [Console]::Error.WriteLine('lettre ' + $NewDriveLetter) } }
            function Get-Disk { [pscustomobject]@{ IsOffline = $false; IsReadOnly = $false } }
            function Start-Sleep { }
            function Get-Partition { @([pscustomobject]@{ Size = 10; PartitionNumber = 3; DriveLetter = 'F' }, [pscustomobject]@{ Size = 90; PartitionNumber = 2; DriveLetter = 'E' }) }
            function Get-Volume { param([Parameter(ValueFromPipeline = $true)]$Partition) process { [pscustomobject]@{ FileSystem = 'NTFS'; Path = $(if ($Partition.PartitionNumber -eq $env:NTL_PART) { '{{_ps.PathOf("volume")}}' } else { '/absent' }) } } }

            """;
        string Script(bool attach, string? child = null, string? letter = null) => InstalledHost.Compose("Disk", InstalledHost.DiskVariables(disk, child, letter, attach))
            .Replace("$NtlDisk = [System.IO.Path]", doubles + "$NtlDisk = [System.IO.Path]", StringComparison.Ordinal)
            .Replace("function Get-NtlChildren {", "function New-NtlChildDisk { param($Path, $Parent) [System.IO.File]::WriteAllText($Path, $Parent) }\r\nfunction Get-NtlChildren {", StringComparison.Ordinal);

        // Lire : seul le disque enfant est attaché, puis il disparaît.
        var found = _ps.RunScript("$env:NTL_PART = 3\n" + Script(true, copy));
        Assert.True(found.ExitCode == 0, found.Error);
        var answer = System.Text.Json.JsonDocument.Parse(Json(found)).RootElement;
        Assert.Equal((@"F:\", true, 0), (answer.GetProperty("root").GetString(), answer.GetProperty("attached").GetBoolean(), answer.GetProperty("children").GetArrayLength()));
        Assert.Equal("attache lecture-2.vhdx ReadWrite", found.Error.Trim());
        Assert.Equal((disk, false), (File.ReadAllText(copy), File.Exists(_ps.PathOf("lecture-1.vhdx"))));
        var closed = _ps.RunScript("$env:NTL_ATTACHED = 'lecture-2.vhdx'\n" + Script(false, copy));
        Assert.Equal(("détache lecture-2.vhdx", false, true), (closed.Error.Trim(), File.Exists(copy), File.Exists(disk)));

        var none = _ps.RunScript("$env:NTL_PART = 9\n" + Script(true, copy));
        Assert.Equal(1, none.ExitCode);
        Assert.Contains("détache lecture-2.vhdx", none.Error, StringComparison.Ordinal);
        Assert.Contains("Pas de Windows sur ce disque.", none.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(copy));

        // Écrire : le disque lui-même, à la même lettre, et ce qui dépend de lui est nommé.
        _ps.CreateFile("x", "vm", "poste_4F.avhdx");
        File.WriteAllBytes(_ps.PathOf("vm", "enfant.vhdx"), [0, .. System.Text.Encoding.Unicode.GetBytes(@"..\vm\Poste.vhdx"), 0]);
        File.WriteAllBytes(_ps.PathOf("vm", "parent.vhd"), [.. System.Text.Encoding.BigEndianUnicode.GetBytes(@"D:\vm\poste.vhdx")]);
        _ps.CreateFile("autre", "vm", "autre.vhdx");
        var write = _ps.RunScript("$env:NTL_PART = 3\n" + Script(true, letter: "K"));
        Assert.Equal("attache poste.vhdx ReadWrite\nlettre K", write.Error.ReplaceLineEndings("\n").Trim());
        answer = System.Text.Json.JsonDocument.Parse(Json(write)).RootElement;
        Assert.Equal(@"K:\", answer.GetProperty("root").GetString());
        Assert.Equal(["enfant.vhdx", "parent.vhd", "poste_4F.avhdx"], answer.GetProperty("children").EnumerateArray().Select(e => e.GetString()).Order(StringComparer.Ordinal));

        // Un disque déjà attaché par l'utilisateur sert tel quel et le reste.
        var already = _ps.RunScript("$env:NTL_PART = 3\n$env:NTL_ATTACHED = 'poste.vhdx'\n" + Script(true, copy));
        Assert.Equal((string.Empty, false), (already.Error.Trim(), File.Exists(copy)));
        Assert.False(System.Text.Json.JsonDocument.Parse(Json(already)).RootElement.GetProperty("attached").GetBoolean());
    }

    /// <summary>Partitions, volumes et lettres paraissent un instant après le disque : une première lecture vide ne conclut rien.</summary>
    [UnixPowerShellFact]
    public void Disk_WaitsForItsPartitions_ItsVolumes_AndItsLetter()
    {
        var disk = _ps.CreateFile("x", "vm", "poste.vhdx");
        _ps.CreateFile("x", @"volumeWindows\System32\config\SOFTWARE");
        var doubles = $$"""
            $script:Attached = $false
            $script:Reads = 0
            $script:Given = $null
            function Start-Sleep { }
            function Get-DiskImage { param($ImagePath) [pscustomobject]@{ Attached = $script:Attached; Number = 4 } }
            function Mount-DiskImage { param($ImagePath, $Access, [switch]$NoDriveLetter) $script:Attached = $true }
            function Dismount-DiskImage { param($ImagePath) $script:Attached = $false }
            function Get-Disk { [pscustomobject]@{ IsOffline = $false; IsReadOnly = $false } }
            function Add-PartitionAccessPath { param([Parameter(ValueFromPipeline = $true)]$InputObject, $AccessPath, [switch]$AssignDriveLetter) process { [Console]::Error.WriteLine('donne une lettre'); $script:Given = 3 } }
            function Get-Partition { [CmdletBinding()] param($DiskNumber, $PartitionNumber)
                $script:Reads++
                if ($script:Reads -eq 1) { return }
                # Comme Windows : une partition sans lettre rend le caractère nul.
                if ($script:Given) { $script:Given-- }
                [pscustomobject]@{ Size = 90; PartitionNumber = 2; DriveLetter = $(if ($script:Given -eq 0) { [char]'G' } else { [char]0 }) }
            }
            function Get-Volume { [CmdletBinding()] param([Parameter(ValueFromPipeline = $true)]$Partition) process { if ($script:Reads -gt 2) { [pscustomobject]@{ FileSystem = 'NTFS'; Path = '{{_ps.PathOf("volume")}}' } } } }

            """;
        var found = _ps.RunScript(InstalledHost.Compose("Disk", InstalledHost.DiskVariables(disk, null, null, attach: true))
            .Replace("$NtlDisk = [System.IO.Path]", doubles + "$NtlDisk = [System.IO.Path]", StringComparison.Ordinal));
        Assert.True(found.ExitCode == 0, found.Error);
        Assert.Equal("donne une lettre", found.Error.Trim());
        Assert.Equal(@"G:\", System.Text.Json.JsonDocument.Parse(Json(found)).RootElement.GetProperty("root").GetString());
    }

    /// <summary>Le type qui crée le disque enfant se compile.</summary>
    /// <summary>La langue que Windows affiche n'est pas toujours celle de son installation.</summary>
    [Fact]
    public async Task TheLanguageOfTheSystem_IsRead_OnlineAndOffline()
    {
        const string version = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        const string settings = @"HKLM\SYSTEM\CurrentControlSet\Control\MUI\Settings";
        var registry = new InMemoryRegistryEditor();
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language", "InstallLanguage", RegistryValueType.String, "0409");
        var windows = InstalledWindowsReader.ReadThisComputer(registry);
        Assert.Equal(("en-US", string.Empty), (windows.Language, windows.DisplayLanguage));
        registry.Set(settings, "PreferredUILanguages", RegistryValueType.MultiString, "fr-FR\nen-US");
        Assert.Equal("fr-FR", InstalledWindowsReader.ReadThisComputer(registry).DisplayLanguage);

        var inventory = new StubInventory { Keys = { [version] = [], [settings] = [new OfflineRegistryValue("PreferredUILanguages", RegistryValueType.MultiString, "fr-FR\nen-US")] } };
        Assert.Equal("fr-FR", (await InstalledWindowsReader.ReadFolderAsync(@"E:\", inventory)).DisplayLanguage);
    }

    [UnixPowerShellFact]
    public void ChildDisk_Compiles()
    {
        var text = InstalledScript.Template("Disk");
        var start = text.IndexOf("Add-Type -TypeDefinition @'", StringComparison.Ordinal);
        var run = _ps.RunScript(text[start..(text.IndexOf("\n'@", start, StringComparison.Ordinal) + 3)] + "\n[Ntlike.Installed.ChildDisk].GetMethod('Create').GetParameters().Count\n");
        Assert.Equal("2", run.Output.Trim());
    }

    [UnixPowerShellFact]
    public void WindowsUpdate_IsListed_InstalledOneByOne_AndItsHistoryRead()
    {
        // Objets de l'agent, avec les noms de l'API « wuapi ».
        const string agent = """
            function New-Update { param($Id, $Title, $Type, $Impact = 0) $u = [pscustomobject]@{ Identity = [pscustomobject]@{ UpdateID = $Id }; Title = $Title; KBArticleIDs = @(); MaxDownloadSize = 1048576; Categories = @([pscustomobject]@{ Type = 'UpdateClassification'; Name = 'Mises à jour de sécurité' }); Type = $Type; BrowseOnly = $false; IsDownloaded = $false; EulaAccepted = $true; InstallationBehavior = [pscustomobject]@{ RebootBehavior = 1; Impact = $Impact } }; return $u }
            $Global:Updates = @((New-Update 'seule' 'Outil (KB890830)' 1 2), (New-Update 'lcu' '2026-12 Cumulative Update (KB5072033)' 1), (New-Update 'pilote' 'Intel - net' 2))
            function New-NtlSession {
                $session = New-Object psobject
                $session | Add-Member ScriptMethod CreateUpdateSearcher {
                    $s = New-Object psobject
                    $s | Add-Member ScriptMethod Search { param($q) [pscustomobject]@{ Updates = $Global:Updates } }
                    $s | Add-Member ScriptMethod GetTotalHistoryCount { 2 }
                    $s | Add-Member ScriptMethod QueryHistory { param($a, $b) @([pscustomobject]@{ Title = 'Cumulative (KB5072033)'; Date = [DateTime]'2026-12-10T08:00:00'; HResult = -2147010798; ResultCode = 4; Operation = 1 }, [pscustomobject]@{ Title = 'Outil'; Date = [DateTime]'2026-12-09T08:00:00'; HResult = 0; ResultCode = 2; Operation = 1 }) }
                    return $s }
                $session | Add-Member ScriptMethod CreateUpdateDownloader { $d = [pscustomobject]@{ Updates = $null }; $d | Add-Member ScriptMethod Download { [pscustomobject]@{ ResultCode = 2 } }; return $d }
                $session | Add-Member ScriptMethod CreateUpdateInstaller {
                    $i = [pscustomobject]@{ Updates = $null }
                    $i | Add-Member ScriptMethod Install { $bad = $this.Updates[0].Identity.UpdateID -eq $env:NTL_BAD -and -not (Test-Path -LiteralPath ($env:SystemRoot + '/repaired')); $r = [pscustomobject]@{ ResultCode = $(if ($bad) { 4 } else { 2 }); RebootRequired = (-not $bad) }; $r | Add-Member ScriptMethod GetUpdateResult { param($n) [pscustomobject]@{ HResult = -2147010798 } }; return $r }
                    return $i }
                return $session }
            function New-Object { param([string]$TypeName, $ArgumentList, $ComObject) if ($ComObject) { return ,(Microsoft.PowerShell.Utility\New-Object 'System.Collections.ArrayList') }; if ($null -ne $ArgumentList) { Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName -ArgumentList $ArgumentList } else { Microsoft.PowerShell.Utility\New-Object -TypeName $TypeName } }

            """;
        var listed = _ps.RunScript(InstalledHost.Compose("Updates", null, "\r\n" + agent + "Write-NtlResult @{ items = @(Get-NtlAvailable) }"));
        var items = InstalledHost.ParseResult<Items<AvailableUpdate>>(listed.Output)!.List;
        Assert.Equal(["Outil (KB890830)", "2026-12 Cumulative Update (KB5072033)", "Intel - net"], items.Select(i => i.Title));
        Assert.Equal((5072033, 1048576L, "Mises à jour de sécurité", true), (items[1].Kb, items[1].Size, items[1].Category, items[1].Restart));
        Assert.True(items[2].Driver);

        var read = _ps.RunScript(InstalledHost.Compose("Updates", null, "\r\n" + agent + "Write-NtlResult @{ items = @(Get-NtlHistory) }"));
        var history = InstalledHost.ParseResult<Items<UpdateHistoryEntry>>(read.Output)!.List;
        Assert.Equal(["échec 0x80073712 : Magasin de composants endommagé", "installée"], history.Select(h => h.StateText));

        var script = InstalledUpdates.Script(["seule", "lcu", "partie"]).Replace("\r\ntry { exit (Install", "\r\n" + agent + "try { exit (Install", StringComparison.Ordinal);
        var done = _ps.RunScript(script);
        Assert.Equal(InstalledSandbox.Restart, done.ExitCode);
        Assert.Equal(["Déjà installée ou retirée : partie", "2026-12 Cumulative Update (KB5072033)", "Outil (KB890830)"], InstalledSandbox.ReportOf(done).Select(e => e.Name));

        // Magasin de composants endommagé : réparé une fois, puis la mise à jour est refaite.
        var dism = _ps.CreateFile("#!/bin/sh\necho \"$*\" >> \"$SystemRoot/dism.txt\"\n[ -n \"$NTL_REPAIRS\" ] && : > \"$SystemRoot/repaired\" && exit 0\nexit 5\n", "System32", "Dism.exe");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(dism, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var bad = $"$env:SystemRoot = '{_ps.Root}'\n$env:NTL_BAD = 'lcu'\n" + script;
        var failed = _ps.RunScript(bad);
        Assert.Equal(7, failed.ExitCode);
        Assert.Equal([ReportStatus.Kept, ReportStatus.Failed, ReportStatus.Failed, ReportStatus.Added], InstalledSandbox.ReportOf(failed).Select(e => e.Status));
        Assert.Equal("Magasin de composants non réparé (0x00000005)", InstalledSandbox.ReportOf(failed).ElementAt(1).Name);
        Assert.Contains("Magasin de composants endommagé (0x80073712)", failed.Error, StringComparison.Ordinal);

        var repaired = _ps.RunScript("$env:NTL_REPAIRS = '1'\n" + bad);
        Assert.Equal(InstalledSandbox.Restart, repaired.ExitCode);
        Assert.Equal(["kept", "changed", "added", "added"], InstalledSandbox.ReportOf(repaired).Select(e => e.Status.ToString().ToLowerInvariant()));
        Assert.Equal(["/English /Online /Cleanup-Image /RestoreHealth /NoRestart", "/English /Online /Cleanup-Image /RestoreHealth /NoRestart"], File.ReadAllLines(_ps.PathOf("dism.txt")));
    }

    [UnixPowerShellFact]
    public void Keep_IsReadFromItsTaskAndItsState()
    {
        var preset = new Preset { Name = "Poste (compta)" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        _ps.CreateFile(InstalledScript.Generate(preset), "Windows", "Setup", "NTLike", "Installed", "Installed.ps1");
        _ps.CreateFile("""{"version":"26200.6584","written":"2026-12-28T07:00:00Z","removed":2,"failed":0}""", "Windows", "Setup", "NTLike", "Installed", "state.json");
        var run = _ps.RunScript($"$env:SystemRoot = '{_ps.PathOf("Windows")}'\n" + InstalledHost.Compose("Keep", null, "\r\nfunction Get-ScheduledTask { [pscustomobject]@{ State = 'Ready' } }\r\n$NtlKeepLogs = '/absent'\r\nWrite-NtlResult (Get-NtlKeep)"));

        var state = InstalledHost.ParseResult<KeepState>(run.Output)!;
        Assert.Equal((true, "Poste (compta)", "26200.6584", 2, new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero)), (state.Registered, state.Preset, state.Version, state.Removed, state.Written!.Value));
    }

    [Fact]
    public void SmallPlans_AreRefusedWhenTheyMakeNoSense()
    {
        var request = new BuildRequest { WorkspaceRoot = @"D:\NTLike" };
        var preset = new Preset { Name = "Poste" };
        Assert.True(InstalledKeep.Plan(Windows, preset, remove: false, request, new DefaultToolLocator()).HasErrors);
        Assert.False(InstalledKeep.Plan(Windows, preset, remove: true, request, new DefaultToolLocator()).HasErrors);
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        var keep = InstalledKeep.Plan(Windows, preset, remove: false, request, new DefaultToolLocator());
        Assert.EndsWith("-Action Register -Report", keep.Steps[1].Actions.OfType<RunProcessAction>().Single().Arguments, StringComparison.Ordinal);
        Assert.True(InstalledKeep.Plan(Windows with { Online = false }, preset, remove: false, request, new DefaultToolLocator()).HasErrors);

        Assert.Empty(InstalledUpdates.Plan(Windows, [], request, new DefaultToolLocator()).Steps);
        var updates = InstalledUpdates.Plan(Windows, [new AvailableUpdate { Id = "a", Title = "Cumulative" }], request, new DefaultToolLocator());
        Assert.Equal("1 mise à jour de Windows Update", updates.Steps[1].Title);
        Assert.Contains("'a'", updates.Steps[0].Actions.OfType<WriteTextFileAction>().Single().Content, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveHives_AreSavedOnce_AndReadLikeAnImage()
    {
        using var folder = new TemporaryFolder();
        var hive = new HiveBuilder();
        hive.Key(@"Microsoft\Windows NT\CurrentVersion");
        Directory.CreateDirectory(folder.Path);
        var root = folder.Path + Path.DirectorySeparatorChar;
        var runner = new FakeProcessRunner().OnAsync(r => r.FileName.EndsWith("reg.exe", StringComparison.Ordinal), (request, _, _) =>
        {
            hive.Save(request.Arguments.Split('"')[3]);
            return Task.FromResult(FakeProcessRunner.Ok());
        });
        using (var hives = new ThisComputerHives(runner) { SystemRoot = root })
        {
            var copy = hives.Find(root, @"Windows\System32\config\SOFTWARE");
            Assert.True(File.Exists(copy));
            Assert.Equal(copy, hives.Find(root, @"Windows\System32\config\SOFTWARE"));
            Assert.StartsWith("save \"HKLM\\SOFTWARE\"", Assert.Single(runner.Requests).Arguments, StringComparison.Ordinal);

            // Une image, un autre volume ou une ruche que Windows ne tient pas se lisent directement.
            Assert.Null(hives.Find("/autre", @"Windows\System32\config\SOFTWARE"));
            Assert.Null(hives.Find(root, @"Users\Default\NTUSER.DAT"));
        }

        using var refused = new ThisComputerHives(new FakeProcessRunner().On("save", FakeProcessRunner.Exit(1, error: "Accès refusé."))) { SystemRoot = root };
        Assert.Contains("Accès refusé", Assert.Throws<IOException>(() => refused.Find(root, @"Windows\System32\config\SYSTEM")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(26200, "Professional", "Client", null)]
    [InlineData(22631, "Professional", "Client", "Windows 11 23H2 : plus de mises à jour depuis le 11/11/2025.")]
    [InlineData(19045, "Professional", "Client", "Windows 10 22H2 : plus de mises à jour depuis le 14/10/2025, sauf ESU.")]
    [InlineData(26100, "ServerStandard", "Server", null)]
    [InlineData(1, "Professional", "Client", null)]
    public void Support_IsToldOnceItIsOver(int build, string edition, string type, string? expected) =>
        Assert.Equal(expected, InstalledUpdates.SupportText(new InstalledWindows { Root = @"C:\", Build = build, EditionId = edition, InstallationType = type }, new DateOnly(2026, 6, 1)));

    private static string Answer(string json) => InstalledHost.ResultPrefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)) + "\r\n";

    private static string Json(PowerShellRun run) =>
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(run.Output.Split('\n').Single(l => l.StartsWith(InstalledHost.ResultPrefix, StringComparison.Ordinal))[InstalledHost.ResultPrefix.Length..].Trim()));

    private sealed record Items<T>([property: System.Text.Json.Serialization.JsonPropertyName("items")] IReadOnlyList<T> List);

    private sealed class StubInventory : IImageInventory
    {
        public Dictionary<string, IReadOnlyList<OfflineRegistryValue>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Keys.TryGetValue(key, out var values) ? new OfflineRegistryKey(key, [], values) : null);

        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
