using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Registry;
using Ntlike.Core.Inventory;
using Ntlike.Core.Registry;

namespace Ntlike.App.Tests.ViewModels.Registry;

public class RegistryBrowserViewModelTests
{
    private const string Contoso = @"HKLM\SOFTWARE\Contoso";

    private static FakeImageInventory SampleImage() => new FakeImageInventory()
        .AddKey(
            Contoso,
            new OfflineRegistryValue("Site", RegistryValueType.String, "Lyon"),
            new OfflineRegistryValue(null, RegistryValueType.String, "Contoso"),
            new OfflineRegistryValue("Actif", RegistryValueType.DWord, "31"),
            new OfflineRegistryValue("ServicePassword", RegistryValueType.String, "Azerty123"))
        .AddKey(Contoso + @"\Agent")
        .AddKey(@"HKLM\SYSTEM\ControlSet001\Services\Contoso", new OfflineRegistryValue("Start", RegistryValueType.DWord, "2"))
        .AddKey(@"HKCU\Software\Contoso");

    private static TestHost CreateHost(FakeImageInventory inventory, bool mounted = true)
    {
        var host = new TestHost(s => s.AddSingleton<IImageInventory>(inventory));
        host.Session.Mounted = mounted ? RegistryTestData.Mounted(RegistryTestData.Windows11Pro()) : null;
        return host;
    }

    private static async Task<RegistryViewModel> ShowAsync(TestHost host, string? key = null)
    {
        var page = host.Get<RegistryViewModel>();
        page.SelectedTab = RegistryViewModel.ImageTab;
        await page.OnActivatedAsync();
        if (key is not null)
        {
            page.Browser.Address = key;
            await page.Browser.GoCommand.ExecuteAsync(null);
        }

        return page;
    }

    private static List<RegistryOperation> Operations(TestHost host) => host.Session.Preset.Registry.Operations;

    private static void Select(RegistryBrowserViewModel browser, params string[] names) =>
        browser.Selection = browser.Values.Where(v => names.Contains(v.Value.Name ?? string.Empty)).ToList();

    [Fact]
    public void TheTreeIsReadOnDemand() => UiThread.Run(async () =>
    {
        var inventory = SampleImage();
        using var host = CreateHost(inventory);
        var page = host.Get<RegistryViewModel>();
        await page.OnActivatedAsync();
        Assert.Empty(inventory.Calls);

        page = await ShowAsync(host);
        var browser = page.Browser;
        var root = browser.Nodes[0];
        Assert.Equal("HKLM", root.Path);
        Assert.Equal(["SOFTWARE", "SYSTEM"], root.Children.Select(c => c!.Name));
        Assert.DoesNotContain(inventory.Calls, c => c.Contains("Contoso", StringComparison.Ordinal));

        var software = root.Children[0]!;
        await software.LoadAsync();
        Assert.Equal(Contoso, Assert.Single(software.Children)!.Path);
        browser.SelectedNode = software.Children[0];
        await browser.Reading;

        Assert.Equal(Contoso, browser.KeyPath);
        Assert.Equal(["(par défaut)", "Actif", "ServicePassword", "Site"], browser.Values.Select(v => v.Name));
        Assert.Equal(["REG_SZ", "REG_DWORD", "REG_SZ", "REG_SZ"], browser.Values.Select(v => v.TypeLabel));
        Assert.Equal("31 (0x1f)", browser.Values[1].Data);
        Assert.False(browser.IsBusy);
        Assert.False(host.Session.IsDirty);
    });

    [Fact]
    public void TheAddressBarOpensAKey() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var browser = (await ShowAsync(host, @"Ordinateur\HKEY_LOCAL_MACHINE\SOFTWARE\Contoso\")).Browser;
        Assert.Equal(Contoso, browser.KeyPath);
        Assert.Equal(Contoso, browser.Address);
        Assert.Equal("Contoso", browser.SelectedNode?.Name);
        Assert.True(browser.Nodes[0].IsExpanded);

        browser.Address = @"HKLM\SOFTWARE\Absent";
        await browser.GoCommand.ExecuteAsync(null);
        Assert.NotNull(browser.Error);
        Assert.Equal(Contoso, browser.KeyPath);

        browser.Address = "n'importe quoi";
        await browser.GoCommand.ExecuteAsync(null);
        Assert.NotNull(browser.Error);

        browser.Address = @"HKCU\Software\Contoso";
        await browser.GoCommand.ExecuteAsync(null);
        Assert.Null(browser.Error);
        Assert.Empty(browser.Values);
    });

    [Fact]
    public void AMissingKeyIsLookedForAgainWhenTheImageIsReadAgain() => UiThread.Run(async () =>
    {
        const string added = @"HKLM\SOFTWARE\Fabrikam";
        var inventory = SampleImage();
        using var host = CreateHost(inventory);
        var browser = (await ShowAsync(host, Contoso)).Browser;
        browser.Address = added;
        await browser.GoCommand.ExecuteAsync(null);

        await browser.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Clé absente de l'image.", browser.Error);
        Assert.Equal(["SOFTWARE", "SYSTEM"], browser.Nodes[0].Children.Select(c => c!.Name));

        inventory.AddKey(added);
        await browser.RefreshCommand.ExecuteAsync(null);
        Assert.Null(browser.Error);
        Assert.Equal(added, browser.KeyPath);
        Assert.Equal("Fabrikam", browser.SelectedNode?.Name);
    });

    [Fact]
    public void AValueOfTheImageIsChangedThroughAnOperation() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var page = await ShowAsync(host, Contoso);
        var browser = page.Browser;
        Assert.False(browser.EditValueCommand.CanExecute(null));
        Select(browser, "Actif");

        browser.EditValueCommand.Execute(null);

        var operation = Assert.Single(Operations(host));
        Assert.Equal((RegistryOperationKind.SetValue, Contoso, "Actif", RegistryValueType.DWord, "31"), (operation.Kind, operation.Key, operation.Name, operation.Type, operation.Data));
        Assert.Equal(RegistryViewModel.OperationsTab, page.SelectedTab);
        Assert.Same(operation, page.SelectedOperation?.Operation);
        page.SelectedOperation!.Data = "0";
        Assert.Equal("Modifiée", browser.Values.Single(v => v.Name == "Actif").Change);

        // La même valeur rouvre son opération ; la supprimer remplace l'opération.
        browser.EditValueCommand.Execute(null);
        Assert.Equal("0", Assert.Single(Operations(host)).Data);
        browser.DeleteValuesCommand.Execute(null);
        Assert.Equal(RegistryOperationKind.DeleteValue, Assert.Single(Operations(host)).Kind);
        Assert.Equal("Supprimée", browser.Values.Single(v => v.Name == "Actif").Change);

        browser.DiscardCommand.Execute(null);
        Assert.Empty(Operations(host));
        Assert.Empty(browser.Values.Single(v => v.Name == "Actif").Change);
        Assert.False(browser.DiscardCommand.CanExecute(null));
    });

    [Fact]
    public void ASecretOfTheImageIsNeitherShownNorCopied() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var browser = (await ShowAsync(host, Contoso)).Browser;
        var secret = browser.Values.Single(v => v.Name == "ServicePassword");
        Assert.DoesNotContain("Azerty123", secret.Data);
        Select(browser, "ServicePassword");

        browser.EditValueCommand.Execute(null);

        var operation = Assert.Single(Operations(host));
        Assert.True(operation.Sensitive);
        Assert.Null(operation.Data);
    });

    [Fact]
    public void SeveralValuesAreDeletedAtOnce() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var page = await ShowAsync(host, Contoso);
        Select(page.Browser, "Actif", "Site", string.Empty);

        page.Browser.DeleteValuesCommand.Execute(null);

        Assert.All(Operations(host), o => Assert.Equal((RegistryOperationKind.DeleteValue, Contoso), (o.Kind, o.Key)));
        Assert.Equal(["Actif", "Site", null], Operations(host).Select(o => o.Name).OrderByDescending(n => n is not null).ThenBy(n => n, StringComparer.Ordinal));
        Assert.Equal(RegistryViewModel.ImageTab, page.SelectedTab);
    });

    [Fact]
    public void KeysAndValuesAreCreatedAndDeleted() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var page = await ShowAsync(host, Contoso);
        var browser = page.Browser;

        browser.NewValueCommand.Execute(null);
        browser.NewKeyCommand.Execute(null);
        Assert.Equal([RegistryOperationKind.SetValue, RegistryOperationKind.CreateKey], Operations(host).Select(o => o.Kind));
        Assert.StartsWith(Contoso, page.SelectedOperation!.Key);

        page.SelectedTab = RegistryViewModel.ImageTab;
        browser.DeleteKeyCommand.Execute(null);
        browser.DeleteKeyCommand.Execute(null);
        Assert.Single(Operations(host), o => o.Kind == RegistryOperationKind.DeleteKey && o.Key == Contoso);
        Assert.True(browser.IsKeyDeleted);
        await browser.ShowAsync(Contoso + @"\Agent");
        Assert.True(browser.IsKeyDeleted);
        await browser.ShowAsync(@"HKLM\SOFTWARE");
        Assert.False(browser.IsKeyDeleted);
    });

    [Fact]
    public void TheActiveControlSetIsWrittenInAPortableForm() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage());
        var browser = (await ShowAsync(host, @"HKLM\SYSTEM\ControlSet001\Services\Contoso")).Browser;
        browser.Selection = browser.Values.ToList();

        browser.DeleteValuesCommand.Execute(null);

        Assert.Equal(@"HKLM\SYSTEM\CurrentControlSet\Services\Contoso", Assert.Single(Operations(host)).Key);
        Assert.Equal("Supprimée", browser.Values[0].Change);
    });

    [Fact]
    public void AKeyThatThePresetCannotNameIsExplained() => UiThread.Run(async () =>
    {
        const string key = @"HKLM\SOFTWARE\Classes\MIME\application/x-contoso";
        using var host = CreateHost(SampleImage().AddKey(key));
        var page = await ShowAsync(host);
        await page.Browser.ShowAsync(key);

        page.Browser.DeleteKeyCommand.Execute(null);

        Assert.Empty(Operations(host));
        Assert.Contains(".reg", Assert.Single(host.Dialogs.Messages).Message);
    });

    [Fact]
    public void TheTreeFollowsTheMountedImage() => UiThread.Run(async () =>
    {
        using var host = CreateHost(SampleImage(), mounted: false);
        var browser = (await ShowAsync(host)).Browser;
        Assert.Empty(browser.Nodes);

        host.Session.Mounted = RegistryTestData.Mounted(RegistryTestData.Windows11Pro());
        await browser.Reading;
        Assert.NotEmpty(browser.Nodes);
        await browser.ShowAsync(Contoso);

        host.Session.Mounted = null;
        Assert.Empty(browser.Nodes);
        Assert.Empty(browser.Values);
        Assert.Null(browser.KeyPath);
    });

    [Fact]
    public void AnUnreadableHiveIsReported() => UiThread.Run(async () =>
    {
        var inventory = SampleImage();
        inventory.FailNext = new IOException("Ruche verrouillée.");
        using var host = CreateHost(inventory);
        var browser = (await ShowAsync(host)).Browser;

        Assert.Contains("Ruche verrouillée", browser.Error);
        Assert.False(browser.IsBusy);
        Assert.Empty(host.Dialogs.Messages);

        await browser.RefreshCommand.ExecuteAsync(null);
        Assert.Null(browser.Error);
        Assert.Equal(2, browser.Nodes[0].Children.Count);
    });
}
