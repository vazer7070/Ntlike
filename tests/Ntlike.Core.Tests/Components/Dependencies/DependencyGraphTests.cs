using System.Text;
using Ntlike.Core.Components;
using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Components.Protections;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Tests.Inventory;

namespace Ntlike.Core.Tests.Components.Dependencies;

/// <summary>Liens lus dans une petite image fabriquée (ruches et manifestes), et ce que le catalogue y ajoute.</summary>
public sealed class DependencyGraphTests : IDisposable
{
    private const string Token = "31bf3856ad364e35~amd64~";

    private static readonly ProtectionCatalog Functions = new(
    [
        new ProtectedFunction { Id = "print", Name = "Impression", Services = ["Spooler", "Absent"], Paths = [@"Windows\System32\spool"], Folders = [@"Windows\SysWOW64"], Requires = ["net"] },
        new ProtectedFunction { Id = "net", Name = "Réseau", Services = ["HTTP"], Appx = ["Contoso.Store_*"] },
    ]);

    private readonly TemporaryFolder _image = new();

    public void Dispose() => _image.Dispose();

    [Fact]
    public async Task Image_TellsItsOwnLinks()
    {
        var facts = await ReadAsync();
        var graph = DependencyGraph.From(facts, Functions);

        Assert.Equal((1, 1), (facts.UnreadPackages, facts.UnreadApps));
        Assert.Equal(["HTTP", "RpcSs", @"Windows\System32\spoolsv.exe"], Needs(graph, DependencyKind.Service, "spooler"));
        Assert.Equal([@"Windows\System32\drivers\HTTP.sys", "net.inf"], Needs(graph, DependencyKind.Service, "HTTP").Reverse());
        Assert.Equal(["TdiA", "TdiB"], Assert.Single(graph.DependsOn(graph.Find(DependencyKind.Service, "Groupe")), l => l.Reason.StartsWith("DependOnGroup", StringComparison.Ordinal)).Needs.Select(n => n.Name));

        // Seule la version assez récente de la bibliothèque convient ; les paquets de langue ne comptent pas.
        Assert.Equal(["Contoso.Lib", @"Program Files\WindowsApps\Contoso.Store_2.0.0.0_x64__abc"], Needs(graph, DependencyKind.App, "Contoso.Store_abc").Order(StringComparer.Ordinal));
        Assert.False(Assert.Single(graph.Find(DependencyKind.App, "Contoso.Missing")).IsPresent);
        Assert.Contains("Contoso.Shell_xyz", graph.RequiredBy(graph.Find(DependencyKind.App, "Contoso.Lib")).Select(l => l.Item.Name));

        // Paquets, capacités et fonctionnalités.
        Assert.Equal([$"Foundation~{Token}~10.0.1"], Needs(graph, DependencyKind.Package, $"Speech~{Token}~10.0.1"));
        Assert.Equal(["Language.Basic~~~fr-FR~0.0.1.0", $"Speech~{Token}~10.0.1"], Needs(graph, DependencyKind.Capability, "Language.Speech").Order(StringComparer.Ordinal));
        Assert.Equal([$"Foundation~{Token}~10.0.1", "Web"], Needs(graph, DependencyKind.Feature, "Web-Client").Order(StringComparer.Ordinal));
        Assert.Equal(4096, facts.Packages.Single(p => p.Identity.StartsWith("Speech", StringComparison.Ordinal)).SizeBytes);

        // Tâches : programme, bibliothèque passée à rundll32, service d'une classe COM.
        Assert.Equal([@"Program Files\Outil Contoso\outil.exe"], Needs(graph, DependencyKind.Task, @"\Contoso\Outil"));
        Assert.Equal([@"Windows\System32\rundll32.exe", @"Windows\System32\nettoyage.dll"], Needs(graph, DependencyKind.Task, @"\Contoso\Rundll"));
        Assert.Equal(["Spooler", @"Windows\System32\classe.dll"], Needs(graph, DependencyKind.Task, @"\Contoso\Com"));
    }

    [Fact]
    public async Task Broken_FollowsTheLinksFromWhatIsRemoved()
    {
        var graph = DependencyGraph.From(await ReadAsync(), Functions);

        Assert.Equivalent(
            new[] { "Groupe-TdiA", "Spooler-HTTP", @"\Contoso\Com-HTTP", "print-HTTP", "net-HTTP" },
            Broken(p => p.Services.Remove = ["HTTP", "TdiA", "TdiB"], ["HTTP", "TdiA"]),
            strict: true);

        // Un membre du groupe suffit ; un élément déjà absent ne compte pas.
        Assert.Empty(Broken(p => p.Services.Remove = ["TdiA", "Absent"], null));
        Assert.Equal(["Spooler-RpcSs"], Broken(p => p.Services = new ServiceOptions { Remove = ["Rpc*"] }, null).Where(b => b.StartsWith("Spooler", StringComparison.Ordinal)));
        Assert.Contains("Spooler-HTTP", Broken(p => p.Services.Changes = [new ServiceChange { Name = "http", StartMode = ServiceStartMode.Disabled }], null));

        // Un service démarre sans une dépendance retirée ; une fonction du catalogue garde la sienne.
        Assert.DoesNotContain("Spooler-HTTP", Broken(p => p.Services = new ServiceOptions
        {
            Remove = ["HTTP"],
            RemoveDependencies = [new ServiceDependencyRemoval { Name = "spooler", Dependencies = ["http"] }],
        }, null));

        // Fichiers : contenu entier d'un dossier protégé, dossier dont le contenu est libre, programme d'un service.
        Assert.Contains(@"print-Windows\System32\spool", Broken(p => p.Components.RemovePaths = [@"Windows\System32\spool\drivers"], null));
        Assert.Empty(Broken(p => p.Components.RemovePaths = [@"Windows\SysWOW64\autre.dll"], null));
        Assert.Contains(@"print-Windows\SysWOW64", Broken(p => p.Components.RemovePaths = [@"Windows\SysWOW64"], null));
        Assert.Contains(@"Spooler-Windows\System32\spoolsv.exe", Broken(p => p.Components.RemovePaths = [@"Windows\System32\spool*.exe"], null));
        Assert.Contains("Contoso.Store-Contoso.Lib", Broken(p => p.Components.RemoveAppx = ["Contoso.Lib_*"], null));

        List<string> Broken(Action<Preset> arrange, string[]? among)
        {
            var preset = new Preset();
            arrange(preset);
            return graph.Broken(DependencyGraph.RemovedBy(EffectiveRemovals.Of(preset, null, Functions)), among?.SelectMany(n => graph.Find(DependencyKind.Service, n)), ServiceDependencies.CutBy(preset))
                .Select(b => $"{b.Item.Name}-{b.Cause.Name}").ToList();
        }
    }

    [Fact]
    public async Task Protection_KeepsTheFunctionWhole()
    {
        var graph = DependencyGraph.From(await ReadAsync(), Functions);
        var preset = new Preset { Components = { Protect = ["print"], RemovePaths = [@"Windows\System32\spool"] }, Services = { Remove = ["HTTP", "Spooler", "TdiA"] } };

        Assert.Empty(graph.Broken(DependencyGraph.RemovedBy(EffectiveRemovals.Of(preset, null, Functions))));
    }

    [Theory]
    [InlineData("nécessaire à : impression", true, "impression")]
    [InlineData("Necessaire a:spooler", true, "spooler")]
    [InlineData("DÉPEND DE: http", false, "http")]
    [InlineData("requis par : x", true, "x")]
    [InlineData("impression", null, null)]
    [InlineData("windows: xbox", null, null)]
    [InlineData(null, null, null)]
    public void ParseSearch_ReadsBothDirections(string? text, bool? needs, string? name)
    {
        var parsed = DependencyGraph.ParseSearch(text);

        Assert.Equal(needs, parsed?.Needs);
        Assert.Equal(name, parsed?.Name);
    }

    [Fact]
    public async Task Search_FindsWhatAFunctionNeeds()
    {
        var graph = DependencyGraph.From(await ReadAsync(), Functions);

        var needed = graph.Search("nécessaire à: impression")!.Select(i => i.Name).ToList();
        Assert.Superset(new HashSet<string> { "Spooler", "RpcSs", "HTTP", "net", "Contoso.Store", "Contoso.Lib" }, needed.ToHashSet());
        Assert.DoesNotContain("TdiA", needed);
        Assert.Superset(new HashSet<string> { "Spooler", "print" }, graph.Search("dépend de : http")!.Select(i => i.Name).ToHashSet());
        Assert.Empty(graph.Search("nécessaire à : rien de connu")!);
        Assert.Null(graph.Search("spooler"));
    }

    [Fact]
    public void Catalog_AnswersWithoutAnImage()
    {
        var graph = DependencyGraph.Catalog;

        Assert.False(graph.HasImage);
        Assert.Contains("printing", graph.RequiredBy(graph.Find(DependencyKind.Service, "Spooler")).Select(l => l.Item.Name));
        Assert.Contains("MediaPlayback", Needs(graph, DependencyKind.Feature, "WindowsMediaPlayer"));
        Assert.Contains("store", graph.RequiredBy(graph.Find(DependencyKind.App, "Microsoft.WindowsStore", "Microsoft.WindowsStore_8wekyb3d8bbwe")).Select(l => l.Item.Name));
        var removed = DependencyGraph.RemovedBy(EffectiveRemovals.Of(new Preset { Services = { Remove = ["Spooler"] } }));
        Assert.Contains(graph.Broken(removed), b => b.Item.Name == "printing");
    }

    [Theory]
    [InlineData(@"%windir%\system32\defrag.exe -c -h", @"Windows\system32\defrag.exe")]
    [InlineData("\"%ProgramFiles%\\Outil Contoso\\outil.exe\" /x", @"Program Files\Outil Contoso\outil.exe")]
    [InlineData(@"%ProgramFiles%\Windows Media Player\wmpnscfg.exe", @"Program Files\Windows Media Player\wmpnscfg.exe")]
    [InlineData("rundll32.exe Startupscan.dll,SusRunTask", @"Windows\System32\rundll32.exe|Windows\System32\Startupscan.dll")]
    [InlineData("sans programme", "")]
    public void FilesOf_ReadsACommandLine(string command, string expected) =>
        Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), DependencyFactsReader.FilesOf(command));

    [Fact]
    public void Manifests_ThatAreNotUnderstood_GiveNoLink()
    {
        Assert.Null(DependencyFactsReader.ParsePackage("A", [0x44, 0x43, 0x53, 0x01, 0xFF]));
        Assert.Empty(DependencyFactsReader.ParsePackage("A", "<assembly/>"u8.ToArray())!.Parents);
        Assert.Empty(DependencyFactsReader.ParsePackage("A", "<assembly><package><parent/><update name='x'/></package></assembly>"u8.ToArray())!.Features);
        Assert.Null(DependencyFactsReader.ParseApp("x", false, "<Bundle><Identity/></Bundle>"u8.ToArray()));
    }

    private static IEnumerable<string> Needs(DependencyGraph graph, DependencyKind kind, string name) => graph.DependsOn(graph.Find(kind, name)).SelectMany(l => l.Needs).Select(n => n.Name);

    private async Task<ImageDependencyFacts> ReadAsync()
    {
        const string config = @"Windows\System32\config\";
        var system = new HiveBuilder();
        system.Key("Select").Set("Current", 1);
        var services = system.Key(@"ControlSet001\Services");
        services.Key("Spooler").Set("Type", 272).Set("DependOnService", RegistryValueType.MultiString, "HTTP\nRpcSs").Set("ImagePath", @"%SystemRoot%\System32\spoolsv.exe").Set("DisplayName", "Spouleur");
        services.Key("RpcSs").Set("Type", 32);
        services.Key("HTTP").Set("Type", 1).Set("Owners", RegistryValueType.MultiString, "net.inf");
        services.Key("TdiA").Set("Type", 1).Set("Group", "TDI");
        services.Key("TdiB").Set("Type", 1).Set("Group", "TDI");
        services.Key("Groupe").Set("Type", 32).Set("DependOnGroup", RegistryValueType.MultiString, "TDI");
        system.Save(_image[config + "SYSTEM"]);

        var software = new HiveBuilder();
        var tree = software.Key(@"Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\Contoso");
        foreach (var name in new[] { "Outil", "Rundll", "Com" })
        {
            tree.Key(name).Set("Id", "{" + name + "}");
        }

        const string classId = "{0F87369F-A4E5-4CFC-BD3E-73E6154572DD}";
        software.Key($@"Classes\CLSID\{classId}").Set("AppID", "{AAA}").Key("InprocServer32").Set("", @"%SystemRoot%\System32\classe.dll");
        software.Key(@"Classes\AppID\{AAA}").Set("LocalService", "Spooler");
        software.Save(_image[config + "SOFTWARE"]);
        Task("Outil", @"<Exec><Command>""%ProgramFiles%\Outil Contoso\outil.exe""</Command></Exec>");
        Task("Rundll", "<Exec><Command>rundll32.exe</Command><Arguments>nettoyage.dll,Run</Arguments></Exec>");
        Task("Com", $"<ComHandler><ClassId>{classId}</ClassId></ComHandler>");

        App(@"Program Files\WindowsApps\Contoso.Store_2.0.0.0_x64__abc", "Contoso.Store", "2.0.0.0", """<PackageDependency Name="Contoso.Lib" MinVersion="3.0.0.0"/>""");
        App(@"Program Files\WindowsApps\Contoso.Store_2.0.0.0_neutral_split.language-fr_abc", "Contoso.Store", "2.0.0.0", string.Empty, "<ResourcePackage>true</ResourcePackage>");
        App(@"Program Files\WindowsApps\Contoso.Lib_3.1.0.0_x64__abc", "Contoso.Lib", "3.1.0.0", string.Empty, "<Framework>true</Framework>");
        App(@"Windows\SystemApps\Contoso.Shell_xyz", "Contoso.Shell", "1.0.0.0", """<PackageDependency Name="Contoso.Lib" MinVersion="1.0"/><PackageDependency Name="Contoso.Missing" MinVersion="1.0"/>""");

        // Un manifeste abîmé, puis un ensemble, qui n'en a pas.
        Write(@"Program Files\WindowsApps\Contoso.Damaged_1.0.0.0_x64__abc\AppxManifest.xml", "<Package");
        Write(@"Program Files\WindowsApps\Contoso.Store_2.0.0.0_neutral_~_abc\AppxMetadata\AppxBundleManifest.xml", "<Bundle/>");

        Package($"Foundation~{Token}~10.0.1", """
            <update name="Web"><selectable disposition="staged"/></update>
            <update name="Web-Client"><selectable disposition="staged"/><applicable><parent><updateName name="Web"/></parent></applicable></update>
            <update name="interne"><component/></update>
            """);
        Package($"Speech~{Token}~10.0.1", $"""
            <parent integrate="delegate"><assemblyIdentity name="Foundation" version="10.0.0" processorArchitecture="amd64" language="neutral" publicKeyToken="31bf3856ad364e35"/></parent>
            <declareCapability><capability><capabilityIdentity name="Language.Speech" version="0.0.1.0" language="fr-FR"/></capability>
            <dependency><capabilityIdentity name="Language.Basic" version="0.0.1.0" language="fr-FR"/></dependency></declareCapability>
            <packageExtended packageSize="4096"/>
            """);
        Write(@"Windows\servicing\Packages\Compresse~x~amd64~~1.mum", "DCS\u0001");
        return await new OfflineImageInventory(new PhysicalFileSystem()).ReadDependenciesAsync(_image.Path);

        void Task(string name, string action) => Write(@"Windows\System32\Tasks\Contoso\" + name, $"""<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions>{action}</Actions></Task>""");

        void App(string folder, string name, string version, string dependencies, string properties = "") => Write(
            folder + @"\AppxManifest.xml",
            $"""<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Identity Name="{name}" Version="{version}" Publisher="CN=Contoso" ProcessorArchitecture="x64"/><Properties>{properties}</Properties><Dependencies><TargetDeviceFamily Name="Windows.Universal"/>{dependencies}</Dependencies></Package>""");

        void Package(string identity, string content) => Write(
            $@"Windows\servicing\Packages\{identity}.mum",
            $"""<assembly xmlns="urn:schemas-microsoft-com:asm.v3"><assemblyIdentity name="x"/><package identifier="x" releaseType="Feature Pack">{content}</package></assembly>""");

        void Write(string path, string text) => _image.Write(path, Encoding.UTF8.GetBytes(text));
    }
}
