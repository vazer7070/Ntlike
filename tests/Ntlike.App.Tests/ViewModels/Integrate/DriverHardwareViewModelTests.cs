using Ntlike.App.Services.Downloads;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Integrate;

/// <summary>Onglet « Matériel », export des pilotes et pilotes conservés.</summary>
public sealed class DriverHardwareViewModelTests : IDisposable
{
    private const string List = @"D:\Presets\parc.materiel.json";
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-materiel-").FullName;
    private readonly IntegrateHost _host = new();

    public void Dispose()
    {
        _host.Dispose();
        TestFolder.Delete(_folder);
    }

    private Preset Preset => _host.Session.Preset;

    private DriversViewModel Page => _host.Page<DriversViewModel>();

    private async Task<DriverHardwareViewModel> OpenAsync(params string[] lists)
    {
        _host.Inputs.AddText(List, DriverSamples.Json(DriverSamples.Latitude, DriverSamples.OptiPlex));
        Preset.Drivers.Hardware.AddRange(lists);
        _host.WithEdition();
        Page.InspectionDelay = TimeSpan.Zero;
        Page.Hardware.ComparisonDelay = TimeSpan.Zero;
        await Page.OnActivatedAsync();
        Page.Hardware.IsSelected = true;
        await Page.Hardware.Comparison;
        return Page.Hardware;
    }

    [Fact]
    public void Models_ShowWhatEachImageMisses() => UiThread.Run(async () =>
    {
        _host.Inputs.AddText(@"D:\Pilotes\iaStorVD.inf", DriverSamples.Inf(DriverSamples.StorageId, "SCSIAdapter"));
        Preset.Drivers.ForceUnsigned = true;
        Preset.BootImage.Enabled = true;
        Preset.BootImage.ServiceWinRE = true;
        Preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", Targets = ImageTargets.All });
        var tab = await OpenAsync(List);

        // Sans image, rien n'est « absent ».
        Assert.Equal(["Dell Latitude 5450", "Dell OptiPlex 7010"], tab.Models.Select(m => m.Name));
        Assert.Equal("4 à vérifier", tab.Models[0].Windows.Text);
        Assert.Equal("1 à vérifier", tab.Models[0].Setup.Text);
        Assert.Contains(tab.Issues.Items, i => i.Message.Contains("montez l'image", StringComparison.Ordinal));

        _host.Inventory.DriverDatabase = DriverSamples.Windows;
        _host.WithMountedImage();
        await tab.Comparison;
        Assert.Equal("2 sans pilote", tab.Models[0].Windows.Text);
        Assert.Equal("Complet", tab.Models[1].Windows.Text);
        Assert.Equal([@"PCI\VEN_8086&DEV_7D45&SUBSYS_0CB21028", DriverSamples.FingerprintId], tab.Devices.Where(d => d.Severity == IssueSeverity.Warning).Select(d => d.Id));
        Assert.Equal("boot.wim 2, boot.wim 1, WinRE", tab.Devices.Single(d => d.Id == DriverSamples.NetworkId).Images);

        tab.Filter = DeviceFilter.All;
        var storage = tab.Devices.Single(d => d.Id == DriverSamples.StorageId);
        Assert.Equal(("Pilote ajouté", "iaStorVD.inf", "20.2.6.1025", "Aucune"), (storage.State, storage.Driver, storage.Version, storage.Signature));
        tab.Filter = DeviceFilter.Hidden;
        Assert.Equal(["Realtek USB GbE (station d'accueil)"], tab.Devices.Select(d => d.Name).Distinct());
        Assert.False(_host.Session.IsDirty);
    });

    [Fact]
    public void ACoveredModel_SaysSo_AndTheDiskToEraseIsNamed() => UiThread.Run(async () =>
    {
        Preset.Unattend.Enabled = true;
        Preset.Unattend.DiskLayout = DiskLayoutKind.UefiGpt;
        Preset.Unattend.TargetDisk.Choice = TargetDiskChoice.Smallest;
        _host.Inventory.DriverDatabase = DriverSamples.Windows;
        _host.WithEdition().WithMountedImage();
        var tab = await OpenAsync(List);
        Assert.Contains("KIOXIA", tab.SelectedModel!.Disks, StringComparison.Ordinal);
        Assert.StartsWith("Fichier de réponses : disque 0, ", tab.SelectedModel.Disks, StringComparison.Ordinal);

        // Même contrôleur NVMe et USB : l'image boot.wim, montée ensuite, complète le modèle.
        foreach (var index in new[] { 1, 2 })
        {
            _host.Session.Mounted = _host.Session.Mounted! with { ImageFile = IntegrateHost.MediaRoot + @"\sources\boot.wim", Index = index };
            await tab.Comparison;
        }

        var optiplex = tab.Models[1];
        Assert.Equal(("Complet", "Complet", "Complet", "1 à vérifier"), (optiplex.Windows.Text, optiplex.WinPE.Text, optiplex.Setup.Text, optiplex.WinRE.Text));
    });

    /// <summary>Liste de Get-PnpDevice : sans identifiants de classe, un pilote de Windows peut servir ; monter l'image n'y changerait rien.</summary>
    [Fact]
    public void IncompleteList_StaysToVerify_AndNeverAsksForAMountedImage() => UiThread.Run(async () =>
    {
        const string Path = @"D:\Presets\pnp.materiel.json";
        _host.Inputs.AddText(Path, DriverSamples.Json(new HardwareComputer
        {
            Name = "PC",
            Model = "Vieux",
            Devices = [new HardwareDevice { Name = "NVMe", Class = "SCSIAdapter", InstanceId = @"PCI\VEN_144D&DEV_A80A\4", HardwareIds = [@"PCI\VEN_144D&DEV_A80A"], AreIdsDerived = true }],
        }));
        _host.Inventory.DriverDatabase = DriverSamples.Windows;
        _host.WithEdition().WithMountedImage();
        var tab = await OpenAsync(Path);
        Assert.Equal("1 à vérifier", tab.Models[0].Windows.Text);
        foreach (var index in new[] { 1, 2 })
        {
            _host.Session.Mounted = _host.Session.Mounted! with { ImageFile = IntegrateHost.MediaRoot + @"\sources\boot.wim", Index = index };
            await tab.Comparison;
        }

        // Il ne reste que WinRE, dont les pilotes ne sont pas connus.
        var issue = Assert.Single(tab.Issues.Items, i => i.Message.Contains("montez", StringComparison.Ordinal));
        Assert.Equal("À vérifier : montez WinRE pour lire ses pilotes.", issue.Message);
    });

    [Fact]
    public void GenericDriver_IsToTreat_ForInformation() => UiThread.Run(async () =>
    {
        const string Path = @"D:\Presets\carte.materiel.json";
        _host.Inputs.AddText(Path, DriverSamples.Json(new HardwareComputer { Name = "PC", Model = "Station", Devices = [new HardwareDevice { Name = "NVIDIA", HardwareIds = [@"PCI\VEN_10DE&DEV_2684"], CompatibleIds = [@"PCI\CC_0300"] }] }));
        _host.Inventory.DriverDatabase = new([new("display.inf")], [(@"PCI\CC_0300", new DriverDatabaseMatch("display.inf", 0xFB, false))]);
        _host.WithEdition().WithMountedImage();
        var tab = await OpenAsync(Path);

        Assert.Equal(("1 pilote générique", IssueSeverity.Info), (tab.Models[0].Windows.Text, tab.Models[0].Windows.Severity));
        Assert.Equal(DeviceFilter.Open, tab.Filter);
        Assert.Equal(("NVIDIA", "Pilote générique"), (Assert.Single(tab.Devices).Name, tab.Devices[0].State));
    });

    /// <summary>Le dossier que FOS copie pour ce modèle compte pour Windows installé ; une liste illisible ne filtre rien.</summary>
    [Fact]
    public void FogFolders_Count_AndAnUnreadableListFiltersNothing() => UiThread.Run(async () =>
    {
        _host.Inputs.AddText(@"D:\FOG\r.inf", DriverSamples.Inf(DriverSamples.StorageId, "SCSIAdapter")).AddText(@"D:\Pilotes\inutile.inf", DriverSamples.Inf(@"PCI\VEN_9999&DEV_0001", "Net"));
        Preset.Drivers.ForceUnsigned = true;
        Preset.Deployment.Fog.Enabled = true;
        Preset.Deployment.Fog.ModelDrivers.Enabled = true;
        Preset.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = @"D:\FOG" });
        Preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes", OnlyForHardware = true });
        var tab = await OpenAsync(List);

        // Lu dans le dossier de FOG, et refusé : pnputil n'a pas l'option de DISM pour un pilote non signé.
        Assert.Equal("Signature refusée", tab.Devices.Single(d => d.Id == DriverSamples.StorageId && d.Driver == "r.inf").State);

        await Page.Contents.AnalyzeCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(Page.Contents.Drivers).IsSkipped);
        Preset.Drivers.Hardware.Add(@"D:\absent.json");
        await Page.Contents.AnalyzeCommand.ExecuteAsync(null);
        Assert.False(Assert.Single(Page.Contents.Drivers).IsSkipped);
    });

    [Fact]
    public void UnsignedDriver_IsShownAsRefused() => UiThread.Run(async () =>
    {
        _host.Inputs.AddText(@"D:\Pilotes\iaStorVD.inf", DriverSamples.Inf(DriverSamples.StorageId, "SCSIAdapter"));
        Preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes" });
        var tab = await OpenAsync(List);
        Assert.Contains(tab.Devices, d => d is { State: "Signature refusée", Driver: "iaStorVD.inf" });
        Page.ForceUnsigned = true;
        await tab.Comparison;
        Assert.DoesNotContain(tab.Devices, d => d.State == "Signature refusée");
    });

    [Fact]
    public void Lists_AreEdited_AndProblemsAreTold() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync(@"D:\absent.json");
        Assert.Equal(("Listes de matériel (1)", false), (tab.FilesHeader, tab.ShowsFiles));
        Assert.Equal((IssueSeverity.Error, @"D:\absent.json : Introuvable."), (tab.Issues.Items[0].Severity, tab.Issues.Items[0].Message));
        Assert.Empty(tab.Models);
        Assert.False(tab.SearchPackCommand.CanExecute(null));
        Assert.False(tab.SearchCatalogCommand.CanExecute(null));

        _host.Dialogs.FilesToOpen.Enqueue(List);
        tab.AddFilesCommand.Execute(null);
        tab.Files.RemoveCommand.Execute(@"D:\absent.json");
        await tab.Comparison;
        Assert.Equal([List], Preset.Drivers.Hardware);
        Assert.True(_host.Session.IsDirty);
        Assert.Equal(2, tab.Models.Count);

        _host.Session.LoadPreset(new Preset(), null);
        await tab.Comparison;
        Assert.Empty(tab.Models);
        Assert.Equal((true, "Listes de matériel"), (tab.ShowsFiles, tab.FilesHeader));
    });

    [Fact]
    public void ThisComputer_IsReadIntoAList() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync();
        _host.Machine.IsWindows = false;
        await tab.ReadThisComputerCommand.ExecuteAsync(null);
        Assert.Contains("Windows", Assert.Single(_host.Dialogs.Messages).Message, StringComparison.Ordinal);

        _host.Machine.IsWindows = true;
        var path = Path.Combine(_folder, "poste.materiel.json");
        _host.Dialogs.FilesToSave.Enqueue(path);
        await tab.ReadThisComputerCommand.ExecuteAsync(null);
        Assert.Equal("PC-COMPTA-07.materiel.json", _host.Dialogs.LastSave.Name);
        Assert.Contains("Latitude 5450", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Equal([path], Preset.Drivers.Hardware);

        _host.Host.Hardware.Failure = new InvalidOperationException("PowerShell a échoué.");
        await tab.ReadThisComputerCommand.ExecuteAsync(null);
        Assert.Equal(("error", "PowerShell a échoué."), (_host.Dialogs.Messages[^1].Kind, _host.Dialogs.Messages[^1].Message));

        var script = Path.Combine(_folder, "releve.ps1");
        _host.Dialogs.FilesToSave.Enqueue(script);
        await tab.SaveScriptCommand.ExecuteAsync(null);
        Assert.Equal([0xEF, 0xBB, 0xBF], (await File.ReadAllBytesAsync(script)).Take(3));
    });

    [Fact]
    public void MissingDriver_IsSearchedByIdentifier_AndAdded() => UiThread.Run(async () =>
    {
        _host.Session.Settings.WorkspaceRoot = _folder;
        var tab = await OpenAsync(List);
        tab.SelectedDevice = tab.Devices.Single(d => d.Id == DriverSamples.NetworkId);
        tab.SearchCatalogCommand.Execute(null);
        await tab.Catalog.Reading;

        // Le catalogue d'essai ne connaît pas cet identifiant : tous ont été essayés, du plus précis au plus large.
        Assert.Equal([DriverSamples.NetworkId, @"PCI\VEN_8086&DEV_550A", @"PCI\CC_020000"], _host.Host.UpdateCatalog.Searches.Select(s => s.Query));
        Assert.Equal((true, "Aucun résultat"), (tab.Catalog.IsOpen, tab.Catalog.Message));

        _host.Host.UpdateCatalog.AddUpdate(40, @"Intel - Net - 12.19.2.60 PCI\VEN_8086&DEV_550A", "Drivers (Networking)", "2026-01-04", 900_000, "e1d.cab");
        tab.SearchCatalogCommand.Execute(null);
        await tab.Catalog.Reading;
        var row = Assert.Single(tab.Catalog.Rows);
        tab.Catalog.AddCommand.Execute(row);
        _host.Host.Get<DownloadQueue>().Items[^1].Job!.Complete();

        var source = Assert.Single(Preset.Drivers.Sources);
        Assert.Equal(ImageTargets.All, source.Targets);
        Assert.StartsWith(_folder, source.Path, StringComparison.Ordinal);
        Assert.True(row.IsInPreset);
        Assert.Equal(source.Path, Assert.Single(Page.Sources).Model.Path);

        tab.Catalog.CloseCommand.Execute(null);
        Assert.False(tab.Catalog.IsOpen);
        await tab.Comparison;
        await Page.Inspection;
    });

    [Fact]
    public void PacksOfAModel_AreShownInTheirTab() => UiThread.Run(async () =>
    {
        var tab = await OpenAsync(List);
        tab.SearchPackCommand.Execute(null);
        await Page.Packs.Search.Reading;
        Assert.True(Page.Packs.IsSelected);
        Assert.Contains(Page.Packs.Search.Rows, r => r.Model == "Latitude 5450");
        Assert.DoesNotContain(Page.Packs.Search.Rows, r => r.Model == "OptiPlex 7020");
    });

    [Fact]
    public void FiltersAreWritten() => UiThread.Run(async () =>
    {
        Preset.Drivers.Sources.Add(new DriverSource { Path = @"D:\Pilotes" });
        Preset.Drivers.Packs.Add(new DriverPackReference { Model = "Latitude 5450" });
        await OpenAsync(List);
        Page.Packs.Reload();
        Page.Sources[0].OnlyForHardware = true;
        Page.Packs.Items[0].OnlyForHardware = true;
        Page.SkipDuplicates = true;
        Assert.True(Preset.Drivers.Sources[0].OnlyForHardware && Preset.Drivers.Packs[0].OnlyForHardware && Preset.Drivers.SkipDuplicates);
        Assert.True(_host.Session.IsDirty);
        await Page.Inspection;
        await Page.Hardware.Comparison;
    });

    [Fact]
    public void Contents_TellWhatTheFiltersLeaveOut() => UiThread.Run(async () =>
    {
        foreach (var (path, id, version) in new[]
                 {
                     (@"D:\Pilotes\Net\e1d.inf", DriverSamples.NetworkId, "12.19.2.45"), (@"D:\Pilotes\Autre\hdx.inf", @"PCI\VEN_10EC&DEV_0295", "6.0.1.1"),
                     (@"D:\Pack\Net\e1d.inf", DriverSamples.NetworkId, "12.19.2.60"),
                 })
        {
            _host.Inputs.AddText(path, DriverSamples.Inf(id, "Net", version));
        }

        _host.Inputs.AddBytes(@"D:\Pilotes\Autre\hdx.sys", new byte[3 * 1024 * 1024]);
        Preset.Drivers.Sources.AddRange([new DriverSource { Path = @"D:\Pilotes" }, new DriverSource { Path = @"D:\Pack", Label = "Pack" }]);
        await OpenAsync(List);
        var contents = Page.Contents;
        await contents.AnalyzeCommand.ExecuteAsync(null);
        await contents.Measuring;
        Assert.DoesNotContain(contents.Drivers, d => d.IsSkipped);

        Page.Sources[0].OnlyForHardware = true;
        await contents.Measuring;
        Assert.Equal(("hdx.inf", "Sans usage"), contents.Drivers.Where(d => d.IsSkipped).Select(d => (d.FileName, d.Status)).Single());
        Assert.EndsWith(", 1 ignoré, 2 à vérifier, 3 Mo de moins", contents.Summary, StringComparison.Ordinal);

        Page.SkipDuplicates = true;
        await contents.Measuring;
        var old = contents.Drivers.Single(d => d.Status == "Version dépassée");
        Assert.Equal("12.19.2.45", old.Version);
        Assert.Contains("Gardé : 12.19.2.60 dans « Pack ».", old.ToolTip, StringComparison.Ordinal);
        Assert.False(contents.IsStale);

        // Une autre liste demande une nouvelle analyse.
        Page.Hardware.Files.RemoveCommand.Execute(List);
        Assert.True(contents.IsStale);
        Page.Sources[0].OnlyForHardware = false;
        Page.SkipDuplicates = false;
        Assert.False(contents.IsStale);
        Assert.DoesNotContain(contents.Drivers, d => d.IsSkipped);
        await Page.Inspection;
        await Page.Hardware.Comparison;
    });

    [Fact]
    public void DriversKeptByTheLevel_OrByAFunction_SayWhy() => UiThread.Run(async () =>
    {
        _host.Inventory.Drivers.Add(new("bth.inf") { ClassName = "Bluetooth", Provider = "Microsoft" });
        Preset.Drivers.RemoveInboxDrivers.Add("bth.inf");
        _host.WithMountedImage();
        await Page.OnActivatedAsync();
        Assert.Equal((RowChoice.Removed, "À retirer"), Choice());

        Preset.Components.Level = RemovalLevel.Native;
        Page.Inbox.Reload();
        Assert.Equal((RowChoice.None, "Exclu : natif"), Choice());
        Assert.Equal("1 pilote", Page.Inbox.Summary);

        Preset.Components.Level = RemovalLevel.Unlimited;
        Preset.Components.Protect.Add("bluetooth");
        Page.Inbox.Reload();
        Assert.Equal((RowChoice.Kept, "Conservé pour le Bluetooth"), Choice());
        Assert.Equal(["bth.inf"], Preset.Drivers.RemoveInboxDrivers);
        await Page.Inspection;

        (RowChoice, string?) Choice() => Page.Inbox.List.AllRows.Select(r => (r.Choice, r.ChoiceText)).Single();
    });

    // ----- Packs du disque -----

    [Fact]
    public void PacksOnTheDisk_AreMeasuredAndDeleted() => UiThread.Run(async () =>
    {
        _host.Session.Settings.WorkspaceRoot = _folder;
        var root = DriverPackStore.DefaultRoot(_folder);
        foreach (var (model, year) in new[] { ("Latitude 5450", 2025), ("Latitude 5450", 2026), ("OptiPlex 7010", 2026) })
        {
            var name = $"Dell/{model}/Windows 11 {year}";
            var folder = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            await File.WriteAllTextAsync(Path.Combine(folder, "net.inf"), DriverSamples.Inf(DriverSamples.NetworkId, "Net"));
            await File.WriteAllTextAsync(folder + ".json", Core.Serialization.NtlikeJson.Serialize(new
            {
                pack = new DriverPack { Manufacturer = "Dell", Model = model, Os = DriverPackOs.Parse("11"), Date = new DateOnly(year, 1, 1), Address = $"https://exemple.fr/{model}-{year}.exe" },
                folder = name,
            }));
        }

        Preset.Drivers.Packs.Add(new DriverPackReference { Manufacturer = "Dell", Model = "Latitude 5450" });
        var shelf = Page.Packs.Shelf;
        await shelf.ReadAsync();
        Assert.Equal([("01/01/2026", ""), ("01/01/2025", "Remplacé"), ("01/01/2026", "Inutilisé")], shelf.Rows.Select(r => (r.Revision!, r.State)));
        Assert.StartsWith("Packs sur le disque (3, ", shelf.Header, StringComparison.Ordinal);

        _host.Dialogs.ConfirmAnswer = false;
        await shelf.DeleteOldCommand.ExecuteAsync(null);
        Assert.Equal(3, shelf.Rows.Count);
        _host.Dialogs.ConfirmAnswer = true;
        await shelf.DeleteOldCommand.ExecuteAsync(null);
        Assert.False(shelf.DeleteOldCommand.CanExecute(null));
        await shelf.DeleteUnusedCommand.ExecuteAsync(null);
        shelf.Selected = Assert.Single(shelf.Rows);
        Assert.Equal("Dell Latitude 5450", shelf.Selected.Name);
        await shelf.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(shelf.Rows);
        Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        await Page.Packs.StoreReading;
    });
}
