using CommunityToolkit.Mvvm.Messaging;
using Ntlike.App.Messages;
using Ntlike.App.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Catalog;
using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Integrate;

public class FeaturesViewModelTests
{
    private const string Sxs = IntegrateHost.MediaRoot + @"\sources\sxs";
    private const string NetFx3Cab = Sxs + @"\Microsoft-Windows-NetFx3-OnDemand-Package~31bf3856ad364e35~amd64~~.cab";

    private static FeaturesViewModel Page(IntegrateHost host)
    {
        var page = host.Page<FeaturesViewModel>();
        page.CheckDelay = TimeSpan.Zero;
        return page;
    }

    private static FeaturesViewModel Open(IntegrateHost host, Action<Preset>? configure = null)
    {
        var preset = new Preset();
        configure?.Invoke(preset);
        host.Session.LoadPreset(preset, IntegrateHost.PresetPath);
        return Page(host);
    }

    private static ContentRow Item(FeaturesViewModel page, string name) =>
        page.List.Find(name) ?? throw new InvalidOperationException($"{name} n'est pas dans la liste.");

    private static void AddImageFeatures(IntegrateHost host) => host.Dism.Features.AddRange(
    [
        new() { Name = "NetFx3", State = FeatureState.DisabledWithPayloadRemoved },
        new() { Name = "SMB1Protocol", State = FeatureState.Enabled },
        new() { Name = "SMB1Protocol-Client", State = FeatureState.Enabled },
        new() { Name = "TelnetClient", State = FeatureState.Disabled },
        new() { Name = "Printing-XPSServices-Features", State = FeatureState.Enabled },
        new() { Name = "Printing-PrintToPDFServices-Features", State = FeatureState.Enabled },
        new() { Name = "Contoso-Etrange", State = FeatureState.Unknown, RawState = "Staged" },
    ]);

    [Fact]
    public void ActivatingSysmonOffersToStartIt() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        await page.OnActivatedAsync();
        Assert.False(page.ShowsSysmon);

        Item(page, "Sysmon").IsAdded = true;
        Assert.True(page.ShowsSysmon);
        Assert.True(page.ShowsOptions);

        page.StartSysmon = true;
        page.SysmonConfiguration.Text = @"D:\regles.xml";
        Assert.Equal(["Sysmon"], host.Session.Preset.Features.EnableFeatures);
        Assert.True(host.Session.Preset.Features.StartSysmon);
        Assert.Equal(@"D:\regles.xml", host.Session.Preset.Features.SysmonConfiguration);
    });

    /// <summary>Une image plus ancienne n'a pas Sysmon : il vient avec les mises à jour du preset.</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    public void SysmonComesWithTheUpdatesOfThePreset(bool updates, bool named, bool files) => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageFeatures(host);
        var page = Open(host, p =>
        {
            p.Updates.Online.Enabled = updates && !files;
            if (files)
            {
                p.Updates.Packages.Add(new UpdatePackage { Path = @"D:\Correctifs" });
            }

            if (named)
            {
                p.Features.EnableFeatures.Add("Sysmon");
            }
        });
        host.WithMountedImage();

        await page.OnActivatedAsync();

        Assert.Equal(updates || named, page.List.Find("Sysmon") is not null);
        if (!updates && !named)
        {
            return;
        }

        Item(page, "Sysmon").IsAdded = true;
        Assert.Equal(updates ? "Par les mises à jour" : "Absente", Item(page, "Sysmon").State);
        Assert.Equal(updates, Item(page, "Sysmon").Warning is null);
    });

    [Fact]
    public void WithoutImageTheCatalogIsShown() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, p =>
        {
            p.Features.EnableFeatures.AddRange(["netfx3", "TelnetClient"]);
            p.Components.DisableFeatures.Add("SMB1*");
        });

        await page.OnActivatedAsync();

        Assert.False(page.Image.HasImage);
        Assert.Empty(host.Dism.Calls);
        var netFx3 = Item(page, "NetFx3");
        Assert.True(netFx3.IsAdded);
        Assert.Equal(("Sans fichiers", "NetFx3", "À activer"), (netFx3.State, netFx3.Caption, netFx3.ChoiceText));
        var smb1 = Item(page, "SMB1Protocol");
        Assert.True(smb1.IsRemoved);
        Assert.Equal("SMB1*", smb1.ChoiceDetail);
        var telnet = Item(page, "TelnetClient");
        Assert.True(telnet.IsAdded);
        Assert.Equal("Non répertoriée", telnet.State);
        Assert.Equal(RowChoice.None, Item(page, "DirectPlay").Choice);
        Assert.StartsWith($"{page.List.AllRows.Count} fonctionnalités, 2 à activer, ", page.Summary, StringComparison.Ordinal);
        Assert.Null(page.Notice);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void EachCheckBoxWritesExactlyOneList() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        var item = Item(page, "DirectPlay");
        var enable = host.Session.Preset.Features.EnableFeatures;
        var disable = host.Session.Preset.Components.DisableFeatures;

        item.IsAdded = true;
        Assert.Equal(["DirectPlay"], enable);
        Assert.Empty(disable);
        Assert.True(host.Session.IsDirty);
        Assert.Equal(["DirectPlay"], page.EnableNames.Items);

        item.IsRemoved = true;
        Assert.Empty(enable);
        Assert.Equal(["DirectPlay"], disable);
        Assert.Equal(["DirectPlay"], page.DisablePatterns.Items);
        Assert.False(item.IsAdded);

        item.IsRemoved = false;
        Assert.Empty(enable);
        Assert.Empty(disable);
        Assert.Equal((RowChoice.None, null), (item.Choice, item.ChoiceText));
        Assert.Empty(host.Dialogs.Messages);
        await page.SourceCheck;
    });

    [Fact]
    public void ASelectionIsChangedInOneGo() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        Assert.False(page.List.RemoveCommand.CanExecute(null));

        page.List.Selection = [Item(page, "DirectPlay"), Item(page, "WorkFolders-Client")];
        page.List.RemoveCommand.Execute(null);
        Assert.Equal(["DirectPlay", "WorkFolders-Client"], host.Session.Preset.Components.DisableFeatures);

        page.List.ToggleAddCommand.Execute(null);
        Assert.Equal(["DirectPlay", "WorkFolders-Client"], host.Session.Preset.Features.EnableFeatures);
        Assert.Empty(host.Session.Preset.Components.DisableFeatures);

        page.List.ResetCommand.Execute(null);
        Assert.Empty(host.Session.Preset.Features.EnableFeatures);
        await page.SourceCheck;
    });

    [Fact]
    public void EntriesWithSeveralNamesAreDisabledUnderAllOfThem() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        Item(page, "Internet-Explorer-Optional-amd64").IsRemoved = true;

        Assert.Equal(["Internet-Explorer-Optional-amd64", "Internet-Explorer-Optional-arm64"], host.Session.Preset.Components.DisableFeatures);
        Item(page, "Internet-Explorer-Optional-arm64").IsRemoved = false;
        Assert.Empty(host.Session.Preset.Components.DisableFeatures);
        await page.SourceCheck;
    });

    [Fact]
    public void ConflictsAreFlaggedAndUncheckingOneSideKeepsTheOther() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, p =>
        {
            p.Features.EnableFeatures.Add("Microsoft-Hyper-V-All");
            p.Components.DisableFeatures.Add("Microsoft-Hyper-V*");
        });
        var item = Item(page, "Microsoft-Hyper-V-All");

        Assert.Equal((RowChoice.Conflict, "Activée et désactivée"), (item.Choice, item.ChoiceText));
        Assert.NotNull(item.Warning);
        Assert.Equal((true, true), (item.IsAdded, item.IsRemoved));
        Assert.Contains(page.ListIssues.Items, i => i.Code == "NTL-COMP-110");

        item.IsRemoved = false;

        Assert.Equal(RowChoice.Added, item.Choice);
        Assert.Equal(["Microsoft-Hyper-V-All"], host.Session.Preset.Features.EnableFeatures);
        Assert.Equal(["Microsoft-Hyper-V*", "!Microsoft-Hyper-V-All"], host.Session.Preset.Components.DisableFeatures);
        Assert.True(Item(page, "Microsoft-Hyper-V-Hypervisor").IsRemoved);
        await page.SourceCheck;
    });

    [Fact]
    public void MountedImageListsItsOwnFeatures() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageFeatures(host);
        var page = Open(host, p =>
        {
            p.Features.EnableFeatures.AddRange(["Absente", "Printing-PrintToPDFServices-Features"]);
            p.Components.DisableFeatures.AddRange(["SMB1Protocol", "TelnetClient", "Inconnue*"]);
        });
        host.WithMountedImage();

        await page.OnActivatedAsync();

        Assert.True(page.Image.HasImage);
        Assert.Equal(8, page.List.AllRows.Count);
        Assert.Equal("8 fonctionnalités, 2 à activer, 2 à désactiver", page.Summary);
        Assert.Equal("Absente", Item(page, "Absente").State);
        Assert.Contains("l'activation échouera", Item(page, "Absente").Warning, StringComparison.Ordinal);
        Assert.Equal("Activée", Item(page, "Printing-PrintToPDFServices-Features").State);
        Assert.StartsWith("Avec ", Item(page, "SMB1Protocol-Client").ChoiceText, StringComparison.Ordinal);
        Assert.Equal("Staged", Item(page, "Contoso-Etrange").State);
        Assert.Equal("Sans effet : Inconnue*", page.Notice);

        Item(page, "SMB1Protocol-Client").IsAdded = true;
        Assert.Contains("est désactivée", Item(page, "SMB1Protocol-Client").Warning, StringComparison.Ordinal);

        page.List.Filter = ContentFilter.Changed;
        Assert.Equal(["Absente", "Printing-PrintToPDFServices-Features", "SMB1Protocol", "SMB1Protocol-Client", "TelnetClient"], page.List.Rows.Select(f => f.Id).Order(StringComparer.Ordinal));
        page.List.Filter = ContentFilter.Different;
        Assert.Equal(["Absente", "SMB1Protocol"], page.List.Rows.Select(f => f.Id).Order(StringComparer.Ordinal));
        page.List.Filter = ContentFilter.Present;
        Assert.Equal(4, page.List.Rows.Count);
        page.List.Filter = ContentFilter.All;
        page.List.SearchText = "xps";
        Assert.Equal("Printing-XPSServices-Features", Assert.Single(page.List.Rows).Id);
    });

    [Fact]
    public void RiskyAndObsoleteChoicesAreConfirmedOnlyOnRequest() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = Open(host);
        host.Dialogs.ConfirmAnswer = false;

        var notified = new List<string?>();
        var framework = Item(page, "NetFx4-AdvSrvs");
        framework.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        framework.IsRemoved = true;
        Assert.False(framework.IsRemoved);
        Assert.Contains(nameof(ContentRow.IsRemoved), notified);

        Item(page, "SMB1Protocol").IsAdded = true;
        Assert.Empty(host.Session.Preset.Features.EnableFeatures);
        Assert.Empty(host.Session.Preset.Components.DisableFeatures);
        Assert.False(host.Session.IsDirty);
        Assert.Equal(["confirm", "confirm"], host.Dialogs.Messages.Select(m => m.Kind));

        host.Dialogs.ConfirmAnswer = true;
        framework.IsRemoved = true;
        Assert.Equal(["NetFx4-AdvSrvs"], host.Session.Preset.Components.DisableFeatures);
        Assert.NotNull(framework.Warning);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        Item(page, "SMB1Protocol").IsAdded = true;
        Assert.Equal(["SMB1Protocol"], host.Session.Preset.Features.EnableFeatures);
        Assert.Equal(3, host.Dialogs.Messages.Count);
        await page.SourceCheck;
    });

    [Fact]
    public void EveryFeatureOfTheCatalogCanBeDisabled() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = false;
        var page = Open(host);

        foreach (var row in page.List.AllRows)
        {
            row.IsRemoved = true;
            Assert.True(row.IsRemoved, row.Id);
        }

        Assert.Empty(host.Dialogs.Messages);
        await page.SourceCheck;
    });

    [Fact]
    public void RemovingPayloadsNeedsAConfirmation() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = Open(host, p => p.Components.DisableFeatures.Add("TelnetClient"));
        await page.OnActivatedAsync();

        host.Dialogs.ConfirmAnswer = false;
        page.RemoveFeaturePayload = true;
        Assert.False(page.RemoveFeaturePayload);
        Assert.False(host.Session.IsDirty);

        host.Dialogs.ConfirmAnswer = true;
        page.RemoveFeaturePayload = true;
        Assert.True(host.Session.Preset.Components.RemoveFeaturePayload);
        Assert.True(host.Session.IsDirty);

        page.RemoveFeaturePayload = false;
        Assert.False(host.Session.Preset.Components.RemoveFeaturePayload);
        Assert.Equal(2, host.Dialogs.Messages.Count);
    });

    [Fact]
    public void NetFx3NeedsItsSource() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(NetFx3Cab, @"D:\Vide\autre.cab");
        var page = Open(host);
        await page.OnActivatedAsync();
        Assert.True(page.UsesDefaultSource);
        Assert.False(page.ShowsOptions);

        host.WithEdition();
        await page.SourceCheck;
        Assert.Empty(page.SourceIssues.Items);

        var netFx3 = Item(page, "NetFx3");
        netFx3.IsAdded = true;
        await page.SourceCheck;
        Assert.Empty(page.SourceIssues.Items);
        Assert.Null(netFx3.Warning);

        page.Source.Text = @"D:\Vide";
        await page.SourceCheck;
        Assert.Contains("absent du dossier source", page.SourceIssues.Text, StringComparison.Ordinal);
        Assert.NotNull(netFx3.Warning);
        Assert.True(page.ShowsOptions);
        Assert.False(page.UsesDefaultSource);

        page.Source.Text = @"D:\Absent";
        await page.SourceCheck;
        Assert.Equal(IssueSeverity.Error, page.SourceIssues.Highest);
        Assert.Contains("introuvable", netFx3.Warning, StringComparison.Ordinal);

        page.Source.Text = string.Empty;
        await page.SourceCheck;
        Assert.Null(host.Session.Preset.Features.FeatureSource);
        Assert.Contains("nécessaire", page.SourceIssues.Text, StringComparison.Ordinal);

        page.UseDefaultSourceCommand.Execute(null);
        await page.SourceCheck;
        Assert.Equal(@"{media}\sources\sxs", host.Session.Preset.Features.FeatureSource);
        Assert.Empty(page.SourceIssues.Items);

        host.Session.MediaRoot = null;
        await page.SourceCheck;
        Assert.Contains("support complet", page.SourceIssues.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void NetFx3IsNoLongerAFeatureOnRecentBuilds() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(NetFx3Cab).WithEdition(build: 28000);
        var page = Open(host, p => p.Features.EnableFeatures.Add("NetFx3"));

        await page.OnActivatedAsync();

        var item = Item(page, "NetFx3");
        Assert.Equal("Non répertoriée", item.State);
        Assert.True(item.IsAdded);
        Assert.Contains("28000", item.Warning, StringComparison.Ordinal);
    });

    [Fact]
    public void UnreachableSourceIsReportedWithoutADialog() => UiThread.Run(async () =>
    {
        var inputs = new FaultyPlanInputs { OnAccess = () => throw new IOException("Le chemin réseau n'a pas été trouvé.") };
        using var host = new IntegrateHost(inputs);
        var page = Open(host, p => p.Features.FeatureSource = @"\\serveur\sxs");

        await page.OnActivatedAsync();

        Assert.Contains("chemin réseau", page.SourceIssues.Text, StringComparison.Ordinal);
        Assert.Empty(host.Dialogs.Messages);
    });

    [Fact]
    public void ListsAcceptUnknownNamesAndRefuseWildcardsForActivation() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        page.EnableNames.NewItem = "Telnet*";
        page.EnableNames.AddCommand.Execute(null);
        Assert.Contains("joker", page.EnableNames.Error, StringComparison.Ordinal);
        Assert.Empty(host.Session.Preset.Features.EnableFeatures);

        page.EnableNames.NewItem = "TelnetClient";
        page.EnableNames.AddCommand.Execute(null);
        Assert.True(Item(page, "TelnetClient").IsAdded);

        page.DisablePatterns.NewItem = "MicrosoftWindowsPowerShellV2*";
        page.DisablePatterns.AddCommand.Execute(null);
        Assert.True(Item(page, "MicrosoftWindowsPowerShellV2Root").IsRemoved);
        Assert.True(host.Session.IsDirty);
        await page.SourceCheck;
    });

    [Fact]
    public void UnreadableImageFallsBackToTheCatalog() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        AddImageFeatures(host);
        host.Dism.FailNext = new DismException("Échec de DISM", 1, "0x800f0830", string.Empty, "L'image doit être démontée puis remontée.");
        host.WithMountedImage();
        var page = Page(host);

        await page.OnActivatedAsync();
        Assert.False(page.Image.HasImage);
        Assert.Contains("démontée puis remontée", page.Image.Error, StringComparison.Ordinal);
        Assert.NotEmpty(page.List.AllRows);

        host.Host.Messenger.Send(new ImageContentsChanged());
        await page.Image.Completion;
        Assert.Null(page.Image.Error);
        Assert.Equal(7, page.List.AllRows.Count);

        host.Session.Mounted = null;
        await page.Image.Completion;
        Assert.True(page.List.AllRows.Count > 7);
        page.OnDeactivated();
    });

    [Fact]
    public void ReplacingThePresetReloadsEverything() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, p => p.Features.EnableFeatures.Add("DirectPlay"));
        await page.OnActivatedAsync();
        Assert.True(page.LimitAccess);

        var preset = new Preset();
        preset.Features.LimitAccess = false;
        preset.Features.FeatureSource = @"D:\sxs";
        preset.Components.DisableFeatures.Add("WorkFolders-Client");
        preset.Components.RemoveFeaturePayload = true;
        host.Session.LoadPreset(preset, null);

        Assert.Equal(RowChoice.None, Item(page, "DirectPlay").Choice);
        Assert.True(Item(page, "WorkFolders-Client").IsRemoved);
        Assert.False(page.LimitAccess);
        Assert.True(page.RemoveFeaturePayload);
        Assert.Equal(@"D:\sxs", page.Source.Text);
        Assert.Equal(["WorkFolders-Client"], page.DisablePatterns.Items);
        Assert.Empty(page.EnableNames.Items);
        Assert.False(host.Session.IsDirty);

        page.LimitAccess = true;
        Assert.True(preset.Features.LimitAccess);
        Assert.True(host.Session.IsDirty);
        await page.SourceCheck;
    });
}
