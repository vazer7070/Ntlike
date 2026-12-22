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

    private static FeatureItem Item(FeaturesViewModel page, string name)
    {
        page.SearchText = string.Empty;
        page.Filter = FeatureFilter.All;
        return page.Features.Single(f => f.IsNamed(name));
    }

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
        Assert.Equal("État habituel", page.StateHeader);
        Assert.Empty(host.Dism.Calls);
        var netFx3 = Item(page, "NetFx3");
        Assert.Equal(FeatureChoice.Enable, netFx3.Choice);
        Assert.Equal("Désactivée, sans fichiers", netFx3.StateText);
        Assert.Equal("NetFx3", netFx3.Caption);
        Assert.DoesNotContain("Réf.", netFx3.Notes, StringComparison.Ordinal);
        var smb1 = Item(page, "SMB1Protocol");
        Assert.Equal(FeatureChoice.Disable, smb1.Choice);
        Assert.Contains("SMB1*", smb1.Issues.Text, StringComparison.Ordinal);
        Assert.Contains("SMB1Protocol-Client", smb1.Children, StringComparison.Ordinal);
        var telnet = Item(page, "TelnetClient");
        Assert.True(telnet.IsMissing);
        Assert.Equal("Non répertoriée", telnet.StateText);
        Assert.Equal(FeatureChoice.Enable, telnet.Choice);
        Assert.Equal(FeatureChoice.Unchanged, Item(page, "DirectPlay").Choice);
        Assert.Contains("2 fonctionnalités à activer, 1 fonctionnalité à désactiver", page.Summary, StringComparison.Ordinal);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void ThreeWayChoiceWritesExactlyOneList() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);
        var item = Item(page, "DirectPlay");
        var enable = host.Session.Preset.Features.EnableFeatures;
        var disable = host.Session.Preset.Components.DisableFeatures;

        item.Choice = FeatureChoice.Enable;
        Assert.Equal(["DirectPlay"], enable);
        Assert.Empty(disable);
        Assert.True(host.Session.IsDirty);
        Assert.Equal(["DirectPlay"], page.EnableNames.Items);
        Assert.Same(item, page.SelectedFeature);

        item.Choice = FeatureChoice.Disable;
        Assert.Empty(enable);
        Assert.Equal(["DirectPlay"], disable);
        Assert.Equal(["DirectPlay"], page.DisablePatterns.Items);

        item.Choice = FeatureChoice.Unchanged;
        Assert.Empty(enable);
        Assert.Empty(disable);
        Assert.Equal(FeatureChoice.Unchanged, item.Choice);
        Assert.Equal("Le preset ne modifie aucune fonctionnalité.", page.Summary);
        Assert.Empty(host.Dialogs.Messages);
        await page.SourceCheck;
    });

    [Fact]
    public void EntriesWithSeveralNamesAreDisabledUnderAllOfThem() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host);

        Item(page, "Internet-Explorer-Optional-amd64").Choice = FeatureChoice.Disable;

        Assert.Equal(["Internet-Explorer-Optional-amd64", "Internet-Explorer-Optional-arm64"], host.Session.Preset.Components.DisableFeatures);
        Item(page, "Internet-Explorer-Optional-arm64").Choice = FeatureChoice.Unchanged;
        Assert.Empty(host.Session.Preset.Components.DisableFeatures);
        await page.SourceCheck;
    });

    [Fact]
    public void ConflictsAreFlaggedAndAnyChoiceSolvesThem() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        var page = Open(host, p =>
        {
            p.Features.EnableFeatures.Add("Microsoft-Hyper-V-All");
            p.Components.DisableFeatures.Add("Microsoft-Hyper-V*");
        });
        var item = Item(page, "Microsoft-Hyper-V-All");

        Assert.Null(item.Choice);
        Assert.True(item.NeedsAttention);
        Assert.Equal(IssueSeverity.Error, item.Issues.Highest);
        Assert.Contains("À la fois activée et désactivée", item.Issues.Text, StringComparison.Ordinal);
        Assert.Contains(page.ListIssues.Items, i => i.Code == "NTL-COMP-110");

        item.Choice = FeatureChoice.Enable;

        Assert.Equal(FeatureChoice.Enable, item.Choice);
        Assert.Equal(["Microsoft-Hyper-V-All"], host.Session.Preset.Features.EnableFeatures);
        Assert.Equal(["Microsoft-Hyper-V-Hypervisor", "Microsoft-Hyper-V-Tools-All"], host.Session.Preset.Components.DisableFeatures.Order());
        Assert.Contains("Microsoft-Hyper-V*", page.Notice, StringComparison.Ordinal);
        Assert.Empty(page.ListIssues.Items);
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
        Assert.Equal("Dans l'image", page.StateHeader);
        Assert.Equal(8, page.Features.Count);
        Assert.Equal("Absente de l'image", Item(page, "Absente").StateText);
        Assert.Contains("l'activation échouera", Item(page, "Absente").Issues.Text, StringComparison.Ordinal);
        Assert.Contains("Déjà activée", Item(page, "Printing-PrintToPDFServices-Features").Issues.Text, StringComparison.Ordinal);
        Assert.Contains("Déjà désactivée", Item(page, "TelnetClient").Issues.Text, StringComparison.Ordinal);
        Assert.Contains("Désactivée avec", Item(page, "SMB1Protocol-Client").Issues.Text, StringComparison.Ordinal);
        Assert.Equal("Staged", Item(page, "Contoso-Etrange").StateText);
        Assert.Null(Item(page, "TelnetClient").Risk);
        Assert.Equal(RiskLevel.Safe, Item(page, "SMB1Protocol").Risk);
        Assert.Contains("Inconnue*", page.Notice, StringComparison.Ordinal);

        Item(page, "SMB1Protocol-Client").Choice = FeatureChoice.Enable;
        Assert.Contains("réactivera les deux", Item(page, "SMB1Protocol-Client").Issues.Text, StringComparison.Ordinal);

        page.Filter = FeatureFilter.Changed;
        Assert.Equal(["Absente", "Printing-PrintToPDFServices-Features", "SMB1Protocol", "SMB1Protocol-Client", "TelnetClient"], page.Features.Select(f => f.TechnicalName).Order(StringComparer.Ordinal));
        page.Filter = FeatureFilter.On;
        Assert.Equal(4, page.Features.Count);
        page.Filter = FeatureFilter.Off;
        Assert.Equal(["NetFx3", "TelnetClient"], page.Features.Select(f => f.TechnicalName));
        page.Filter = FeatureFilter.All;
        page.SearchText = "xps";
        Assert.Equal("Printing-XPSServices-Features", Assert.Single(page.Features).TechnicalName);
        Assert.Same(page.Features[0], page.SelectedFeature);
    });

    [Fact]
    public void RiskyAndObsoleteChoicesNeedAConfirmation() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        var page = Open(host);
        host.Dialogs.ConfirmAnswer = false;

        var refused = new List<string?>();
        var framework = Item(page, "NetFx4-AdvSrvs");
        framework.PropertyChanged += (_, e) => refused.Add(e.PropertyName);
        framework.Choice = FeatureChoice.Disable;
        Assert.Equal(FeatureChoice.Unchanged, framework.Choice);
        Assert.Contains(nameof(FeatureItem.Choice), refused);

        Item(page, "SMB1Protocol").Choice = FeatureChoice.Enable;
        Assert.Empty(host.Session.Preset.Features.EnableFeatures);
        Assert.Empty(host.Session.Preset.Components.DisableFeatures);
        Assert.False(host.Session.IsDirty);
        Assert.Equal(["confirm", "confirm"], host.Dialogs.Messages.Select(m => m.Kind));

        host.Dialogs.ConfirmAnswer = true;
        framework.Choice = FeatureChoice.Disable;
        Assert.Equal(["NetFx4-AdvSrvs"], host.Session.Preset.Components.DisableFeatures);

        host.Session.Settings.ConfirmRiskyRemovals = false;
        Item(page, "SMB1Protocol").Choice = FeatureChoice.Enable;
        Assert.Equal(["SMB1Protocol"], host.Session.Preset.Features.EnableFeatures);
        Assert.Equal(3, host.Dialogs.Messages.Count);
        await page.SourceCheck;
    });

    [Fact]
    public void RemovingPayloadsNeedsAConfirmation() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost();
        host.Session.Settings.ConfirmRiskyRemovals = true;
        AddImageFeatures(host);
        var page = Open(host, p => p.Components.DisableFeatures.Add("TelnetClient"));
        host.WithMountedImage();
        await page.OnActivatedAsync();

        host.Dialogs.ConfirmAnswer = false;
        page.RemoveFeaturePayload = true;
        Assert.False(page.RemoveFeaturePayload);
        Assert.False(host.Session.IsDirty);

        host.Dialogs.ConfirmAnswer = true;
        page.RemoveFeaturePayload = true;
        Assert.True(host.Session.Preset.Components.RemoveFeaturePayload);
        Assert.True(host.Session.IsDirty);
        Assert.Contains("seuls ses fichiers seront retirés", Item(page, "TelnetClient").Issues.Text, StringComparison.Ordinal);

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
        Assert.Equal(@"{media}\sources\sxs", page.Source.Text);
        Assert.Contains("Aucun support n'est ouvert", page.SourceIssues.Text, StringComparison.Ordinal);

        host.WithEdition();
        await page.SourceCheck;
        Assert.Empty(page.SourceIssues.Items);

        var netFx3 = Item(page, "NetFx3");
        netFx3.Choice = FeatureChoice.Enable;
        await page.SourceCheck;
        Assert.Empty(page.SourceIssues.Items);
        Assert.False(netFx3.NeedsAttention);

        page.Source.Text = @"D:\Vide";
        await page.SourceCheck;
        Assert.Contains("ne contient pas le paquet", page.SourceIssues.Text, StringComparison.Ordinal);
        Assert.True(netFx3.NeedsAttention);

        page.Source.Text = @"D:\Absent";
        await page.SourceCheck;
        Assert.Equal(IssueSeverity.Error, page.SourceIssues.Highest);
        Assert.Contains("introuvable", netFx3.Issues.Text, StringComparison.Ordinal);

        page.Source.Text = string.Empty;
        await page.SourceCheck;
        Assert.Null(host.Session.Preset.Features.FeatureSource);
        Assert.Contains("ne peut pas être activé sans ses fichiers", page.SourceIssues.Text, StringComparison.Ordinal);

        page.UseDefaultSourceCommand.Execute(null);
        await page.SourceCheck;
        Assert.Equal(@"{media}\sources\sxs", host.Session.Preset.Features.FeatureSource);
        Assert.Empty(page.SourceIssues.Items);

        host.Session.MediaRoot = null;
        await page.SourceCheck;
        Assert.Contains("fichier image seul", page.SourceIssues.Text, StringComparison.Ordinal);
    });

    [Fact]
    public void NetFx3IsNoLongerAFeatureOnRecentBuilds() => UiThread.Run(async () =>
    {
        using var host = new IntegrateHost().WithFiles(NetFx3Cab).WithEdition(build: 28000);
        var page = Open(host, p => p.Features.EnableFeatures.Add("NetFx3"));

        await page.OnActivatedAsync();

        var item = Item(page, "NetFx3");
        Assert.True(item.IsMissing);
        Assert.Equal(".NET Framework 3.5 (inclut .NET 2.0 et 3.0)", item.Name);
        Assert.Contains("27965", item.Issues.Text, StringComparison.Ordinal);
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
        Assert.Contains("jokers", page.EnableNames.Error, StringComparison.Ordinal);
        page.EnableNames.NewItem = "Client Telnet";
        page.EnableNames.AddCommand.Execute(null);
        Assert.Contains("sans espace", page.EnableNames.Error, StringComparison.Ordinal);
        Assert.Empty(host.Session.Preset.Features.EnableFeatures);

        page.EnableNames.NewItem = "TelnetClient";
        page.EnableNames.AddCommand.Execute(null);
        Assert.Equal(FeatureChoice.Enable, Item(page, "TelnetClient").Choice);

        page.DisablePatterns.NewItem = "*";
        page.DisablePatterns.AddCommand.Execute(null);
        Assert.NotNull(page.DisablePatterns.Error);
        page.DisablePatterns.NewItem = "MicrosoftWindowsPowerShellV2*";
        page.DisablePatterns.AddCommand.Execute(null);
        Assert.Equal(FeatureChoice.Disable, Item(page, "MicrosoftWindowsPowerShellV2Root").Choice);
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
        Assert.Equal("État habituel", page.StateHeader);
        Assert.NotEmpty(page.Features);

        host.Host.Messenger.Send(new ImageContentsChanged());
        await page.Image.Completion;
        Assert.Null(page.Image.Error);
        Assert.Equal(7, page.Features.Count);

        host.Session.Mounted = null;
        await page.Image.Completion;
        Assert.Equal("État habituel", page.StateHeader);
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

        Assert.Equal(FeatureChoice.Unchanged, Item(page, "DirectPlay").Choice);
        Assert.Equal(FeatureChoice.Disable, Item(page, "WorkFolders-Client").Choice);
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
