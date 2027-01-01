using System.Security.Cryptography;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Imaging;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.PostSetup;

public class SoftwareViewModelTests
{
    [Fact]
    public void ItemsFollowPhaseThenOrderThenPosition() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "D", PackageId = "d", Kind = SoftwareKind.Winget, Phase = PostSetupPhase.FirstLogon },
            new SoftwareItem { Name = "B", PackageId = "b", Kind = SoftwareKind.Winget, Order = 5 },
            new SoftwareItem { Name = "A", PackageId = "a", Kind = SoftwareKind.Winget, Order = 1 },
            new SoftwareItem { Name = "C", PackageId = "c", Kind = SoftwareKind.Winget, Order = 5 }));

        var page = await host.OpenAsync<SoftwareViewModel>();

        Assert.Equal(["A", "B", "C", "D"], Names(page));
        Assert.Equal([true, false, false, true], page.List.Items.Select(i => i.IsFirstOfStage));
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void MovingRewritesThePresetAndCrossesPhases() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "B", Order = 5 },
            new SoftwareItem { Name = "A", Order = 1 },
            new SoftwareItem { Name = "C", Phase = PostSetupPhase.FirstLogon }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        Assert.False(page.List.MoveUpCommand.CanExecute(null));

        page.List.MoveDownCommand.Execute(null);

        Assert.Equal(["B", "A", "C"], host.Preset.PostSetup.Software.Select(s => s.Name));
        Assert.All(host.Preset.PostSetup.Software, s => Assert.Equal(0, s.Order));
        Assert.True(host.Session.IsDirty);

        // Dernier de sa phase : il passe en tête de la suivante, puis après son voisin.
        page.List.MoveDownCommand.Execute(null);
        Assert.Equal(["B", "A", "C"], Names(page));
        Assert.Equal(PostSetupPhase.FirstLogon, Model(page.List.Selected).Phase);
        page.List.MoveDownCommand.Execute(null);
        Assert.Equal(["B", "C", "A"], Names(page));
        Assert.False(page.List.MoveDownCommand.CanExecute(null));

        page.List.MoveTo(page.List.Items[2], page.List.Items[0]);
        Assert.Equal(["A", "B", "C"], Names(page));
        Assert.Equal(PostSetupPhase.SetupComplete, Model(page.List.Items[0]).Phase);
    });

    [Fact]
    public void ChangingThePhaseMovesTheItem() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "A" },
            new SoftwareItem { Name = "B" },
            new SoftwareItem { Name = "C", Phase = PostSetupPhase.FirstLogon }));
        var page = await host.OpenAsync<SoftwareViewModel>();

        ((SoftwareItemViewModel)page.List.Items[0]).Phase = PostSetupPhase.FirstLogon;

        Assert.Equal(["B", "C", "A"], Names(page));
        Assert.Equal(["B", "C", "A"], host.Preset.PostSetup.Software.Select(s => s.Name));
        Assert.Equal([true, true, false], page.List.Items.Select(i => i.IsFirstOfStage));
    });

    [Fact]
    public void EveryPropertyIsWritten() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem()));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var item = (SoftwareItemViewModel)page.List.Items[0];
        var model = host.Preset.PostSetup.Software[0];

        Edit(host, () => item.NameField.Text = "Outil");
        Edit(host, () => item.Kind = SoftwareKind.Msi);
        Edit(host, () => item.Source.Text = "\"D:\\outil.msi\"");
        Edit(host, () => item.CopyWholeFolder = true);
        Edit(host, () => item.Arguments.Text = "ALLUSERS=1");
        Edit(host, () => item.PackageId.Text = "Contoso.Outil");
        Edit(host, () => item.Version.Text = "1.2");
        Edit(host, () => item.SuccessExitCodes.Text = "0; 3010, 0x80070642 -1");
        Edit(host, () => item.Timeout.Text = "45");
        Edit(host, () => item.ContinueOnError = false);
        Edit(host, () => item.Enabled = false);
        Edit(host, () => item.Sha256.Text = "AB");
        Edit(host, () => item.CatalogId.Text = "outil");
        Edit(host, () => item.Phase = PostSetupPhase.EveryUserFirstLogon);

        Assert.Equivalent(
            new SoftwareItem
            {
                Name = "Outil",
                Kind = SoftwareKind.Msi,
                Source = @"D:\outil.msi",
                CopyWholeFolder = true,
                Arguments = "ALLUSERS=1",
                PackageId = "Contoso.Outil",
                Version = "1.2",
                SuccessExitCodes = [0, 3010, unchecked((int)0x80070642), -1],
                TimeoutMinutes = 45,
                ContinueOnError = false,
                Enabled = false,
                Sha256 = "AB",
                CatalogId = "outil",
                Phase = PostSetupPhase.EveryUserFirstLogon,
            },
            model,
            strict: true);
        Assert.Equal("Outil", item.DisplayName);
        Assert.Equal("MSI, outil.msi", item.Summary);
    });

    [Fact]
    public void UnreadableNumberIsNotWritten() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", TimeoutMinutes = 12 }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var item = (SoftwareItemViewModel)page.List.Items[0];

        item.Timeout.Text = "douze";
        item.SuccessExitCodes.Text = "0, x";
        await page.Check;

        Assert.Equal(12, host.Preset.PostSetup.Software[0].TimeoutMinutes);
        Assert.Equal([0, 3010, 1641], host.Preset.PostSetup.Software[0].SuccessExitCodes);
        Assert.Equal("Nombre entier attendu.", item.Timeout.Issue?.Message);
        Assert.Equal("Code illisible : x", item.SuccessExitCodes.Issue?.Message);
        Assert.Equal(IssueSeverity.Error, item.Attention?.Severity);

        item.Timeout.Text = "13";
        Assert.Null(item.Timeout.Issue);
    });

    [Fact]
    public void PresetReplacedReloadsThePage() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A" }));
        var page = await host.OpenAsync<SoftwareViewModel>();

        host.Session.LoadPreset(CreatePreset(new SoftwareItem { Name = "Z" }), null);

        Assert.Equal(["Z"], Names(page));
        ((SoftwareItemViewModel)page.List.Selected!).NameField.Text = "Y";
        Assert.Equal("Y", host.Preset.PostSetup.Software[0].Name);

        host.Session.LoadPreset(new Preset(), null);
        Assert.Empty(page.List.Items);
        Assert.Null(page.List.Selected);
        Assert.False(page.List.RemoveCommand.CanExecute(null));
    });

    [Fact]
    public void DuplicateAndRemove() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", Arguments = "/S" }, new SoftwareItem { Name = "B" }));
        var page = await host.OpenAsync<SoftwareViewModel>();

        page.List.DuplicateCommand.Execute(null);
        Assert.Equal(["A", "A (copie)", "B"], host.Preset.PostSetup.Software.Select(s => s.Name));
        ((SoftwareItemViewModel)page.List.Selected!).Arguments.Text = "/Q";
        Assert.Equal("/S", host.Preset.PostSetup.Software[0].Arguments);

        page.List.RemoveCommand.Execute(null);
        Assert.Equal(["A", "B"], host.Preset.PostSetup.Software.Select(s => s.Name));
        Assert.Equal("B", page.List.Selected?.Name);
    });

    [Fact]
    public void FilesAreAddedWithTheirSilentArguments() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Inputs.AddBytes(@"D:\Presets\Logiciels\erp.exe", [.. "MZ"u8, .. "Inno Setup"u8]);
        host.Inputs.AddBytes(@"E:\a.ps1", [0]);
        var page = await host.OpenAsync<SoftwareViewModel>();

        await page.AddFilesAsync([@"D:\Presets\Logiciels\erp.exe", "\"E:\\a.ps1\""]);

        var software = host.Preset.PostSetup.Software;
        Assert.Equal([@"{preset}\Logiciels\erp.exe", @"E:\a.ps1"], software.Select(s => s.Source));
        Assert.Equal([SoftwareKind.Exe, SoftwareKind.PowerShell], software.Select(s => s.Kind));
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", software[0].Arguments);
        Assert.Equal("Inno Setup", ((SoftwareItemViewModel)page.List.Items[0]).InstallerText);
        Assert.True(host.Session.IsDirty);
    });

    [Fact]
    public void RegFileIsANativeItem() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Inputs.AddText(@"D:\Presets\regle.reg", "Windows Registry Editor Version 5.00\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Contoso]\r\n");
        var page = await host.OpenAsync<SoftwareViewModel>();

        await page.AddFilesAsync([@"D:\Presets\regle.reg"]);

        var model = Assert.Single(host.Preset.PostSetup.Software);
        Assert.Equal((SoftwareKind.Registry, "regle", @"{preset}\regle.reg"), (model.Kind, model.Name, model.Source));
        Assert.Empty(host.Preset.PostSetup.Scripts);
        var item = (SoftwareItemViewModel)page.List.Selected!;
        Assert.True(item.IsRegistry);
        Assert.False(item.Arguments.IsVisible);
        Edit(host, () => item.Execution.RegistryView = RegistryBitness.Bits32);
        Assert.Equal(RegistryBitness.Bits32, model.RegistryView);
        await page.Check;
        Assert.Null(item.Attention);
    });

    /// <summary>Un paquet pour un seul utilisateur ne s'installe pas avant qu'une session soit ouverte.</summary>
    [Fact]
    public void PerUserPackageWaitsForEachUser() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Inputs.AddBytes(
            @"D:\Presets\notes.msi",
            File.ReadAllBytes(Path.Combine(Infrastructure.RepositoryPaths.Root, "tests", "Ntlike.Core.Tests", "TestData", "Software", "utilisateur.msi")));
        var page = await host.OpenAsync<SoftwareViewModel>();

        await page.AddFilesAsync([@"D:\Presets\notes.msi"]);

        var software = Assert.Single(host.Preset.PostSetup.Software);
        Assert.Equal((PostSetupPhase.EveryUserFirstLogon, "MSIINSTALLPERUSER=1"), (software.Phase, software.Arguments));
        await page.Check;
        Assert.Null(Assert.Single(page.List.Items).Attention);
    });

    [Fact]
    public void FolderIsAdded() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        host.Inputs.AddBytes(@"D:\Presets\Logiciels\erp.exe", [.. "MZ"u8, .. "Inno Setup"u8]);
        host.Inputs.AddBytes(@"D:\Presets\Logiciels\Cad\setup.exe", [.. "MZ"u8]);
        host.Inputs.AddBytes(@"D:\Presets\Logiciels\Cad\cad.msi", [0]);
        host.Inputs.AddBytes(@"D:\Vide\notes.txt", [0]);
        var page = await host.OpenAsync<SoftwareViewModel>();
        host.Dialogs.FoldersToOpen.Enqueue(@"D:\Presets\Logiciels");

        await page.BrowseFolderCommand.ExecuteAsync(null);

        var software = host.Preset.PostSetup.Software;
        Assert.Equal([@"{preset}\Logiciels\Cad\setup.exe", @"{preset}\Logiciels\erp.exe"], software.Select(s => s.Source));
        Assert.Equal([true, false], software.Select(s => s.CopyWholeFolder));
        Assert.Equal("/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", software[1].Arguments);
        Assert.False(page.IsScanning);
        Assert.True(page.BrowseFolderCommand.CanExecute(null));

        // Un dossier déposé sur la page suit le même chemin.
        await page.AddFilesAsync([@"D:\Vide"]);
        Assert.Equal(2, software.Count);
        Assert.Equal("info", Assert.Single(host.Dialogs.Messages).Kind);

        await page.BrowseFolderCommand.ExecuteAsync(null);
        Assert.Equal(2, software.Count);
    });

    [Fact]
    public void SnapinChoiceIsShownWithFogOnly() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", PackageId = "a", Kind = SoftwareKind.Winget }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        Assert.False(((SoftwareItemViewModel)page.List.Items[0]).ShowSnapin);

        // Déjà choisi dans le preset : il reste visible.
        host.Preset.PostSetup.Software[0].Snapin = SoftwareSnapin.Never;
        Assert.True(((SoftwareItemViewModel)page.List.Items[0]).ShowSnapin);

        host.Preset.PostSetup.Software[0].Snapin = SoftwareSnapin.WithImage;
        host.Preset.Deployment.Fog.Enabled = true;
        await page.OnActivatedAsync();
        Assert.True(((SoftwareItemViewModel)page.List.Items[0]).ShowSnapin);
    });

    [Fact]
    public void ExecutionOptionsAndConditionsAreWritten() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", Source = "https://exemple.fr/a.exe" }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var item = (SoftwareItemViewModel)page.List.Items[0];
        var model = host.Preset.PostSetup.Software[0];
        var conditions = item.Execution.Conditions;

        Assert.True(item.ShowEmbed);
        Edit(host, () => item.Embed = true);
        Edit(host, () => item.Snapin = SoftwareSnapin.Only);
        Edit(host, () => item.Execution.WorkingDirectory.Text = @"%ProgramFiles%\A");
        Edit(host, () => item.Execution.RestartAfter = RestartBehavior.Always);
        Edit(host, () => conditions.Architectures.Single(a => a.Label == "ARM64").IsChecked = true);
        Edit(host, () => conditions.ComputerKinds.Single(a => a.Label == "Portable").IsChecked = true);
        Edit(host, () => conditions.Manufacturers.Text = "Dell* ; HP;dell*");
        Edit(host, () => conditions.Models.Text = "Latitude 5*");
        Edit(host, () => conditions.ComputerNames.Text = "PC-?");
        Edit(host, () => conditions.Editions.Text = "Enterprise*");
        Edit(host, () => conditions.MinimumBuild.Text = "22000");
        Edit(host, () => conditions.MaximumBuild.Text = "26200");

        Assert.True(model.Embed);
        Assert.Equal(SoftwareSnapin.Only, model.Snapin);
        Assert.Equal((@"%ProgramFiles%\A", RestartBehavior.Always), (model.WorkingDirectory, model.RestartAfter));
        Assert.Equivalent(
            new DeploymentConditions
            {
                Architectures = [ImageArchitecture.Arm64],
                ComputerKinds = [ComputerKind.Laptop],
                Manufacturers = ["Dell*", "HP"],
                Models = ["Latitude 5*"],
                ComputerNames = ["PC-?"],
                Editions = ["Enterprise*"],
                MinimumBuild = 22000,
                MaximumBuild = 26200,
            },
            model.Conditions,
            strict: true);
        Assert.Equal("Conditions (7)", conditions.Header);

        conditions.MinimumBuild.Text = "onze";
        Assert.Equal(22000, model.Conditions!.MinimumBuild);
        Assert.NotNull(conditions.MinimumBuild.Issue);

        foreach (var field in new[] { conditions.Manufacturers, conditions.Models, conditions.ComputerNames, conditions.Editions, conditions.MinimumBuild, conditions.MaximumBuild })
        {
            field.Text = string.Empty;
        }

        conditions.Architectures.Single(a => a.Label == "ARM64").IsChecked = false;
        conditions.ComputerKinds.Single(a => a.Label == "Portable").IsChecked = false;
        Assert.Null(model.Conditions);
        Assert.Equal("Conditions", conditions.Header);
    });

    [Fact]
    public void DetectionIsWrittenAndProposedFromTheMsi() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", Kind = SoftwareKind.Msi, Source = @"D:\a.msi" }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var item = (SoftwareItemViewModel)page.List.Items[0];
        var model = host.Preset.PostSetup.Software[0];
        const string Code = "{11111111-2222-3333-4444-555555555555}";
        Assert.False(item.DetectProductCommand.CanExecute(null));

        item.Installer = new(SoftwareKind.Msi, "A", ProductCode: Code, Version: "3.1");
        Assert.Null(model.Detection);
        Assert.True(item.DetectProductCommand.CanExecute(null));
        Edit(host, () => item.DetectProductCommand.Execute(null));
        Assert.Equal((DetectionKind.Msi, Code), (model.Detection!.Kind, model.Detection.ProductCode));
        Assert.Equal(Code, item.Detection.ProductCode.Text);
        Assert.False(item.CanDetectProduct);
        Assert.Equal("3.1", item.Detection.MinimumVersion.Suggestion);
        Edit(host, () => item.Detection.MinimumVersion.UseSuggestionCommand.Execute(null));
        Assert.Equal("Détection (Produit MSI)", item.Detection.Header);

        Edit(host, () => item.Detection.Kind = DetectionKind.Registry);
        Edit(host, () => item.Detection.RegistryKey.Text = @"HKLM\SOFTWARE\A");
        Edit(host, () => item.Detection.ValueName.Text = "(par défaut)");
        Assert.Equal(string.Empty, model.Detection.ValueName);
        Edit(host, () => item.Detection.ValueName.Text = "Version");
        Edit(host, () => item.Detection.ValueData.Text = "x");
        Edit(host, () => item.Detection.RegistryView = RegistryBitness.Bits32);
        Edit(host, () => item.Detection.Kind = DetectionKind.File);
        Assert.True(item.Detection.Path.IsVisible);
        Assert.False(item.Detection.RegistryKey.IsVisible);
        Edit(host, () => item.Detection.Path.Text = @"C:\a.exe");
        Edit(host, () => item.Detection.Kind = DetectionKind.Script);
        Edit(host, () => item.Detection.Script.Text = "$true\r\n");

        Assert.Equivalent(
            new SoftwareDetection
            {
                Kind = DetectionKind.Script, ProductCode = Code, MinimumVersion = "3.1", RegistryKey = @"HKLM\SOFTWARE\A", ValueName = "Version", ValueData = "x",
                RegistryView = RegistryBitness.Bits32, Path = @"C:\a.exe", Script = "$true\r\n",
            },
            model.Detection,
            strict: true);

        Edit(host, () => item.Detection.Kind = null);
        Assert.Null(model.Detection);
        item.Detection.Kind = DetectionKind.File;
        Assert.Equal(@"C:\a.exe", model.Detection?.Path);
    });

    [Fact]
    public void SeveralItemsAreEditedTogether() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "A", TimeoutMinutes = 10 },
            new SoftwareItem { Name = "B", Enabled = false },
            new SoftwareItem { Name = "C", Phase = PostSetupPhase.FirstLogon },
            new SoftwareItem { Name = "D" }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var list = page.List;
        Assert.Same(list.Selected, list.Detail);

        list.Select([list.Items[0], list.Items[1], list.Items[3]]);
        var batch = Assert.IsType<BatchEditViewModel>(list.Detail);
        Assert.Equal("3 éléments", batch.Title);
        Assert.Equal(-1, batch.StageIndex);
        Assert.Null(batch.Enabled);
        var timeout = Assert.IsType<TextFieldViewModel>(batch.Timeout);
        Assert.Equal(string.Empty, timeout.Text);

        timeout.Text = "x";
        Assert.NotNull(timeout.Issue);
        Edit(host, () => timeout.Text = "90");
        Edit(host, () => batch.Enabled = true);
        Edit(host, () => batch.ContinueOnError = false);
        Edit(host, () => batch.StageIndex = 1);

        var software = host.Preset.PostSetup.Software;
        Assert.Equal(["D", "C", "A", "B"], software.Select(s => s.Name));
        Assert.All(software.Skip(1), s => Assert.Equal(PostSetupPhase.FirstLogon, s.Phase));
        Assert.Equal([30, 90, 90, 90], software.Select(s => s.TimeoutMinutes).Order());
        Assert.Single(software, s => s.ContinueOnError);
        Assert.All(software, s => Assert.True(s.Enabled));
        Assert.Same(batch, list.Detail);
        Assert.Equal(1, batch.StageIndex);

        list.Select([list.Items[2], list.Items[3]]);
        list.MoveUpCommand.Execute(null);
        Assert.Equal(["D", "A", "B", "C"], Names(page));
        list.MoveUpCommand.Execute(null);
        Assert.Equal(3, software.Count(s => s.Phase == PostSetupPhase.SetupComplete));
        list.MoveUpCommand.Execute(null);
        Assert.False(list.MoveUpCommand.CanExecute(null));
        Assert.Equal(["A", "B", "D", "C"], Names(page));
        list.DuplicateCommand.Execute(null);
        Assert.Equal(["A", "A (copie)", "B", "B (copie)", "D", "C"], Names(page));

        list.Select([list.Items[1], list.Items[3], list.Items[5]]);
        list.RemoveCommand.Execute(null);
        Assert.Equal(["A", "B", "D"], software.Select(s => s.Name));
        Assert.Equal("D", list.Selected?.Name);
        Assert.Same(list.Selected, list.Detail);
    });

    [Fact]
    public void SearchHidesItemsAndProtectsThem() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "Firefox", Kind = SoftwareKind.Winget, PackageId = "Mozilla.Firefox" },
            new SoftwareItem { Name = "VLC" },
            new SoftwareItem { Name = "Thunderbird", Kind = SoftwareKind.Winget, PackageId = "Mozilla.Thunderbird", Phase = PostSetupPhase.FirstLogon }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var list = page.List;
        host.Session.IsDirty = false;

        list.Search = "mozilla WINGET";
        Assert.Equal([true, false, true], list.Items.Select(i => i.IsMatch));
        Assert.Equal([true, false, true], list.Items.Select(i => i.IsFirstOfStage));
        Assert.False(host.Session.IsDirty);

        // Tout sélectionner ne prend que ce qui est affiché.
        list.Select(list.Items);
        Assert.Equal(["Firefox", "Thunderbird"], list.Selection.Select(i => i.Name));
        list.RemoveCommand.Execute(null);
        Assert.Equal(["VLC"], host.Preset.PostSetup.Software.Select(s => s.Name));
        Assert.Equal("Aucun résultat", list.Message);

        page.Origin = SoftwareOrigin.Winget;
        page.NewText = "Git.Git";
        page.AddTextCommand.Execute(null);
        Assert.Equal(string.Empty, list.Search);
        Assert.Null(list.Message);
        Assert.All(list.Items, i => Assert.True(i.IsMatch));
    });

    [Fact]
    public void ExistingInstallerProposesItsArguments() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "ERP", Source = @"D:\erp.exe" }));
        host.Inputs.AddBytes(@"D:\erp.exe", [.. "MZ"u8, .. "Nullsoft"u8]);
        var page = await host.OpenAsync<SoftwareViewModel>();
        await page.Analysis;
        var item = (SoftwareItemViewModel)page.List.Items[0];

        Assert.Null(host.Preset.PostSetup.Software[0].Arguments);
        Assert.False(host.Session.IsDirty);
        Assert.Equal("/S", item.Arguments.Suggestion);

        item.Arguments.UseSuggestionCommand.Execute(null);

        Assert.Equal("/S", host.Preset.PostSetup.Software[0].Arguments);
        Assert.Null(item.Arguments.Suggestion);
    });

    [Theory]
    [InlineData(SoftwareOrigin.Winget, "Mozilla.Firefox ; 7zip.7zip", SoftwareKind.Winget, "Firefox|7zip")]
    [InlineData(SoftwareOrigin.Chocolatey, "vlc", SoftwareKind.Chocolatey, "vlc")]
    [InlineData(SoftwareOrigin.Address, "https://exemple.fr/outil.msi", SoftwareKind.Msi, "outil")]
    [InlineData(SoftwareOrigin.Command, "net user ; whoami", SoftwareKind.Command, "net")]
    public void TextIsAdded(SoftwareOrigin origin, string text, SoftwareKind kind, string names) => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<SoftwareViewModel>();
        page.Origin = origin;
        Assert.False(page.AddTextCommand.CanExecute(null));
        page.NewText = text;

        page.AddTextCommand.Execute(null);

        Assert.Equal(names.Split('|'), host.Preset.PostSetup.Software.Select(s => s.Name));
        Assert.All(host.Preset.PostSetup.Software, s => Assert.Equal(kind, s.Kind));
        Assert.Equal(string.Empty, page.NewText);
    });

    [Fact]
    public void CatalogAddsSeveralEntriesRequirementsFirst() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<SoftwareViewModel>();
        page.Catalog.Search = "KEEPASSXC";
        var keePass = Assert.Single(page.Catalog.Items);
        Assert.False(page.Catalog.AddCommand.CanExecute(null));

        keePass.Method = SoftwareInstallMethod.Installer;
        keePass.IsChecked = true;
        Assert.Equal("Ajouter (2)", page.Catalog.AddText);
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\KeePassXC.msi");
        page.Catalog.AddCommand.Execute(null);

        Assert.Equal(["vcredist-2015-x64", "keepassxc"], host.Preset.PostSetup.Software.Select(s => s.CatalogId));
        Assert.Equal(@"{preset}\KeePassXC.msi", host.Preset.PostSetup.Software[1].Source);
        Assert.True(keePass.IsAdded);
        Assert.False(page.Catalog.AddCommand.CanExecute(null));

        page.Catalog.OpenHomepageCommand.Execute(keePass);
        Assert.StartsWith("https://", Assert.Single(host.Shell.Urls));
        page.Catalog.Search = "introuvable";
        Assert.Empty(page.Catalog.Items);
    });

    [Fact]
    public void CatalogEntryWithoutChosenInstallerStaysChecked() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost();
        var page = await host.OpenAsync<SoftwareViewModel>();
        var entry = page.Catalog.Items.First(i => i.Entry.Id == "7-zip");
        entry.Method = SoftwareInstallMethod.Installer;
        entry.IsChecked = true;

        page.Catalog.AddCommand.Execute(null);

        Assert.Empty(host.Preset.PostSetup.Software);
        Assert.True(entry.IsChecked);
    });

    [Fact]
    public void EngineIssuesAreShownOnTheirField() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(
            new SoftwareItem { Name = "Absent", Source = @"D:\absent.msi" },
            null!,
            new SoftwareItem { Name = "Sans identifiant", Kind = SoftwareKind.Winget },
            new SoftwareItem { Name = "Http", Kind = SoftwareKind.Msi, Source = "http://exemple.fr/a.msi" }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        var items = page.List.Items.Cast<SoftwareItemViewModel>().ToList();

        Assert.Equal(3, items.Count);
        Assert.Equal(@"Fichier source introuvable : D:\absent.msi.", items[0].Source.Issue?.Message);
        Assert.Contains("NTL-", items[0].Source.Issue?.Detail);
        Assert.Equal("Identifiant du paquet à indiquer.", items[1].PackageId.Issue?.Message);
        Assert.Equal("Adresse http sans empreinte, le fichier peut être modifié en chemin.", items[2].Source.Issue?.Message);

        host.Inputs.AddBytes(@"D:\present.msi", [0]);
        items[0].Kind = SoftwareKind.Msi;
        items[0].Source.Text = @"D:\present.msi";
        await page.Check;
        Assert.Null(items[0].Attention);
    });

    [Fact]
    public void HashIsComputedAndFailureIsShown() => UiThread.Run(async () =>
    {
        byte[] content = [1, 2, 3];
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A", Source = @"D:\a.msix", Kind = SoftwareKind.Msix }));
        host.Inputs.AddBytes(@"D:\a.msix", content);
        var page = await host.OpenAsync<SoftwareViewModel>();
        var item = (SoftwareItemViewModel)page.List.Items[0];
        var command = (CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)item.Sha256.ActionCommand!;

        await command.ExecuteAsync(null);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(content)), host.Preset.PostSetup.Software[0].Sha256);
        Assert.False(page.IsHashing);

        host.ReadFailure = new IOException("Disque retiré.");
        await command.ExecuteAsync(null);
        Assert.Equal("error", Assert.Single(host.Dialogs.Messages).Kind);

        item.Source.Text = "https://exemple.fr/a.msix";
        Assert.False(command.CanExecute(null));
    });

    [Fact]
    public void ChosenSourceSetsTheKind() => UiThread.Run(async () =>
    {
        using var host = new PostSetupHost(CreatePreset(new SoftwareItem { Name = "A" }));
        var page = await host.OpenAsync<SoftwareViewModel>();
        host.Dialogs.FilesToOpen.Enqueue(@"D:\Presets\a.msi");

        ((SoftwareItemViewModel)page.List.Items[0]).Source.ActionCommand!.Execute(null);

        Assert.Equal(SoftwareKind.Msi, host.Preset.PostSetup.Software[0].Kind);
        Assert.Equal(@"{preset}\a.msi", host.Preset.PostSetup.Software[0].Source);
    });

    private static Preset CreatePreset(params SoftwareItem[] items)
    {
        var preset = new Preset();
        preset.PostSetup.Software.AddRange(items);
        return preset;
    }

    private static string[] Names(SoftwareViewModel page) => page.List.Items.Select(i => i.Name).ToArray();

    private static SoftwareItem Model(StagedItemViewModel? item) => (SoftwareItem)item!.Model;

    private static void Edit(PostSetupHost host, Action edit)
    {
        host.Session.IsDirty = false;
        edit();
        Assert.True(host.Session.IsDirty);
    }
}
