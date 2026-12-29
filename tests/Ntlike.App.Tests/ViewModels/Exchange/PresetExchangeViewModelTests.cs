using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Registry;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Import;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Exchange;

/// <summary>Fenêtre jouée par un test : elle est remplie, puis validée ou non.</summary>
internal sealed class ScriptedWindows : IExchangeWindows
{
    public Queue<Action<ExchangeWindowViewModel>> Actions { get; } = new();

    public List<ExchangeWindowViewModel> Shown { get; } = [];

    public bool Show(ExchangeWindowViewModel window)
    {
        Shown.Add(window);
        if (Actions.TryDequeue(out var action))
        {
            action(window);
        }

        return window.IsAccepted;
    }
}

public sealed class PresetExchangeViewModelTests : IDisposable
{
    private const string AnswerFile = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
          <settings pass="specialize">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <ComputerName>PC-01</ComputerName>
              <TimeZone>Tokyo Standard Time</TimeZone>
              <OEMInformation>
                <Manufacturer>Atelier</Manufacturer>
                <SupportPhone>01 02 03 04 05</SupportPhone>
              </OEMInformation>
            </component>
            <component name="Microsoft-Windows-Fictif" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <Premier>1</Premier>
              <Second>2</Second>
            </component>
          </settings>
        </unattend>
        """;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-echange-");
    private readonly ScriptedWindows _windows = new();
    private readonly TestHost _host;

    public PresetExchangeViewModelTests() => _host = new TestHost(services =>
    {
        services.AddSingleton<IExchangeWindows>(_windows);
        services.AddSingleton<ComputerRegistryRead>((_, _) => Task.FromResult<OfflineRegistryKey?>(null));
    });

    private PresetExchangeViewModel Exchange => _host.Main.Exchange;

    private Preset Preset => _host.Session.Preset;

    public void Dispose()
    {
        _host.Dispose();
        _folder.Delete(recursive: true);
    }

    private string Combine(string name) => Path.Combine(_folder.FullName, name);

    private string Write(string name, string text)
    {
        var path = Combine(name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public async Task AnswerFile_ChangesOnlyWhatIsChecked()
    {
        Preset.Unattend.TimeZone = "UTC";
        Preset.Registry.Tweaks.Add("disable-telemetry");
        _windows.Actions.Enqueue(w =>
        {
            var window = Assert.IsType<PresetImportViewModel>(w);
            Assert.Equal("Importer : fichier de réponses", window.Title);
            var part = window.Parts.Single(p => p.Id == "unattend");
            Assert.Equal(PresetMergeMode.Replace, part.Mode);

            // Compléter : la valeur déjà choisie reste, l'autre se coche.
            part.Mode = PresetMergeMode.Complete;
            var zone = part.Rows.Single(r => r.Name == "Fuseau horaire");
            Assert.True(zone.IsConflict);
            Assert.False(zone.IsChecked);
            Assert.Null(part.IsChecked);
            Assert.Equal(("UTC", "Tokyo Standard Time"), (zone.Current, zone.Other));
            window.ImportCommand.Execute(null);
        });
        await Exchange.ImportAsync(Write("autounattend.xml", AnswerFile));

        Assert.Equal("UTC", Preset.Unattend.TimeZone);
        Assert.Equal("PC-01", Preset.Unattend.ComputerName);
        Assert.Contains("disable-telemetry", Preset.Registry.Tweaks);
        Assert.NotEmpty(Preset.Unattend.Fragments);
        Assert.True(_host.Session.IsDirty);
    }

    /// <summary>Un réglage écrit dans la source se propose, même s'il vaut celui d'un preset neuf.</summary>
    [Theory]
    [InlineData(PresetMergeMode.Complete)]
    [InlineData(PresetMergeMode.Replace)]
    public async Task ValuesEqualToTheDefaults_AreProposed(PresetMergeMode mode)
    {
        Preset.Unattend.TimeZone = "UTC";
        Preset.Unattend.UserLocale = "en-US";
        var rules = Write("regles.ini", "[Settings]\nPriority=Default\n[Default]\nTimeZoneName=Romance Standard Time\nUserLocale=fr-FR\n");
        _windows.Actions.Enqueue(w =>
        {
            var part = Assert.Single(((PresetImportViewModel)w).Parts);
            part.Mode = mode;
            var zone = Assert.Single(part.Rows, r => r.Name == "Fuseau horaire");
            Assert.True(zone.IsConflict);
            Assert.Single(part.Rows, r => r.Name == "Formats régionaux").IsChecked = false;
            zone.IsChecked = true;
            ((PresetImportViewModel)w).ImportCommand.Execute(null);
        });
        await Exchange.ImportAsync(rules);
        Assert.Equal(("Romance Standard Time", "en-US", true), (Preset.Unattend.TimeZone, Preset.Unattend.UserLocale, Preset.Unattend.Enabled));
    }

    [Fact]
    public async Task ImportedSystem_IsTakenByAnEmptyPreset()
    {
        var linux = Write("linux.ntlike.json", PresetSerializer.Save(new Preset { Name = "Serveur", System = PresetSystem.Linux, Linux = { Packages = { Install = ["nginx"] }, Services = { Enable = ["ssh"] } } }));
        _windows.Actions.Enqueue(w =>
        {
            Assert.Empty(((PresetImportViewModel)w).Issues);
            ((PresetImportViewModel)w).ImportCommand.Execute(null);
        });
        await Exchange.ImportAsync(linux);
        Assert.Equal(PresetSystem.Linux, Preset.System);

        Preset.System = PresetSystem.Windows;
        _windows.Actions.Enqueue(w => Assert.Equal("NTL-IMP-008", Assert.Single(((PresetImportViewModel)w).Issues).Code));
        await Exchange.ImportAsync(linux);
    }

    [Fact]
    public async Task ImportedPreset_KeepsItsFiles()
    {
        var file = Write("parc.ntlike.json", PresetSerializer.Save(new Preset { Name = "Parc", Drivers = { Sources = [new() { Path = @"{preset}\Pilotes" }] } }));
        _windows.Actions.Enqueue(w => ((PresetImportViewModel)w).ImportCommand.Execute(null));
        await Exchange.ImportAsync(file);
        Assert.Equal(Path.GetDirectoryName(file) + @"\Pilotes", Assert.Single(Preset.Drivers.Sources).Path);
    }

    [Fact]
    public async Task ClosedWindow_ChangesNothing()
    {
        var before = PresetSerializer.Save(Preset);
        await Exchange.ImportAsync(Write("autounattend.xml", AnswerFile));
        Assert.Single(_windows.Shown);
        Assert.Equal(before, PresetSerializer.Save(Preset));
        Assert.False(_host.Session.IsDirty);
    }

    [Fact]
    public async Task UnknownFile_IsExplained()
    {
        await Exchange.ImportAsync(Write("notes.txt", "bonjour"));
        Assert.Empty(_windows.Shown);
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("notes.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PartsAreCheckedTogether()
    {
        _windows.Actions.Enqueue(w =>
        {
            var window = Assert.IsType<PresetImportViewModel>(w);
            Assert.All(window.Parts, p => p.IsChecked = false);
            Assert.All(window.Parts, p => Assert.StartsWith("0/", p.CountText, StringComparison.Ordinal));
            window.ImportCommand.Execute(null);
        });
        await Exchange.ImportAsync(Write("autounattend.xml", AnswerFile));
        Assert.Equal("Romance Standard Time", Preset.Unattend.TimeZone);
        Assert.False(_host.Session.IsDirty);
    }

    [Fact]
    public async Task DroppedFiles_AreRecognizedByTheirContent()
    {
        var winget = Write("logiciels.json", """{ "Sources": [ { "Packages": [ { "PackageIdentifier": "Mozilla.Firefox" } ], "SourceDetails": { "Name": "winget" } } ] }""");
        await _host.Main.DropAsync([winget]);
        Assert.Equal("Importer : liste winget", Assert.Single(_windows.Shown).Title);

        var preset = Write("autre.ntlike.json", PresetSerializer.Save(new Preset { Name = "Autre" }));
        await _host.Main.DropAsync([preset]);
        Assert.Equal("Autre", Preset.Name);
        Assert.Single(_windows.Shown);

        // Les pages « Accueil » et « Source » suivent la même règle.
        _host.Get<HomeViewModel>().Drop([winget]);
        Assert.True(SpinWait.SpinUntil(() => _windows.Shown.Count == 2, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task FileGivenAtStartup_IsImportedOnceTheWindowIsReady()
    {
        _host.Main.OpenStartupFile([Write("autounattend.xml", AnswerFile)]);
        Assert.Empty(_windows.Shown);
        await _host.Main.InitializeAsync();
        Assert.IsType<PresetImportViewModel>(Assert.Single(_windows.Shown));
    }

    [Fact]
    public void EarlierVersion_IsShownThenTakenBack()
    {
        var path = Combine("poste.ntlike.json");
        Assert.False(Exchange.ShowHistoryCommand.CanExecute(null));
        Preset.Unattend.TimeZone = "UTC";
        _host.Dialogs.FilesToSave.Enqueue(path);
        Assert.True(_host.Get<PresetDocumentService>().Save());
        Preset.Unattend.TimeZone = "Romance Standard Time";
        _host.Session.MarkDirty();
        Assert.True(_host.Get<PresetDocumentService>().Save());

        _windows.Actions.Enqueue(w =>
        {
            var window = Assert.IsType<PresetHistoryViewModel>(w);
            Assert.Single(window.Versions);
            var row = Assert.Single(Assert.Single(window.Differences.Parts).Rows);
            Assert.Equal(("Fuseau horaire", "UTC", "Romance Standard Time"), (row.Name, row.Before, row.After));
            window.RestoreCommand.Execute(null);
        });
        Assert.True(Exchange.ShowHistoryCommand.CanExecute(null));
        Exchange.ShowHistoryCommand.Execute(null);
        Assert.Equal("UTC", Preset.Unattend.TimeZone);
        Assert.Equal(path, _host.Session.PresetPath);
        Assert.True(_host.Session.IsDirty);

        // Rien n'est écrit avant l'enregistrement, qui garde à son tour la version remplacée.
        Assert.Equal("Romance Standard Time", PresetSerializer.LoadFile(path).Preset.Unattend.TimeZone);
        Assert.True(_host.Get<PresetDocumentService>().Save());
        Assert.Equal(2, _host.Get<PresetHistory>().List(path).Count);
    }

    [Fact]
    public void EarlierVersion_DoesNotDiscardUnsavedChangesWithoutAsking()
    {
        _host.Dialogs.FilesToSave.Enqueue(Combine("poste.ntlike.json"));
        Assert.True(_host.Get<PresetDocumentService>().Save());
        Preset.Unattend.TimeZone = "UTC";
        _host.Session.MarkDirty();
        Assert.True(_host.Get<PresetDocumentService>().Save());

        Preset.Unattend.ComputerName = "PC-01";
        _host.Session.MarkDirty();
        _host.Dialogs.ConfirmAnswer = false;
        _windows.Actions.Enqueue(w => ((PresetHistoryViewModel)w).RestoreCommand.Execute(null));
        Exchange.ShowHistoryCommand.Execute(null);
        Assert.Equal(("PC-01", "UTC"), (Preset.Unattend.ComputerName, Preset.Unattend.TimeZone));
        Assert.Contains(_host.Dialogs.Messages, m => m.Kind == "confirm");

        _host.Dialogs.ConfirmAnswer = true;
        _windows.Actions.Enqueue(w => ((PresetHistoryViewModel)w).RestoreCommand.Execute(null));
        Exchange.ShowHistoryCommand.Execute(null);
        Assert.Null(Preset.Unattend.ComputerName);
    }

    /// <summary>Image montée dont une ruche est abîmée.</summary>
    [Fact]
    public async Task DamagedHive_IsExplained()
    {
        var inventory = new FakeImageInventory { FailNext = new InvalidDataException("Ruche illisible : SOFTWARE") };
        using var host = new TestHost(services =>
        {
            services.AddSingleton<IExchangeWindows>(_windows);
            services.AddSingleton<IImageInventory>(inventory);
        });
        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        await host.Main.Exchange.ImportImageCommand.ExecuteAsync(null);
        Assert.Empty(_windows.Shown);
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "error" && m.Message.Contains("SOFTWARE", StringComparison.Ordinal));
    }

    [Fact]
    public void Comparison_ShowsEachPart()
    {
        Preset.Unattend.TimeZone = "UTC";
        var other = Write("autre.ntlike.json", PresetSerializer.Save(new Preset { Unattend = { TimeZone = "Tokyo Standard Time" }, Registry = { Tweaks = { "disable-telemetry" } } }));
        _host.Dialogs.FilesToOpen.Enqueue(other);
        Exchange.CompareCommand.Execute(null);
        var window = Assert.IsType<PresetComparisonViewModel>(Assert.Single(_windows.Shown));
        Assert.Equal(2, window.Differences.Parts.Count);
        Assert.Contains(window.Differences.Parts.SelectMany(p => p.Rows), r => r is { Name: "Fuseau horaire", Before: "UTC", After: "Tokyo Standard Time" });
        Assert.Empty(window.Issues);
        Assert.False(_host.Session.IsDirty);
    }

    /// <summary>Un réglage mal écrit dans l'autre fichier ne figure pas dans la comparaison : la fenêtre le dit.</summary>
    [Fact]
    public void Comparison_ShowsWhatCouldNotBeRead()
    {
        var text = PresetSerializer.Save(new Preset { Unattend = { TimeZone = "Tokyo Standard Time" } }).Replace("\"timeZone\"", "\"timeZoen\"", StringComparison.Ordinal);
        _host.Dialogs.FilesToOpen.Enqueue(Write("autre.ntlike.json", text));
        Exchange.CompareCommand.Execute(null);
        var issue = Assert.Single(Assert.IsType<PresetComparisonViewModel>(Assert.Single(_windows.Shown)).Issues);
        Assert.Equal(("NTL-PRESET-010", "unattend.timeZoen"), (issue.Code, issue.Path));
    }

    [Fact]
    public void Search_LooksInEveryPartByNamePathAndValue()
    {
        var other = new Preset { Unattend = { TimeZone = "Tokyo Standard Time", RegisteredOwner = "Léa" }, Components = { RemoveAppx = { "Microsoft.BingNews" } }, Registry = { Tweaks = { "disable-telemetry" } } };
        var differences = new PresetComparisonViewModel(new Preset(), other, "autre.ntlike.json").Differences;

        // Ordre des pages, pas celui du fichier.
        Assert.Equal(["Composants, fichiers et tâches retirés", "Réglages et registre", "Fichier de réponses"], differences.Parts.Select(p => p.Title));
        Assert.Contains("components.removeAppx[0]", differences.Parts[0].Rows[0].ToolTip, StringComparison.Ordinal);
        foreach (var (search, name) in new[] { ("fuseau", "Fuseau horaire"), ("unattend.timezone", "Fuseau horaire"), ("tokyo", "Fuseau horaire"), ("lea", "Propriétaire"), ("BINGNEWS", "Application retirée"), ("et registre", "Réglage") })
        {
            differences.SearchText = search;
            Assert.Equal(name, Assert.Single(Assert.Single(differences.Parts).Rows).Name);
            Assert.Same(differences.Parts[0], differences.SelectedPart);
        }

        differences.SearchText = "absent";
        Assert.True(differences is { IsNotFound: true, IsEmpty: false, SelectedPart: null });
        differences.SearchText = " ";
        Assert.Equal(3, differences.Parts.Count);
    }

    [Fact]
    public void ImportSearch_ChecksOnlyWhatItShows_AndImportsTheRest()
    {
        var import = PresetImporter.Read(System.Text.Encoding.UTF8.GetBytes(AnswerFile), "autounattend.xml");
        var window = new PresetImportViewModel(import, new Preset(), _host.Dialogs);
        var total = window.Parts.Sum(p => p.All.Count);
        window.SearchText = "fuseau";
        var part = Assert.Single(window.ShownParts);
        Assert.Equal(("unattend", "1/1"), (part.Id, part.CountText));
        part.IsChecked = false;
        window.SearchText = "absent";
        Assert.True(window.IsNotFound);
        window.SearchText = string.Empty;
        Assert.Equal(total - 1, window.Parts.SelectMany(p => p.Rows).Count(r => r.IsChecked));
        window.SearchText = "fuseau";
        window.ImportCommand.Execute(null);
        Assert.Equal(("Romance Standard Time", "PC-01"), (window.Result!.Preset.Unattend.TimeZone, window.Result.Preset.Unattend.ComputerName));
    }

    [Fact]
    public void Version_SaysWhenItWasBuilt()
    {
        static VersionRow Row(params string[] builds) => new(new PresetVersion(1, DateTimeOffset.UnixEpoch, "x", builds));
        var row = Row("20261220-140500-BC6E08", "20261212-091500-AAAAAA");
        Assert.Equal(("Construite le 20/12/2026 à 14:05", "20261220-140500-BC6E08\n20261212-091500-AAAAAA"), (row.Built, row.Builds));
        Assert.Null(Row().Built);
        Assert.Equal("Construite", Row("autre").Built);
    }

    [Fact]
    public void TextsToReview_AreNamed()
    {
        var window = new AnonymousCopyViewModel(new Preset { PostSetup = { Scripts = { new() { Name = "Profil", Content = "echo Bonjour à tous" } } } });
        var row = Assert.Single(window.ToReview, r => r.Path.EndsWith("content", StringComparison.Ordinal));
        Assert.Equal("Logiciels et post-installation : script Profil : texte", row.Name);
        Assert.StartsWith(row.Name + "\npostSetup.scripts[0].content", row.ToolTip, StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_AreExplainedByTheDocumentation()
    {
        Assert.StartsWith("Fuseau horaire", SettingDescriptions.Find("unattend.timeZone"), StringComparison.Ordinal);
        Assert.NotNull(SettingDescriptions.Find("settings.timeZone"));
        Assert.NotEqual(SettingDescriptions.Find("settings.timeZone"), SettingDescriptions.Find("unattend.timeZone"));
        Assert.Null(SettingDescriptions.Find("unattend.absent"));

        // La plupart des réglages sont expliqués ; les autres gardent leur chemin.
        var paths = Ntlike.Core.Import.PresetParts.All.Where(p => p.Id != PresetParts.HeaderId).SelectMany(p => Leaves(p.Id)).ToList();
        var explained = paths.Count(p => SettingDescriptions.Find(p) is { Length: > 0 });
        Assert.True(explained > paths.Count / 2, $"{explained}/{paths.Count}");
        Assert.All(paths.Select(SettingDescriptions.Find).OfType<string>(), t => Assert.DoesNotContain('`', t));

        IEnumerable<string> Leaves(string part)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(PresetSerializer.Save(new Preset()));
            foreach (var step in part.Split('.'))
            {
                node = node?[step];
            }

            return node is System.Text.Json.Nodes.JsonObject o ? o.Select(p => part + "." + p.Key) : [];
        }
    }

    [Fact]
    public void AnonymousCopy_LeavesThePresetAlone()
    {
        Preset.Unattend.RegisteredOrganization = "Lycée Curie";
        var path = Combine("copie.ntlike.json");
        _host.Dialogs.FilesToSave.Enqueue(path);
        _windows.Actions.Enqueue(w =>
        {
            var window = Assert.IsType<AnonymousCopyViewModel>(w);
            Assert.Contains(window.Differences.Parts.SelectMany(p => p.Rows), r => r.Before == "Lycée Curie");
            window.SaveCommand.Execute(null);
        });
        Exchange.CopyAnonymouslyCommand.Execute(null);
        Assert.DoesNotContain("Curie", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal("Lycée Curie", Preset.Unattend.RegisteredOrganization);
    }

    [Fact]
    public async Task WorkLostInACrash_IsOffered()
    {
        var root = Combine("travail");
        new PresetAutosave(root).Save(new Preset { Name = "Perdu" }, null);
        var lost = Assert.Single(Directory.EnumerateFiles(root));

        // Le programme qui a écrit la copie n'est plus celui qui porte ce numéro.
        File.WriteAllText(lost, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(lost), "\"processStart\": *[0-9]+", "\"processStart\": 1"));
        using var host = new TestHost(services => services.AddSingleton(_ => new PresetAutosave(root)));
        await host.Main.InitializeAsync();
        Assert.Contains(host.Dialogs.Messages, m => m.Kind == "confirm" && m.Message.Contains("« Perdu »", StringComparison.Ordinal));
        Assert.Equal("Perdu", host.Session.Preset.Name);
        Assert.True(host.Session.IsDirty);
        Assert.False(File.Exists(lost));

        // Le travail repris est aussitôt gardé à son tour, puis la copie disparaît à la fermeture normale.
        Assert.NotEmpty(Directory.EnumerateFiles(root));
        await host.Get<AppLifetime>().ShutdownAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(Directory.EnumerateFiles(root));
    }

    [Fact]
    public void SavedPreset_NeedsNoCopy()
    {
        var root = Combine("travail");
        using var host = new TestHost(services => services.AddSingleton(_ => new PresetAutosave(root)));
        var autosave = host.Get<AutosaveService>();
        autosave.Tick();
        Assert.False(Directory.Exists(root) && Directory.EnumerateFiles(root).Any());
        host.Session.Preset.Name = "En cours";
        host.Session.MarkDirty();
        autosave.Tick();
        Assert.NotEmpty(Directory.EnumerateFiles(root));
        host.Dialogs.FilesToSave.Enqueue(Combine("en-cours.ntlike.json"));
        Assert.True(host.Get<PresetDocumentService>().Save());
        autosave.Tick();
        Assert.Empty(Directory.EnumerateFiles(root));
    }

    [Fact]
    public async Task KeptSettings_AreEditedAndRemovedOneByOne()
    {
        _windows.Actions.Enqueue(w => ((PresetImportViewModel)w).ImportCommand.Execute(null));
        await Exchange.ImportAsync(Write("autounattend.xml", AnswerFile));
        var page = _host.Get<UnattendViewModel>();
        var kept = page.Fragments.Items.OfType<FragmentViewModel>().Single(f => f.Settings.Any(s => s.Name == "Premier"));
        kept.Settings.Single(s => s.Name == "Premier").Value = "un & deux";
        Assert.Contains("<Premier>un &amp; deux</Premier>", kept.Xml.Text, StringComparison.Ordinal);
        kept.Settings.Single(s => s.Name == "Second").RemoveCommand.Execute(null);
        Assert.Equal("un & deux", Assert.Single(kept.Settings).Value);
        Assert.Equal(kept.Xml.Text, ((UnattendFragment)kept.Model).Xml);
        Assert.Null(FragmentXml.Check(kept.Xml.Text, out _));
        Assert.True(_host.Session.IsDirty);
    }

    [Fact]
    public void FragmentSettings_KeepCommentsAndLayout()
    {
        const string Xml = """
            <component name="Microsoft-Windows-Shell-Setup">
              <!-- imposé par l'atelier -->
              <Display>
                <DPI>96</DPI>
              </Display>
              <FirstLogonCommands>
                <SynchronousCommand wcm:action="add"><Order>1</Order><CommandLine>a</CommandLine></SynchronousCommand>
                <SynchronousCommand wcm:action="add"><Order>2</Order><CommandLine>b</CommandLine></SynchronousCommand>
              </FirstLogonCommands>
            </component>
            """;
        var settings = FragmentSettings.List(Xml);
        Assert.Equal(5, settings.Count);
        Assert.Equal(new FragmentSetting("Shell-Setup", "FirstLogonCommands/SynchronousCommand[2]/CommandLine", "b"), settings[4]);
        Assert.Equal(Xml.Replace("96", "120", StringComparison.Ordinal), FragmentSettings.SetValue(Xml, 0, "120"), ignoreLineEndingDifferences: true);
        var without = FragmentSettings.Remove(Xml, 0);
        Assert.DoesNotContain("Display", without, StringComparison.Ordinal);
        Assert.Contains("<!-- imposé par l'atelier -->", without, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns", without, StringComparison.Ordinal);
        Assert.Empty(FragmentSettings.List("<component"));
        Assert.Equal("UserData (retiré)", Assert.Single(FragmentSettings.List("<component name=\"Microsoft-Windows-Setup\"><UserData wcm:action=\"remove\" /></component>")).Name);
    }

    [Fact]
    public void ImportedPartitions_StayEditableOnTheDiskTab()
    {
        var file = PresetImporter.Read(System.Text.Encoding.UTF8.GetBytes("""
            <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                  <DiskConfiguration>
                    <Disk wcm:action="add">
                      <DiskID>0</DiskID>
                      <WillWipeDisk>true</WillWipeDisk>
                      <CreatePartitions>
                        <CreatePartition wcm:action="add"><Order>1</Order><Type>EFI</Type><Size>300</Size></CreatePartition>
                        <CreatePartition wcm:action="add"><Order>2</Order><Type>MSR</Type><Size>16</Size></CreatePartition>
                        <CreatePartition wcm:action="add"><Order>3</Order><Type>Primary</Type><Size>80000</Size></CreatePartition>
                        <CreatePartition wcm:action="add"><Order>4</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>
                      </CreatePartitions>
                      <ModifyPartitions>
                        <ModifyPartition wcm:action="add"><Order>1</Order><PartitionID>1</PartitionID><Format>FAT32</Format><Label>System</Label></ModifyPartition>
                        <ModifyPartition wcm:action="add"><Order>2</Order><PartitionID>3</PartitionID><Format>NTFS</Format><Label>Windows</Label><Letter>C</Letter></ModifyPartition>
                        <ModifyPartition wcm:action="add"><Order>3</Order><PartitionID>4</PartitionID><Format>NTFS</Format><Label>Donnees</Label><Letter>D</Letter></ModifyPartition>
                      </ModifyPartitions>
                    </Disk>
                  </DiskConfiguration>
                  <ImageInstall><OSImage><InstallTo><DiskID>0</DiskID><PartitionID>3</PartitionID></InstallTo></OSImage></ImageInstall>
                </component>
              </settings>
            </unattend>
            """), "autounattend.xml");
        var fragment = Assert.Single(file.Preset.Unattend.Fragments, f => f.Name == "Partitions");
        Assert.Equal(4, PartitionPlan.TryRead(fragment)?.Partitions.Count);
    }
}
