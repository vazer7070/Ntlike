using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class UpdatesViewModelTests
{
    private const string Checkpoint = @"D:\MAJ\windows11.0-kb5043080-x64_953449672073f8fb99badb4cc6d5d7849b9c83e8.msu";
    private const string Cumulative = @"D:\MAJ\windows11.0-kb5048667-x64_d4ad0ca69de9a02bc356757581e0e0d6960c9f93.msu";
    private const string DotNet = @"D:\MAJ\windows11.0-kb5049622-x64-ndp481.msu";

    private static UpdatesViewModel Open(IntegrateHost host, params UpdatePackage[] packages)
    {
        var preset = new Preset();
        preset.Updates.Packages.AddRange(packages);
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        return Page(host);
    }

    private static UpdatesViewModel Page(IntegrateHost host)
    {
        var page = host.Page<UpdatesViewModel>();
        page.AnalysisDelay = TimeSpan.Zero;
        return page;
    }

    private static List<string> PresetPaths(IntegrateHost host) => host.Session.Preset.Updates.Packages.Select(p => p.Path).ToList();

    [Fact]
    public void LoadsThePresetWithoutMarkingItDirty() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(Cumulative);
        var page = Open(host, new UpdatePackage { Path = Cumulative, Targets = ImageTargets.Install | ImageTargets.WinRE, Enabled = false });

        await page.OnActivatedAsync();

        var item = Assert.Single(page.Packages);
        Assert.Same(item, page.SelectedPackage);
        Assert.Equal("windows11.0-kb5048667-x64.msu", item.Name);
        Assert.Equal(@"D:\MAJ", item.Location);
        Assert.Equal("Mise à jour cumulative", item.KindText);
        Assert.Equal("KB5048667", item.KbText);
        Assert.Equal("x64", item.ArchitectureText);
        Assert.False(item.Enabled);
        Assert.False(item.IsFolder);
        Assert.True(item.Targets.WinRE);
        Assert.True(page.AutoOrder);
        Assert.Contains("1 désactivé", page.Summary, StringComparison.Ordinal);
        Assert.False(host.Session.IsDirty);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void AnEnablementPackageIsNamedAndSortedAfterTheCumulativeUpdate() => UiThread.Run(async () =>
    {
        const string enablement = @"D:\MAJ\windows11.0-kb5099999-x64.msu";
        using var host = new IntegrateHost().WithFiles(Cumulative);
        host.Inputs.AddFile(enablement, 170_000);
        var page = Open(host, new UpdatePackage { Path = enablement }, new UpdatePackage { Path = Cumulative });
        await page.OnActivatedAsync();

        Assert.Equal("Paquet d'activation", page.Packages[0].KindText);
        Assert.Equal("Reconnu à la taille du fichier", page.Packages[0].Detection);
        page.SortRecommendedCommand.Execute(null);

        Assert.Equal([Cumulative, enablement], PresetPaths(host));
    });

    [Fact]
    public void AddFilesWritesThePresetAndSkipsDuplicates() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(Checkpoint, Cumulative);
        var page = Open(host, new UpdatePackage { Path = Checkpoint });

        host.Dialogs.FilesToOpen.Enqueue(Cumulative);
        page.AddFilesCommand.Execute(null);
        await page.Analysis;

        Assert.Equal([Checkpoint, Cumulative], PresetPaths(host));
        Assert.Equal(Cumulative, page.SelectedPackage?.Model.Path);
        Assert.True(host.Session.IsDirty);

        Assert.Equal(0, page.AddPaths(["\"" + Checkpoint.ToUpperInvariant() + "\""]));
        Assert.Equal(2, page.Packages.Count);
        Assert.Equal(Checkpoint, page.SelectedPackage?.Model.Path);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void AddPathsRejectsOtherFilesWithAnExplanation() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost().WithFiles(@"D:\MAJ\lisezmoi.txt", Cumulative);
        var page = Open(host);

        Assert.Equal(1, page.AddPaths([@"D:\MAJ\lisezmoi.txt", Cumulative, "  "]));

        Assert.Equal([Cumulative], PresetPaths(host));
        var message = Assert.Single(host.Dialogs.Messages);
        Assert.Equal("warning", message.Kind);
        Assert.Contains("lisezmoi.txt", message.Message, StringComparison.Ordinal);
        return Task.CompletedTask;
    });

    /// <summary>Le programme de l'application Sécurité Windows s'ajoute comme un paquet, dès le choix du fichier.</summary>
    [Fact]
    public void TheWindowsSecurityInstallerIsAdded() => UiThread.Run(async () =>
    {
        const string setup = @"D:\MAJ\securityhealthsetup_ee65.exe", renamed = @"D:\MAJ\securite.exe";
        using var host = new IntegrateHost().WithFiles(setup);
        var page = Open(host, new UpdatePackage { Path = renamed, Kind = UpdateKind.WindowsSecurity });

        Assert.Equal(1, page.AddPaths([setup]));
        await page.Analysis;

        Assert.Empty(host.Dialogs.Messages);
        Assert.Equal(2, page.Packages.Count);
        Assert.All(page.Packages, p => Assert.Equal((false, "Application Sécurité Windows"), (p.IsFolder, p.KindText)));
        Assert.DoesNotContain(page.Packages.SelectMany(p => p.Issues.Items), i => i.Message.Contains(".msu", StringComparison.Ordinal));
    });

    [Fact]
    public void CancelledDialogsChangeNothing() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.AddFilesCommand.Execute(null);
        page.AddFolderCommand.Execute(null);

        Assert.Empty(page.Packages);
        Assert.False(host.Session.IsDirty);
        Assert.False(page.RemoveCommand.CanExecute(null));
        return Task.CompletedTask;
    });

    [Fact]
    public void AFolderIsOneItemWhoseContentIsListed() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(
            Cumulative, DotNet, @"D:\MAJ\Langues\Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab", @"D:\MAJ\wsusscan.cab", @"D:\MAJ\notes.txt");
        var page = Open(host);

        host.Dialogs.FoldersToOpen.Enqueue(@"D:\MAJ");
        page.AddFolderCommand.Execute(null);
        await page.Analysis;

        var item = Assert.Single(page.Packages);
        Assert.True(item.IsFolder);
        Assert.Equal("Dossier (3 paquets)", item.KindText);
        Assert.Equal(3, item.Files.Count);
        Assert.Contains(item.Files, f => f.Name == "windows11.0-kb5048667-x64.msu" && f.Kind == "Mise à jour cumulative");

        item.Recurse = false;
        await page.Analysis;

        Assert.False(host.Session.Preset.Updates.Packages[0].Recurse);
        Assert.Equal(2, item.Files.Count);
    });

    [Theory]
    [InlineData(@"D:\MAJ\windows11.0-kb5048667-x64.msu", ImageTargets.Install)]
    [InlineData(@"D:\MAJ\SafeOS\windows11.0-kb5048779-x64.cab", ImageTargets.WinRE)]
    [InlineData(@"D:\MAJ\WinPE-WMI.cab", ImageTargets.BootWinPE)]
    [InlineData(@"D:\MAJ\SetupDU\windows11.0-kb5048780-x64.cab", ImageTargets.Install)]
    public void DefaultTargetsFollowTheKind(string path, ImageTargets expected) => UiThread.Run(() =>
    {
        using var host = new IntegrateHost().WithFiles(path);
        var page = Open(host);

        page.AddPaths([path]);

        Assert.Equal(expected, host.Session.Preset.Updates.Packages[0].Targets);
        return Task.CompletedTask;
    });

    [Fact]
    public void RemoveSelectsTheNextItem() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, new UpdatePackage { Path = Checkpoint }, new UpdatePackage { Path = Cumulative }, new UpdatePackage { Path = DotNet });
        page.SelectedPackage = page.Packages[1];

        page.RemoveCommand.Execute(null);
        Assert.Equal([Checkpoint, DotNet], PresetPaths(host));
        Assert.Equal(DotNet, page.SelectedPackage?.Model.Path);

        page.RemoveCommand.Execute(null);
        page.RemoveCommand.Execute(null);
        Assert.Empty(host.Session.Preset.Updates.Packages);
        Assert.Null(page.SelectedPackage);
        Assert.False(page.RemoveCommand.CanExecute(null));
        return Task.CompletedTask;
    });

    [Fact]
    public void ReorderingSwitchesToTheManualOrder() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, new UpdatePackage { Path = Checkpoint }, new UpdatePackage { Path = Cumulative });
        page.SelectedPackage = page.Packages[1];

        Assert.True(page.AutoOrder);
        Assert.True(page.SortRecommendedCommand.CanExecute(null));
        Assert.True(page.MoveUpCommand.CanExecute(null));
        Assert.False(page.MoveDownCommand.CanExecute(null));

        page.MoveUpCommand.Execute(null);
        Assert.False(host.Session.Preset.Updates.AutoOrder);
        Assert.False(page.AutoOrder);
        Assert.Equal([Cumulative, Checkpoint], PresetPaths(host));
        Assert.Equal(Cumulative, page.SelectedPackage?.Model.Path);
        Assert.All(host.Session.Preset.Updates.Packages, p => Assert.Null(p.Order));
        Assert.False(page.MoveUpCommand.CanExecute(null));
        Assert.True(page.MoveDownCommand.CanExecute(null));
        return Task.CompletedTask;
    });

    [Fact]
    public void ForcedOrdersDriveTheManualListAndAreRenumberedByMoves() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, new UpdatePackage { Path = Checkpoint }, new UpdatePackage { Path = Cumulative, Order = 5 }, new UpdatePackage { Path = DotNet, Order = 1 });
        Assert.True(page.HasForcedOrders);

        page.ManualOrder = true;
        Assert.False(page.HasForcedOrders);
        Assert.Equal([DotNet, Cumulative, Checkpoint], page.Packages.Select(p => p.Model.Path));

        page.SelectedPackage = page.Packages[2];
        page.MoveUpCommand.Execute(null);

        Assert.Equal([DotNet, Checkpoint, Cumulative], PresetPaths(host));
        Assert.Equal([10, 20, 30], host.Session.Preset.Updates.Packages.Select(p => p.Order));
        Assert.Equal(["10", "20", "30"], page.Packages.Select(p => p.OrderText));

        page.ClearOrdersCommand.Execute(null);
        Assert.All(host.Session.Preset.Updates.Packages, p => Assert.Null(p.Order));
        Assert.All(page.Packages, p => Assert.Equal(string.Empty, p.OrderText));
        return Task.CompletedTask;
    });

    [Fact]
    public void OrderTextIsValidatedAndSortsTheList() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, new UpdatePackage { Path = Checkpoint }, new UpdatePackage { Path = Cumulative });
        page.ManualOrder = true;
        var item = page.Packages[1];

        item.OrderText = "premier";
        Assert.NotNull(item.OrderError);
        Assert.Null(item.Model.Order);

        item.OrderText = " 1 ";
        Assert.Null(item.OrderError);
        Assert.Equal(1, item.Model.Order);
        Assert.Same(item, page.Packages[0]);

        item.OrderText = string.Empty;
        Assert.Null(item.Model.Order);
        Assert.Null(item.OrderError);
        return Task.CompletedTask;
    });

    [Fact]
    public void SortRecommendedUsesTheKindOrder() => UiThread.Run(() =>
    {
        const string servicingStack = @"D:\MAJ\ssu-26100.2-x64.cab";
        const string language = @"D:\MAJ\Microsoft-Windows-Client-Language-Pack_x64_fr-fr.cab";
        using var host = new IntegrateHost();
        var page = Open(host, new UpdatePackage { Path = DotNet }, new UpdatePackage { Path = Cumulative }, new UpdatePackage { Path = Checkpoint },
            new UpdatePackage { Path = language }, new UpdatePackage { Path = servicingStack });
        page.ManualOrder = true;

        page.SortRecommendedCommand.Execute(null);

        Assert.Equal([servicingStack, language, Checkpoint, Cumulative, DotNet], PresetPaths(host));
        return Task.CompletedTask;
    });

    [Fact]
    public void AutomaticOrderPreviewComesFromThePlanner() => UiThread.Run(async () =>
    {
        const string safeOs = @"D:\MAJ\SafeOS\windows11.0-kb5048779-x64.cab";
        using var host = new IntegrateHost().WithFiles(Checkpoint, Cumulative, DotNet, safeOs).WithEdition();
        var page = Open(host, new UpdatePackage { Path = DotNet }, new UpdatePackage { Path = Checkpoint }, new UpdatePackage { Path = Cumulative },
            new UpdatePackage { Path = safeOs, Targets = ImageTargets.WinRE });
        host.Session.Preset.Features.EnableFeatures.Add("NetFx3");
        host.Session.Preset.Features.AddCapabilities.Add("OpenSSH.Server~~~~0.0.1.0");
        host.Session.Preset.Updates.StartComponentCleanup = true;

        await page.OnActivatedAsync();

        Assert.Equal(2, page.OrderImages.Count);
        var install = page.OrderImages[0];
        Assert.Equal("Installation (Windows 11 Professionnel)", install.Title);
        Assert.Null(install.Notice);
        Assert.Equal(Enumerable.Range(1, install.Steps.Count), install.Steps.Select(s => s.Number));
        var titles = install.Steps.Select(s => s.Title).ToList();
        Assert.Contains("KB5048667", titles[0], StringComparison.Ordinal);
        Assert.Contains("1 point de contrôle", titles[0], StringComparison.Ordinal);
        Assert.DoesNotContain("d4ad0ca6", string.Join('\n', titles.Concat(install.Steps.SelectMany(s => s.Details))), StringComparison.Ordinal);
        var capability = install.Steps.Single(s => s.Details.Contains("OpenSSH.Server~~~~0.0.1.0"));
        var feature = install.Steps.Single(s => s.Title.Contains("NetFx3", StringComparison.Ordinal) && !s.IsUpdate);
        var dotNet = install.Steps.Single(s => s.Title.Contains("KB5049622", StringComparison.Ordinal));
        Assert.False(capability.IsUpdate);
        Assert.True(capability.Number < feature.Number);
        Assert.True(feature.Number < dotNet.Number);
        Assert.Empty(feature.Details);
        Assert.Empty(Assert.Single(install.Steps, s => s.IsUpdate && s.Title.StartsWith("Nettoyage", StringComparison.Ordinal)).Details);

        var recovery = page.OrderImages[1];
        Assert.Contains("WinRE", recovery.Title, StringComparison.Ordinal);
        Assert.Contains("WinRE est désactivé", recovery.Notice, StringComparison.Ordinal);
        Assert.Contains(recovery.Steps, s => s.Title.Contains("KB5048779", StringComparison.Ordinal) || s.Details.Any(d => d.Contains("KB5048779", StringComparison.Ordinal)));

        host.Session.Preset.BootImage.ServiceWinRE = true;
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Null(page.OrderImages[1].Notice);
    });

    [Fact]
    public void ManualOrderPreviewFollowsTheList() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(Checkpoint, Cumulative).WithEdition();
        var page = Open(host, new UpdatePackage { Path = Cumulative }, new UpdatePackage { Path = Checkpoint });

        page.ManualOrder = true;
        await page.Analysis;

        var text = string.Join('\n', page.OrderImages.Single().Steps.SelectMany(s => s.Details.Prepend(s.Title)));
        Assert.True(text.IndexOf("KB5048667", StringComparison.Ordinal) < text.IndexOf("KB5043080", StringComparison.Ordinal), text);
    });

    [Fact]
    public void TargetsKindAndEnabledWriteThePreset() => UiThread.Run(async () =>
    {
        const string ambiguous = @"D:\MAJ\correctif.msu";
        using var host = new IntegrateHost().WithFiles(ambiguous);
        var page = Open(host, new UpdatePackage { Path = ambiguous });
        var item = page.Packages[0];
        var model = host.Session.Preset.Updates.Packages[0];

        item.Targets.BootSetup = true;
        Assert.Equal(ImageTargets.Install | ImageTargets.BootSetup, model.Targets);

        item.Kind = UpdateKind.DotNet;
        await page.Analysis;
        Assert.Equal(UpdateKind.DotNet, model.Kind);
        Assert.Equal("Mise à jour .NET Framework", item.KindText);
        Assert.Null(item.Detection);

        item.Enabled = false;
        Assert.False(model.Enabled);
        Assert.True(host.Session.IsDirty);
        Assert.Equal(14, item.KindChoices.Count);
        Assert.Equal("Automatique", item.KindChoices[0].Label);
    });

    [Fact]
    public void ProblemsAreShownOnTheRightPackage() => UiThread.Run(async () =>
    {
        const string arm = @"D:\MAJ\windows11.0-kb5048667-arm64.msu";
        using var host = new IntegrateHost().WithFiles(arm).WithEdition();
        var page = Open(host, new UpdatePackage { Path = arm }, new UpdatePackage { Path = @"D:\MAJ\absent.msu" }, new UpdatePackage { Path = @"D:\MAJ\autre.msu", Enabled = false });

        await page.OnActivatedAsync();

        Assert.True(page.Packages[0].NeedsAttention);
        Assert.Contains("ARM64", page.Packages[0].AttentionText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(page.Packages[1].Issues.Items, i => i.Severity >= IssueSeverity.Warning);
        Assert.DoesNotContain("kind", page.Packages[1].Issues.Text, StringComparison.Ordinal);
        var missing = Assert.Single(page.Packages[2].Issues.Items);
        Assert.Contains("introuvable", missing.Message.ToLowerInvariant(), StringComparison.Ordinal);
        Assert.Equal(IssueSeverity.Info, missing.Severity);
        Assert.False(page.Packages[2].NeedsAttention);
    });

    [Fact]
    public void PathsWithTokensAreResolvedAndCanBeMadePortable() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(@"D:\Presets\MAJ\windows11.0-kb5048667-x64.msu");
        var page = Open(host, new UpdatePackage { Path = @"{media}\MAJ\absent.msu" });
        await page.OnActivatedAsync();
        Assert.Contains(page.Packages[0].Issues.Items, i => i.Severity == IssueSeverity.Info && i.Message.StartsWith("Support non ouvert", StringComparison.Ordinal));

        page.AddPaths([@"D:\Presets\MAJ\windows11.0-kb5048667-x64.msu"]);
        var item = page.SelectedPackage!;
        Assert.True(item.Path.CanMakePortable);
        Assert.Null(item.Path.Resolved);

        item.Path.MakePortableCommand.Execute(null);
        await page.Analysis;

        Assert.Equal(@"{preset}\MAJ\windows11.0-kb5048667-x64.msu", item.Model.Path);
        Assert.Equal(@"D:\Presets\MAJ\windows11.0-kb5048667-x64.msu", item.Path.Resolved);
        Assert.False(item.Path.CanMakePortable);
        Assert.False(item.NeedsAttention);

        item.Path.Text = "\"D:\\MAJ\\a|b.msu\"";
        Assert.NotNull(item.Path.Error);
        Assert.True(item.NeedsAttention);
        item.Path.Text = string.Empty;
        await page.Analysis;
        Assert.Equal(string.Empty, item.Model.Path);
        Assert.Equal("(sans chemin)", item.Name);
        Assert.Equal(item.Path.Error, item.AttentionText);
        Assert.Equal(IssueSeverity.Error, item.AttentionSeverity);
    });

    [Fact]
    public void ResetBaseChecksTheCleanupItNeeds() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = Open(host);

        host.Dialogs.ConfirmAnswer = false;
        page.ResetBase = true;
        Assert.False(page.ResetBase);
        Assert.False(host.Session.Preset.Updates.ResetBase);
        Assert.False(page.StartComponentCleanup);
        Assert.Single(host.Dialogs.Messages);

        host.Dialogs.ConfirmAnswer = true;
        page.ResetBase = true;
        Assert.True(host.Session.Preset.Updates.ResetBase);
        Assert.True(host.Session.Preset.Updates.StartComponentCleanup);
        Assert.Null(page.CleanupNotice);

        page.StartComponentCleanup = false;
        Assert.False(host.Session.Preset.Updates.ResetBase);
        Assert.False(page.ResetBase);

        host.Dialogs.Messages.Clear();
        host.Session.Settings.ConfirmRiskyRemovals = false;
        page.ResetBase = true;
        Assert.True(host.Session.Preset.Updates.ResetBase);
        Assert.Empty(host.Dialogs.Messages);
        return Task.CompletedTask;
    });

    [Fact]
    public void ResetBaseWithoutCleanupIsReported() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        host.Session.LoadPreset(new Preset { Updates = new UpdateOptions { ResetBase = true } }, null);

        Assert.True(page.ResetBase);
        Assert.False(page.StartComponentCleanup);
        Assert.NotNull(page.CleanupNotice);
        Assert.False(host.Session.IsDirty);

        page.StartComponentCleanup = true;
        Assert.True(page.ResetBase);
        Assert.Null(page.CleanupNotice);
        Assert.Empty(host.Dialogs.Messages);
        return Task.CompletedTask;
    });

    [Fact]
    public void AnyPathCanBeTyped() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.NewPackage.Text = "D:\\Pas encore là\\a.msu\r\n{preset}\\MAJ";
        page.NewPackage.AddCommand.Execute(null);

        Assert.Equal([@"D:\Pas encore là\a.msu", @"{preset}\MAJ"], PresetPaths(host));
        Assert.True(host.Session.IsDirty);
        Assert.Empty(host.Dialogs.Messages);
        await page.Analysis;
    });

    [Fact]
    public void AReplacedPresetIsReloaded() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(Cumulative, DotNet);
        var page = Open(host, new UpdatePackage { Path = Cumulative });
        await page.OnActivatedAsync();
        var old = host.Session.Preset;

        var preset = new Preset { Updates = new UpdateOptions { AutoOrder = false, StartComponentCleanup = true, Packages = { new UpdatePackage { Path = DotNet } } } };
        host.Session.LoadPreset(preset, null);
        await page.Analysis;

        Assert.Equal(DotNet, Assert.Single(page.Packages).Model.Path);
        Assert.True(page.ManualOrder);
        Assert.True(page.StartComponentCleanup);
        Assert.Contains(page.OrderImages.Single().Steps, s => s.Title.Contains(".NET", StringComparison.Ordinal));

        page.Packages[0].Enabled = false;
        Assert.False(preset.Updates.Packages[0].Enabled);
        Assert.True(old.Updates.Packages[0].Enabled);
        Assert.False(old.Updates.StartComponentCleanup);
    });

    [Fact]
    public void AnUnreadableFolderIsReportedWithoutBreakingThePage() => UiThread.Run(async () =>
    {
        var inputs = new FaultyPlanInputs();
        using var host = new IntegrateHost(inputs);
        var page = Open(host, new UpdatePackage { Path = @"\\serveur\maj" });
        inputs.OnAccess = () => throw new IOException("Le chemin réseau n'a pas été trouvé.");

        await page.OnActivatedAsync();

        Assert.Contains("chemin réseau", page.StatusMessage, StringComparison.Ordinal);
        Assert.False(page.IsBusy);
        Assert.Empty(page.OrderImages);
        Assert.Contains(host.Host.Main.Log.Entries, e => e.Level == LogLevel.Warning);

        inputs.OnAccess = null;
        await page.RefreshCommand.ExecuteAsync(null);
        Assert.Null(page.StatusMessage);
    });

    [Fact]
    public void LeavingThePageCancelsTheAnalysis() => UiThread.Run(async () =>
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var inputs = new FaultyPlanInputs
        {
            OnAccess = () =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(10));
            },
        };
        using var host = new IntegrateHost(inputs);
        var page = Open(host, new UpdatePackage { Path = @"\\serveur\maj" });

        var analysis = page.OnActivatedAsync();
        await Task.Run(() => started.Wait(TimeSpan.FromSeconds(10)));
        Assert.True(page.IsBusy);

        page.OnDeactivated();
        Assert.False(page.IsBusy);
        release.Set();
        await analysis;

        Assert.Empty(page.OrderImages);
        Assert.Null(page.StatusMessage);
        Assert.False(page.IsBusy);
    });

    [Fact]
    public void BootImageLinkUsesANamedRequest() => UiThread.Run(() =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        var requests = new List<string>();
        var recipient = new object();
        host.Host.Messenger.Register<NavigateToPageNamedRequest>(recipient, (_, m) => requests.Add(m.PageTypeName));

        page.GoToBootImageCommand.Execute(null);

        Assert.Equal(["BootImageViewModel"], requests);
        return Task.CompletedTask;
    });
}
