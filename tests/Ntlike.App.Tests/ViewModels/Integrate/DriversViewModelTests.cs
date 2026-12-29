using System.Text;
using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class DriversViewModelTests
{
    private const string Folder = @"D:\Pilotes\Dell";

    private static DriversViewModel Open(IntegrateHost host, params DriverSource[] sources)
    {
        var preset = new Preset();
        preset.Drivers.Sources.AddRange(sources);
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        return Page(host);
    }

    private static DriversViewModel Page(IntegrateHost host)
    {
        var page = host.Page<DriversViewModel>();
        page.InspectionDelay = TimeSpan.Zero;
        return page;
    }

    private static string Inf(string setupClass, string decoration, string provider = "Intel", string catalog = "CatalogFile=pilote.cat") =>
        $"""
        [Version]
        Signature="$Windows NT$"
        Class={setupClass}
        Provider=%Fournisseur%
        DriverVer=06/21/2024,12.19.2.62
        {catalog}

        [Manufacturer]
        %Fournisseur%=Modeles,{decoration}

        [Modeles.{decoration}]
        %Appareil%=Installation,PCI\VEN_8086&DEV_15FB

        [Strings]
        Fournisseur="{provider}"
        Appareil="Contrôleur réseau"
        """;

    /// <summary>Dossier d'un constructeur : réseau (UTF-16), stockage, son non signé, et un pilote ARM64 dans un sous-dossier.</summary>
    private static IntegrateHost WithDellFolder(IntegrateHost host)
    {
        host.Inputs
            .AddText(Folder + @"\e1d.inf", Inf("Net", "NTamd64.10.0...22000", "Intel Société"), Encoding.Unicode)
            .AddText(Folder + @"\Stockage\iaStorVD.inf", Inf("SCSIAdapter", "NTamd64"))
            .AddText(Folder + @"\Audio\hdx.inf", Inf("MEDIA", "NTamd64", "Realtek", catalog: string.Empty))
            .AddText(Folder + @"\ARM64\e1darm.inf", Inf("Net", "NTarm64.10.0"));
        return host;
    }

    private static List<DriverInfo> ImageDrivers() =>
    [
        new() { PublishedName = "oem0.inf", OriginalFileName = @"C:\Windows\System32\DriverStore\FileRepository\iastorvd.inf_amd64_1\iastorvd.inf", ClassName = "SCSIAdapter", ProviderName = "Intel Corporation", Version = "18.6.1.1016", Date = "2/1/2024", BootCritical = true },
        new() { PublishedName = "oem1.inf", OriginalFileName = "netwtw10.inf", ClassName = "Net", ProviderName = "Intel Corporation", Version = "23.30.0.6", Date = "02/12/2024" },
        new() { PublishedName = "oem2.inf", OriginalFileName = "netwtw08.inf", ClassName = "Net", ProviderName = "Intel Corporation", Version = "22.0.0.1" },
        new() { PublishedName = "usb.inf", OriginalFileName = "usb.inf", ClassName = "USB", ProviderName = "Microsoft", Inbox = true },
    ];

    [Fact]
    public void LoadsThePresetWithoutMarkingItDirty() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost());
        var page = Open(
            host,
            new DriverSource { Path = Folder, Label = "OptiPlex 7020", Targets = ImageTargets.All, Recurse = false },
            new DriverSource { Path = @"E:\absent.inf", Enabled = false });

        await page.OnActivatedAsync();

        Assert.Equal(2, page.Sources.Count);
        var item = page.Sources[0];
        Assert.Same(item, page.SelectedSource);
        Assert.Equal("OptiPlex 7020", item.Name);
        Assert.Equal(Folder, item.Caption);
        Assert.True(item.IsFolder);
        Assert.False(item.Recurse);
        Assert.Equal("1 pilote", item.ContentText);
        Assert.True(item.Targets.BootSetup);
        Assert.Equal("absent.inf", page.Sources[1].Name);
        Assert.Equal(@"E:\", page.Sources[1].Caption);
        Assert.False(page.Sources[1].IsFolder);
        Assert.Equal("Introuvable", page.Sources[1].ContentText);
        
        Assert.False(host.Session.IsDirty);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void AddsFoldersAndInfFilesButNotArchives() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost()).WithFiles(@"D:\Pilotes\paquet.zip");
        var page = Open(host);

        host.Dialogs.FoldersToOpen.Enqueue(Folder);
        page.AddFolderCommand.Execute(null);
        host.Dialogs.FilesToOpen.Enqueue(Folder + @"\e1d.inf");
        page.AddFilesCommand.Execute(null);
        await page.Inspection;

        Assert.Equal([Folder, Folder + @"\e1d.inf"], host.Session.Preset.Drivers.Sources.Select(s => s.Path));
        Assert.All(host.Session.Preset.Drivers.Sources, s => Assert.Equal(ImageTargets.Install, s.Targets));
        Assert.Equal("4 pilotes", page.Sources[0].ContentText);
        Assert.Equal("1 pilote", page.Sources[1].ContentText);
        Assert.True(host.Session.IsDirty);
        Assert.Empty(host.Dialogs.Messages);

        Assert.Equal(0, page.AddPaths([Folder + @"\", @"D:\Pilotes\paquet.zip"]));
        Assert.Equal(2, page.Sources.Count);
        Assert.Same(page.Sources[0], page.SelectedSource);
        var warning = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("warning", warning.Kind);
        Assert.Contains("paquet.zip", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Décompressez", warning.Message, StringComparison.Ordinal);
    });

    [Fact]
    public void EditsWriteThePreset() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost());
        var page = Open(host, new DriverSource { Path = Folder }, new DriverSource { Path = Folder + @"\Audio" });
        var item = page.Sources[0];
        var model = host.Session.Preset.Drivers.Sources[0];

        item.Label = "Portables";
        item.Recurse = false;
        item.Targets.BootWinPE = true;
        item.Enabled = false;

        Assert.Equal("Portables", model.Label);
        Assert.False(model.Recurse);
        Assert.Equal(ImageTargets.Install | ImageTargets.BootWinPE, model.Targets);
        Assert.False(model.Enabled);
        Assert.True(host.Session.IsDirty);

        item.Label = " ";
        Assert.Null(model.Label);
        Assert.Equal("Dell", item.Name);

        item.Path.Text = Folder + @"\Stockage";
        await page.Inspection;
        Assert.Equal(Folder + @"\Stockage", model.Path);
        Assert.Equal("Stockage", item.Name);
        Assert.Equal("1 pilote", item.ContentText);

        page.SelectedSource = page.Sources[1];
        page.RemoveCommand.Execute(null);
        Assert.Same(model, Assert.Single(host.Session.Preset.Drivers.Sources));
        Assert.Same(item, page.SelectedSource);
        page.RemoveCommand.Execute(null);
        Assert.Empty(page.Sources);
        Assert.False(page.RemoveCommand.CanExecute(null));
        await page.Inspection;
    });

    [Fact]
    public void ExplainsWhatIsWrongWithASource() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(@"D:\Pilotes\setup.exe", @"D:\Vide\lisezmoi.txt", @"D:\Profond\x64\net.inf");
        var page = Open(
            host,
            new DriverSource { Path = @"D:\Absent" },
            new DriverSource { Path = @"D:\Pilotes\setup.exe" },
            new DriverSource { Path = @"D:\Vide" },
            new DriverSource { Path = @"D:\Profond", Recurse = false },
            new DriverSource { Path = @"{media}\Pilotes" },
            new DriverSource { Path = " " });

        await page.OnActivatedAsync();

        Assert.Equal(IssueSeverity.Error, page.Sources[0].AttentionSeverity);
        Assert.Contains("Introuvable", page.Sources[0].AttentionText, StringComparison.Ordinal);
        Assert.Contains("décompressez", page.Sources[1].AttentionText, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Warning, page.Sources[2].AttentionSeverity);
        Assert.Contains("Aucun fichier .inf", page.Sources[2].AttentionText, StringComparison.Ordinal);
        Assert.Contains("sous-dossiers", page.Sources[3].AttentionText, StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Info, page.Sources[4].Issues.Highest);
        Assert.Contains("attendu", page.Sources[5].AttentionText, StringComparison.Ordinal);

        page.Sources[0].Enabled = false;
        await page.Inspection;
        Assert.False(page.Sources[0].NeedsAttention);
    });

    [Fact]
    public void WarnsAboutImagesThatAreNotProcessed() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost());
        var page = Open(host, new DriverSource { Path = Folder, Targets = ImageTargets.Install | ImageTargets.WinRE | ImageTargets.BootWinPE });

        await page.OnActivatedAsync();
        Assert.Contains("Non traité : WinRE, WinPE", page.Sources[0].AttentionText, StringComparison.Ordinal);
        Assert.Contains("« Images de démarrage »", page.Sources[0].AttentionText, StringComparison.Ordinal);

        host.Session.Preset.BootImage = new BootImageOptions { Enabled = true, ServiceWinRE = true };
        await page.OnActivatedAsync();
        Assert.False(page.Sources[0].NeedsAttention);

        host.Session.Preset.BootImage = new BootImageOptions();
        page.Sources[0].Targets.Install = false;
        page.Sources[0].Targets.BootSetup = true;
        await page.Inspection;
        Assert.Contains("Non traité : WinRE, WinPE, Programme d'installation", page.Sources[0].AttentionText, StringComparison.Ordinal);
    });

    [Fact]
    public void AnalysisReadsInfFilesAndComparesArchitectures() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost()).WithEdition();
        var page = Open(host, new DriverSource { Path = Folder, Targets = ImageTargets.Install | ImageTargets.BootWinPE });
        var contents = page.Contents;
        Assert.False(contents.HasAnalysis);

        await contents.AnalyzeCommand.ExecuteAsync(null);

        Assert.True(contents.HasAnalysis);
        Assert.Equal(["e1darm.inf", "hdx.inf", "e1d.inf", "iaStorVD.inf"], contents.Drivers.Select(d => d.FileName));
        var net = contents.Drivers.Single(d => d.FileName == "e1d.inf");
        Assert.Equal("Intel Société", net.Provider);
        Assert.Equal("Réseau", net.ClassLabel);
        Assert.Equal("12.19.2.62", net.Version);
        Assert.Equal(new DateOnly(2024, 6, 21), net.Date);
        Assert.Equal("x64", net.Architectures);
        Assert.Equal(("Non signé", "Aucune"), (net.Status, net.Signature));
        Assert.Contains("mode test", net.ToolTip, StringComparison.Ordinal);
        Assert.Null(net.Folder);
        Assert.Equal("ARM64", contents.Drivers[0].Folder);
        Assert.True(contents.Drivers[0].IsSkipped);
        Assert.Equal("Non signé", contents.Drivers[1].Status);
        Assert.Contains("3 pilotes à intégrer (x64), 1 ignoré", contents.Summary, StringComparison.Ordinal);
        Assert.Contains("3 à vérifier", contents.Summary, StringComparison.Ordinal);
        Assert.Contains("1 pilote inutile dans boot.wim", contents.Issues.Text, StringComparison.Ordinal);

        contents.Filter = DriverFilter.Attention;
        Assert.Equal(["hdx.inf", "e1d.inf", "iaStorVD.inf"], contents.Drivers.Select(d => d.FileName));
        contents.Filter = DriverFilter.Skipped;
        Assert.Equal("e1darm.inf", Assert.Single(contents.Drivers).FileName);
        contents.Filter = DriverFilter.All;
        contents.SearchText = "societe reseau";
        Assert.Equal("e1d.inf", Assert.Single(contents.Drivers).FileName);
        contents.SearchText = string.Empty;

        // Sans filtrage, le pilote ARM64 est soumis à DISM.
        page.SkipArchitectureMismatch = false;
        Assert.False(host.Session.Preset.Drivers.SkipArchitectureMismatch);
        Assert.False(contents.Drivers[0].IsSkipped);
        Assert.Equal("Incompatible avec x64", contents.Drivers[0].Status);
        Assert.Equal(IssueSeverity.Warning, contents.Drivers[0].Severity);
        Assert.Empty(host.Dialogs.Messages);
        Assert.False(host.Host.Get<BusyService>().IsBusy);
    });

    [Fact]
    public void AnalysisFollowsTheSelectedEditionAndTheSources() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost());
        var page = Open(host);
        Assert.False(page.Contents.AnalyzeCommand.CanExecute(null));

        page.AddPaths([Folder]);
        Assert.True(page.Contents.AnalyzeCommand.CanExecute(null));
        await page.Contents.AnalyzeCommand.ExecuteAsync(null);
        Assert.False(page.Contents.IsStale);

        host.WithEdition(ImageArchitecture.Arm64);
        Assert.Contains("1 pilote à intégrer (ARM64), 3 ignorés", page.Contents.Summary, StringComparison.Ordinal);

        page.Sources[0].Label = "Dell";
        Assert.False(page.Contents.IsStale);
        page.Sources[0].Recurse = false;
        Assert.True(page.Contents.IsStale);
        page.Sources[0].Recurse = true;
        Assert.False(page.Contents.IsStale);

        host.Session.LoadPreset(new Preset(), null);
        Assert.False(page.Contents.HasAnalysis);
        Assert.Empty(page.Contents.Drivers);
        Assert.Empty(page.Contents.Summary);
        await page.Inspection;
    });

    [Theory]
    [InlineData(@"D:\")]
    [InlineData("d:/")]
    [InlineData(@"D:\Pilotes")]
    [InlineData(@"D:\Pilotes\")]
    public void FolderOfEachDriver_IsRelativeToTheSource_EvenAtADriveRoot(string root)
    {
        using var host = new IntegrateHost();
        var folder = WinPath.TrimTrailingSeparator(root);
        host.Inputs.AddText(WinPath.Combine(folder, "a.inf"), "[Version]").AddText(WinPath.Combine(folder, "Net", "x64", "a.inf"), "[Version]");

        var drivers = DriverSourceAnalyzer.Analyze([new DriverSourceRequest("x", root, Recurse: true, ImageTargets.Install)], host.Inputs).Drivers;

        Assert.Equal(["", @"Net\x64"], drivers.Select(d => d.Folder).Order());
    }

    [Fact]
    public void CancelledAnalysisKeepsWhatWasRead()
    {
        var host = WithDellFolder(new IntegrateHost());
        using var cancellation = new CancellationTokenSource();
        var source = new DriverSourceRequest("Dell", Folder, Recurse: true, ImageTargets.Install);

        var limited = DriverSourceAnalyzer.Analyze([source], host.Inputs, maxFiles: 2);
        Assert.Equal(2, limited.Drivers.Count);
        Assert.Equal(4, limited.Total);
        Assert.False(limited.IsComplete);

        cancellation.Cancel();
        var cancelled = DriverSourceAnalyzer.Analyze([source], host.Inputs, cancellationToken: cancellation.Token);
        Assert.Empty(cancelled.Drivers);
        Assert.False(cancelled.IsComplete);
        host.Dispose();
    }

    [Fact]
    public void AnalysisFailureIsShownAndTheCommandStaysUsable() => UiThread.Run(async () =>
    {
        var inputs = new FaultyPlanInputs { OnAccess = () => throw new IOException("Le chemin réseau n'a pas été trouvé.") };
        using var host = new IntegrateHost(inputs);
        var page = Open(host, new DriverSource { Path = @"\\serveur\pilotes" });

        await page.OnActivatedAsync();
        Assert.Contains("chemin réseau", page.StatusMessage, StringComparison.Ordinal);
        Assert.False(page.IsBusy);

        await page.Contents.AnalyzeCommand.ExecuteAsync(null);
        var error = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("error", error.Kind);
        Assert.Contains("chemin réseau", error.Message, StringComparison.Ordinal);
        Assert.False(page.Contents.HasAnalysis);
        Assert.True(page.Contents.AnalyzeCommand.CanExecute(null));

        inputs.OnAccess = null;
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Null(page.StatusMessage);
    });

    [Fact]
    public void UnsignedDriversNeedAConfirmation() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = Open(host);

        host.Dialogs.ConfirmAnswer = false;
        page.ForceUnsigned = true;
        Assert.False(page.ForceUnsigned);
        Assert.False(host.Session.Preset.Drivers.ForceUnsigned);
        Assert.False(host.Session.IsDirty);

        host.Dialogs.ConfirmAnswer = true;
        page.ForceUnsigned = true;
        Assert.True(host.Session.Preset.Drivers.ForceUnsigned);
        Assert.True(host.Session.IsDirty);
        Assert.Contains("mode test", page.ForceUnsignedNotice, StringComparison.Ordinal);
        Assert.Equal(2, host.Dialogs.Messages.Count(m => m.Kind == "confirm"));

        host.WithEdition(ImageArchitecture.Arm64);
        Assert.Contains("Sans effet", page.ForceUnsignedNotice, StringComparison.Ordinal);

        page.ForceUnsigned = false;
        host.Session.Settings.ConfirmRiskyRemovals = false;
        page.ForceUnsigned = true;
        Assert.Equal(2, host.Dialogs.Messages.Count(m => m.Kind == "confirm"));
        await page.Inspection;
    });

    [Fact]
    public void RemovalListsThirdPartyDriversOfTheImage() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Dism.Drivers.AddRange(ImageDrivers());
        var preset = new Preset();
        preset.Drivers.RemoveDrivers.AddRange(["OEM2.INF", "absent*.inf"]);
        host.Session.LoadPreset(preset, null);
        host.WithMountedImage();
        var page = Page(host);

        await page.OnActivatedAsync();

        var removal = page.ThirdParty;
        Assert.True(removal.Image.HasImage);
        Assert.False(removal.Image.IsLoading);
        Assert.False(removal.ShowsPatterns);
        Assert.Equal(["iastorvd.inf", "netwtw08.inf", "netwtw10.inf"], removal.List.Rows.Select(i => i.Name).Order());
        Assert.Equal(["oem2.inf"], removal.List.AllRows.Where(i => i.IsRemoved == true).Select(i => i.PublishedName));
        Assert.Equal("3 pilotes, 1 à retirer", removal.Summary);
        Assert.Contains("absent*.inf", removal.Notice, StringComparison.Ordinal);
        Assert.False(host.Session.IsDirty);

        removal.List.Find("oem1.inf")!.IsRemoved = true;
        Assert.Equal(["OEM2.INF", "absent*.inf", "netwtw10.inf"], host.Session.Preset.Drivers.RemoveDrivers);
        Assert.True(host.Session.IsDirty);
        removal.List.Find("oem2.inf")!.IsRemoved = false;
        Assert.Equal(["absent*.inf", "netwtw10.inf"], host.Session.Preset.Drivers.RemoveDrivers);
        Assert.Equal(["absent*.inf", "netwtw10.inf"], removal.Patterns.Items);
        Assert.Empty(host.Session.Preset.Drivers.RemoveInboxDrivers);
    });

    [Fact]
    public void KeepingADriverLeavesTheWildcardAndAddsAnException() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Dism.Drivers.AddRange(ImageDrivers());
        var preset = new Preset();
        preset.Drivers.RemoveDrivers.Add("netwtw*.inf");
        host.Session.LoadPreset(preset, null);
        host.WithMountedImage();
        var page = Page(host);
        await page.OnActivatedAsync();
        var row = page.ThirdParty.List.Find("oem1.inf")!;
        Assert.Equal(("À retirer", "netwtw*.inf"), (row.ChoiceText, row.ChoiceDetail));

        row.IsRemoved = false;

        Assert.Equal(["netwtw*.inf", "!netwtw10.inf"], host.Session.Preset.Drivers.RemoveDrivers);
        Assert.Equal((RowChoice.Kept, "Conservé"), (row.Choice, row.ChoiceText));
        Assert.True(page.ThirdParty.List.Find("oem2.inf")!.IsRemoved);
        Assert.Null(page.ThirdParty.Notice);

        row.IsRemoved = true;
        Assert.Equal(["netwtw*.inf"], host.Session.Preset.Drivers.RemoveDrivers);
    });

    [Fact]
    public void BootDriversAreFlaggedAndConfirmedOnlyOnRequest() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        host.Dism.Drivers.AddRange(ImageDrivers());
        host.WithMountedImage();
        var page = Page(host);
        await page.OnActivatedAsync();
        var boot = page.ThirdParty.List.Find("oem0.inf")!;
        Assert.NotNull(boot.Warning);
        Assert.Null(page.ThirdParty.List.Find("oem1.inf")!.Warning);

        host.Dialogs.ConfirmAnswer = false;
        boot.IsRemoved = true;
        Assert.False(boot.IsRemoved);
        Assert.Empty(host.Session.Preset.Drivers.RemoveDrivers);
        Assert.Contains("iastorvd.inf", Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        boot.IsRemoved = true;
        Assert.Equal(["iastorvd.inf"], host.Session.Preset.Drivers.RemoveDrivers);
        Assert.Single(host.Dialogs.Messages);
    });

    /// <summary>Un pilote qu'une fonction protégée ou le niveau garde n'est ni « À retirer », ni compté ; sa case annule la demande.</summary>
    [Fact]
    public void DriversLeftByAProtectionOrALevelAreNotAnnouncedAsRemoved() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Inventory.Drivers.AddRange(InboxDrivers());
        var preset = new Preset { Components = { Protect = ["printing"] } };
        preset.Drivers.RemoveInboxDrivers.AddRange(["prnms*.inf", "bth.inf"]);
        host.Session.LoadPreset(preset, null);
        host.WithMountedImage();
        var page = Page(host);
        await page.OnActivatedAsync();
        ContentRow Printer() => page.Inbox.List.Find("prnms003.inf")!;
        ContentRow Bluetooth() => page.Inbox.List.Find("bth.inf")!;
        Assert.Equal((RowChoice.Kept, "Conservé pour l'impression"), (Printer().Choice, Printer().ChoiceText));
        Assert.Equal("À retirer", Bluetooth().ChoiceText);
        Assert.EndsWith(", 1 à retirer", page.Inbox.Summary, StringComparison.Ordinal);

        // Le niveau et les protections se règlent sur une autre page.
        preset.Components.Protect.Clear();
        preset.Components.Level = RemovalLevel.Native;
        await page.OnActivatedAsync();
        Assert.Equal((RowChoice.None, "Exclu : natif"), (Printer().Choice, Printer().ChoiceText));
        Assert.DoesNotContain("à retirer", page.Inbox.Summary, StringComparison.Ordinal);

        Bluetooth().IsRemoved = true;
        Assert.Equal(["prnms*.inf"], preset.Drivers.RemoveInboxDrivers);
        preset.Components.Level = RemovalLevel.Unlimited;
        await page.OnActivatedAsync();
        Assert.Equal("À retirer", Printer().ChoiceText);
    });

    private static List<ImageDriverInfo> InboxDrivers() =>
    [
        new("prnms003.inf") { ClassName = "Printer", Provider = "Microsoft", Version = "10.0.26100.1", SizeBytes = 3 * 1024 * 1024 },
        new("ntprint.inf") { ClassName = "Printer", Provider = "Microsoft", SizeBytes = 1024 * 1024 },
        new("bth.inf") { ClassName = "Bluetooth", Provider = "Microsoft" },
        new("pci.inf") { ClassName = "System", Provider = "Microsoft", SizeBytes = 2048 },
        new("iastorvd.inf") { ClassName = "SCSIAdapter", PublishedName = "oem0.inf" },
    ];

    private static async Task<DriversViewModel> OpenInbox(IntegrateHost host, params string[] patterns)
    {
        host.Inventory.Drivers.AddRange(InboxDrivers());
        var preset = new Preset();
        preset.Drivers.RemoveInboxDrivers.AddRange(patterns);
        host.Session.LoadPreset(preset, null);
        host.WithMountedImage();
        var page = Page(host);
        await page.OnActivatedAsync();
        return page;
    }

    [Fact]
    public void InboxDriversAreGroupedByClassAndRemovedByName() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = await OpenInbox(host, "prn*.inf");
        var list = page.Inbox.List;

        Assert.Equal(4, list.AllRows.Count);
        Assert.Equal(["Bluetooth", "Imprimantes", "Système"], list.Rows.Select(r => r.Name));
        var printers = list.Rows[1];
        Assert.Equal((true, 2, null), (printers.IsGroup, printers.Count, printers.IsRemoved));
        Assert.Equal("4 Mo", printers.SizeText);
        Assert.Equal("4 pilotes, 1 à retirer (3 Mo)", page.Inbox.Summary);
        Assert.False(host.Session.IsDirty);

        printers.IsExpanded = true;
        Assert.Equal(["Bluetooth", "Imprimantes", "ntprint.inf", "prnms003.inf", "Système"], list.Rows.Select(r => r.Name));

        // La case d'un groupe vaut pour toute la classe.
        printers.IsRemoved = true;
        Assert.Equal(["prn*.inf", "ntprint.inf"], host.Session.Preset.Drivers.RemoveInboxDrivers);
        Assert.True(printers.IsRemoved);
        Assert.True(host.Session.IsDirty);
        printers.IsRemoved = false;
        Assert.Equal(["prn*.inf", "!prnms003.inf"], host.Session.Preset.Drivers.RemoveInboxDrivers);
        Assert.Empty(host.Session.Preset.Drivers.RemoveDrivers);

        Assert.NotNull(list.Find("pci.inf")!.Warning);
        list.Find("pci.inf")!.IsRemoved = true;
        Assert.Contains("pci.inf", host.Session.Preset.Drivers.RemoveInboxDrivers);
    });

    [Fact]
    public void InboxDriversAcceptAnyPattern() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = await OpenInbox(host);
        page.Inbox.Patterns.NewItem = "*";
        page.Inbox.Patterns.AddCommand.Execute(null);
        page.Inbox.Patterns.NewItem = "!pci.inf";
        page.Inbox.Patterns.AddCommand.Execute(null);

        Assert.Equal(["*", "!pci.inf"], host.Session.Preset.Drivers.RemoveInboxDrivers);
        Assert.Equal(3, page.Inbox.List.AllRows.Count(r => r.IsRemoved == true));
        Assert.Equal(RowChoice.Kept, page.Inbox.List.Find("pci.inf")!.Choice);

        host.Session.LoadPreset(new Preset(), null);
        Assert.Empty(page.Inbox.Patterns.Items);
        Assert.All(page.Inbox.List.AllRows, r => Assert.Equal(RowChoice.None, r.Choice));
    });

    [Fact]
    public void TargetsAreSharedByBothRemovalLists() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.Inbox.Targets.WinRE = true;

        Assert.True(page.ThirdParty.Targets.WinRE);
        Assert.Equal(ImageTargets.Install | ImageTargets.WinRE, host.Session.Preset.Drivers.RemoveDriverTargets);
        await page.Inspection;
    });

    [Fact]
    public void ExportsTheDriversOfThisPcOrOfTheImageAndAddsThem() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        var folder = Directory.CreateTempSubdirectory("ntlike-export-").FullName;
        try
        {
            host.Dism.OnRun = arguments =>
            {
                var target = arguments.Split("/Destination:")[1].Trim('"');
                foreach (var (name, id) in new[] { ("e1d", DriverSamples.NetworkId), ("autre", @"PCI\VEN_1234&DEV_0001") })
                {
                    var driver = Directory.CreateDirectory(Path.Combine(target, name + ".inf_amd64_1")).FullName;
                    File.WriteAllText(Path.Combine(driver, name + ".inf"), DriverSamples.Inf(id, "Net"));
                }
            };
            host.Dialogs.FoldersToOpen.Enqueue(folder);
            page.ExportsOnlyUsed = true;
            await page.ExportHostDriversCommand.ExecuteAsync(null);

            var export = Path.Combine(folder, Environment.MachineName);
            Assert.Equal([Path.Combine(export, "Net", "e1d.inf_amd64_1")], Directory.EnumerateDirectories(Path.Combine(export, "Net")));
            Assert.Contains("/online", Assert.Single(host.Dism.Calls, c => c.Contains("export-driver", StringComparison.OrdinalIgnoreCase)), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(export, Assert.Single(host.Session.Preset.Drivers.Sources).Path);
            Assert.False(host.Host.Get<BusyService>().IsBusy);

            Assert.False(page.HasImage);
            host.WithMountedImage();
            Assert.True(page.HasImage);
            host.Dialogs.FoldersToOpen.Enqueue(folder);
            await page.ExportImageDriversCommand.ExecuteAsync(null);
            Assert.Contains(IntegrateHost.MountDirectory, host.Dism.Calls.Last(), StringComparison.Ordinal);
            Assert.Equal(2, Directory.GetDirectories(Path.Combine(folder, "Windows_11_Professionnel", "Net")).Length);
            Assert.Equal(2, page.Sources.Count);
            await page.Inspection;
        }
        finally
        {
            TestFolder.Delete(folder);
        }
    });

    [Theory]
    [InlineData(false, false, "Windows")]
    [InlineData(true, false, "administrateur")]
    public void ExportNeedsWindowsAndAnAdministrator(bool isWindows, bool isElevated, string reason) => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        (host.Machine.IsWindows, host.Machine.IsElevated) = (isWindows, isElevated);
        var page = Open(host);

        await page.ExportHostDriversCommand.ExecuteAsync(null);

        Assert.Contains(reason, Assert.Single(host.Dialogs.Messages).Message, StringComparison.Ordinal);
        Assert.Empty(host.Dism.Calls);
        Assert.Empty(page.Sources);
    });

    [Fact]
    public void FailedOrCancelledExportAddsNothing() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var folder = Directory.CreateTempSubdirectory("ntlike-export-").FullName;
        var page = Open(host);
        await page.ExportHostDriversCommand.ExecuteAsync(null);
        Assert.Empty(host.Dism.Calls);

        host.Dialogs.FoldersToOpen.Enqueue(folder);
        host.Dism.FailNext = new DismException("Échec de DISM", 5, "5", string.Empty, "Accès refusé.");
        await page.ExportHostDriversCommand.ExecuteAsync(null);
        Assert.Equal(("error", "Accès refusé."), (host.Dialogs.Messages[^1].Kind, host.Dialogs.Messages[^1].Message));

        host.Dialogs.FoldersToOpen.Enqueue(folder);
        host.Dism.Delay = TimeSpan.FromMinutes(1);
        var export = page.ExportHostDriversCommand.ExecuteAsync(null);
        Assert.True(host.Host.Get<BusyService>().IsBusy);
        page.ExportHostDriversCancelCommand.Execute(null);
        await export;

        Assert.Single(host.Dialogs.Messages);
        Assert.Empty(page.Sources);
        Assert.False(host.Host.Get<BusyService>().IsBusy);
        Assert.True(page.ExportHostDriversCommand.CanExecute(null));
        TestFolder.Delete(folder);
    });

    [Fact]
    public void AnyPathCanBeTyped() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        Assert.False(page.NewSource.AddCommand.CanExecute(null));

        page.NewSource.Text = "\"{preset}\\Pas encore là\"";
        page.NewSource.AddCommand.Execute(null);
        Assert.Equal(@"{preset}\Pas encore là", Assert.Single(host.Session.Preset.Drivers.Sources).Path);
        Assert.Empty(page.NewSource.Text);
        Assert.True(host.Session.IsDirty);
        await page.Inspection;
        Assert.True(page.Sources[0].NeedsAttention);

        page.NewSource.Text = "D:\\a|b";
        page.NewSource.AddCommand.Execute(null);
        Assert.NotNull(page.NewSource.Error);
        Assert.Single(page.Sources);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void RemovalPatternsStayUsableWithoutAnImage() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        await page.OnActivatedAsync();
        var removal = page.ThirdParty;
        Assert.False(removal.Image.HasImage);
        Assert.Empty(host.Dism.Calls);

        Assert.True(removal.ShowsPatterns);
        removal.Patterns.NewItem = "a\"b.inf";
        removal.Patterns.AddCommand.Execute(null);
        Assert.NotNull(removal.Patterns.Error);
        Assert.Empty(host.Session.Preset.Drivers.RemoveDrivers);

        removal.Patterns.NewItem = "hpdskflt.inf";
        removal.Patterns.AddCommand.Execute(null);
        Assert.Equal(["hpdskflt.inf"], host.Session.Preset.Drivers.RemoveDrivers);
        Assert.True(host.Session.IsDirty);
        Assert.Null(removal.TargetNotice);

        removal.Targets.WinRE = true;
        Assert.Equal(ImageTargets.Install | ImageTargets.WinRE, host.Session.Preset.Drivers.RemoveDriverTargets);
        Assert.Contains("WinRE", removal.TargetNotice, StringComparison.Ordinal);
    });

    [Fact]
    public void UnreadableImageIsExplainedAndCanBeReadAgain() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Dism.Drivers.AddRange(ImageDrivers());
        host.Dism.FailNext = new DismException("Échec de DISM", 1, "0x800f0830", string.Empty, "L'image doit être démontée puis remontée.");
        host.WithMountedImage();
        var page = Page(host);

        await page.OnActivatedAsync();
        Assert.Contains("démontée puis remontée", page.ThirdParty.Image.Error, StringComparison.Ordinal);
        Assert.False(page.ThirdParty.Image.HasImage);
        Assert.False(page.ThirdParty.Image.IsLoading);
        Assert.Empty(host.Dialogs.Messages);

        await page.ThirdParty.Image.RefreshCommand.ExecuteAsync(null);
        Assert.Null(page.ThirdParty.Image.Error);
        Assert.Equal(3, page.ThirdParty.List.AllRows.Count);

        host.Dism.Drivers.RemoveAt(0);
        host.Session.Contents.Invalidate();
        host.Host.Messenger.Send(new ImageContentsChanged());
        await page.ThirdParty.Image.Completion;
        Assert.Equal(2, page.ThirdParty.List.AllRows.Count);

        host.Session.Mounted = null;
        await page.ThirdParty.Image.Completion;
        Assert.False(page.ThirdParty.Image.HasImage);
    });

    [Fact]
    public void ReplacingThePresetReloadsEverything() => UiThread.Run(async () =>
    {
        using var host = WithDellFolder(new IntegrateHost());
        var page = Open(host, new DriverSource { Path = Folder });
        await page.OnActivatedAsync();

        var preset = new Preset();
        preset.Drivers.Sources.Add(new DriverSource { Path = @"{preset}\Pilotes" });
        preset.Drivers.RemoveDrivers.Add("a.inf");
        preset.Drivers.SkipArchitectureMismatch = false;
        host.Session.LoadPreset(preset, @"D:\postes.ntlike.json");
        await page.Inspection;

        Assert.Equal(@"{preset}\Pilotes", Assert.Single(page.Sources).Model.Path);
        Assert.Equal("4 pilotes", page.Sources[0].ContentText);
        Assert.Equal(["a.inf"], page.ThirdParty.Patterns.Items);
        Assert.False(page.SkipArchitectureMismatch);
        Assert.False(host.Session.IsDirty);

        page.Sources[0].Recurse = false;
        Assert.False(preset.Drivers.Sources[0].Recurse);
        page.OnDeactivated();
        Assert.False(page.IsBusy);
    });

    [Theory]
    [InlineData("Net", "Réseau", true)]
    [InlineData("scsiadapter", "Contrôleurs de stockage", true)]
    [InlineData("Printer", "Imprimantes", false)]
    [InlineData("ContosoClass", "ContosoClass", false)]
    [InlineData(null, "Autres", false)]
    public void DriverClassesHaveFrenchLabels(string? className, string label, bool usefulForBoot)
    {
        Assert.Equal(label, DriverClassLabels.For(className));
        Assert.Equal(usefulForBoot, DriverClassLabels.IsUsefulForBoot(className));
    }
}
