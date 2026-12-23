using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Source;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

public sealed class WdsPageTests
{
    [Fact]
    public void EveryPropertyIsLoaded()
    {
        var preset = new Preset();
        Fill(preset.Deployment.Wds);
        using var host = new WdsHost(preset);
        var page = host.WdsPage;

        Assert.Equal((NavGroup.Deploy, 30), (page.Group, page.Order));
        Assert.True(page.Enabled);
        Assert.Equal("srv", page.Server.Server.Text);
        Assert.Equal(("Postes", "Nom", "Description", "4"), (page.Import.ImageGroup.Text, page.Import.InstallImageName.Text, page.Import.InstallImageDescription.Text, page.Import.InstallImageIndex.Text));
        Assert.Equal((@"D:\boot.wim", "WinPE", @"E:\Transit"), (page.Import.BootImagePath.Text, page.Import.BootImageName.Text, page.Import.StagingPath.Text));
        Assert.True(page.Import is { UseRemoting: true, ImportInstallImage: false, AttachUnattend: false, AttachUnattendSecrets: true, ImportBootImage: true, IncludeBiosClients: true, RunImport: true });
        Assert.True(page.Client is { ConfigureClientUnattend: true, AllowHandsFreeOverride: true });
        Assert.Equal(("contoso.local", "client", WdsSecretKind.Prompt), (page.Client.ClientDomain.Text, page.Client.ClientUsername.Text, page.Client.ClientPassword.Kind));
    }

    /// <summary>Une propriété ajoutée à la section et oubliée par la page fait échouer ce test.</summary>
    [Fact]
    public void EveryPropertyOfThePresetIsEditable()
    {
        using var host = new WdsHost();
        var page = host.WdsPage;
        page.Enabled = true;
        page.Server.Server.Text = "srv";
        page.Import.ImageGroup.Text = "Postes";
        page.Import.InstallImageName.Text = "Nom";
        page.Import.InstallImageDescription.Text = "Description";
        page.Import.InstallImageIndex.Text = "4";
        page.Import.BootImagePath.Text = @"D:\boot.wim";
        page.Import.BootImageName.Text = "WinPE";
        page.Import.StagingPath.Text = @"E:\Transit";
        page.Import.UseRemoting = true;
        page.Import.ImportInstallImage = false;
        page.Import.AttachUnattend = !page.Import.AttachUnattend;
        page.Import.AttachUnattendSecrets = true;
        page.Import.ImportBootImage = !page.Import.ImportBootImage;
        page.Import.IncludeBiosClients = !page.Import.IncludeBiosClients;
        page.Import.RunImport = true;
        page.Client.ConfigureClientUnattend = true;
        page.Client.AllowHandsFreeOverride = true;
        page.Client.ClientDomain.Text = "contoso.local";
        page.Client.ClientUsername.Text = "client";
        page.Client.ClientPassword.Kind = WdsSecretKind.Prompt;

        PresetProperties.AssertAllChanged(new WdsOptions(), host.Wds);
        Assert.True(host.Session.IsDirty);
    }

    [Fact]
    public void EachEditMarksTheProjectDirty()
    {
        using var host = new WdsHost();
        var page = host.WdsPage;
        host.AssertDirtyAfter(() => page.Enabled = true);
        host.AssertDirtyAfter(() => page.Server.Server.Text = "srv");
        host.AssertDirtyAfter(() => page.Import.RunImport = true);
        host.AssertDirtyAfter(() => page.Client.ClientPassword.Kind = WdsSecretKind.Prompt);
    }

    [Fact]
    public void ReplacingThePresetReloadsThePageAndForgetsTheServer() => UiThread.Run(async () =>
    {
        using var host = new WdsHost();
        var page = host.WdsPage;
        await page.Server.ReadCommand.ExecuteAsync(null);
        Assert.Equal(["Postes", "Serveurs"], page.Import.Groups);

        var other = new Preset();
        Fill(other.Deployment.Wds);
        host.Session.LoadPreset(other, null);

        Assert.True(page.Enabled);
        Assert.Equal("srv", page.Server.Server.Text);
        Assert.Equal("Postes", page.Import.GroupText);
        Assert.Equal(WdsServerState.Unknown, page.Server.State);
        Assert.Empty(page.Import.Groups);

        page.Import.InstallImageName.Text = "Autre";
        Assert.Equal("Autre", other.Deployment.Wds.InstallImageName);
    });

    [Fact]
    public void RiskyOrWrongValuesAreKeptWithARemark()
    {
        using var host = new WdsHost();
        var page = host.WdsPage;
        page.Import.InstallImageIndex.Text = "abc";
        Assert.NotNull(page.Import.InstallImageIndex.Issue);
        Assert.Null(host.Wds.InstallImageIndex);

        page.Enabled = true;
        page.Import.ImageGroup.Text = "a/b";
        Assert.Equal("a/b", host.Wds.ImageGroup);
        Assert.NotNull(page.Import.ImageGroup.Issue);

        page.Client.ConfigureClientUnattend = true;
        page.Client.AllowHandsFreeOverride = true;
        Assert.True(host.Wds.AllowHandsFreeOverride);
        Assert.Contains(page.Client.Issues, i => i.Message.Contains("CVE-2026-0386", StringComparison.Ordinal));
    }

    [Fact]
    public void TheEditableListNeverErasesTheGroup()
    {
        using var host = new WdsHost();
        var import = host.WdsPage.Import;
        import.GroupText = "Postes";
        import.PropertyChanged += (_, e) =>
        {
            // Une liste modifiable vide son texte quand ses propositions changent.
            if (e.PropertyName == nameof(import.Groups))
            {
                import.GroupText = string.Empty;
            }
        };
        import.SetGroups(["A", "B"]);
        Assert.Equal("Postes", host.Wds.ImageGroup);
    }

    [Fact]
    public void ThePasswordIsNeverStoredInClearByDefault()
    {
        using var host = new WdsHost();
        var secret = host.WdsPage.Client.ClientPassword;
        secret.Input = "MotDePasse1";
        Assert.Equal((SecretStorage.Protected, "test"), (host.Wds.ClientPassword!.Storage, host.Wds.ClientPassword.Protector));
        Assert.DoesNotContain("MotDePasse1", PresetSerializer.Save(host.Session.Preset), StringComparison.Ordinal);

        secret.Reload();
        Assert.Equal(string.Empty, secret.Input);
        Assert.True(secret.IsStored);

        secret.Kind = WdsSecretKind.Environment;
        Assert.Equal(SecretStorage.Protected, host.Wds.ClientPassword.Storage);
        secret.Variable = "MOT_DE_PASSE";
        Assert.Equal((SecretStorage.Environment, "MOT_DE_PASSE"), (host.Wds.ClientPassword.Storage, host.Wds.ClientPassword.Data));

        secret.Kind = WdsSecretKind.Plain;
        secret.Input = "clair";
        Assert.Equal((SecretStorage.Plain, "clair"), (host.Wds.ClientPassword.Storage, host.Wds.ClientPassword.Data));

        secret.Kind = WdsSecretKind.None;
        Assert.Null(host.Wds.ClientPassword);
    }

    [Fact]
    public void WithoutEncryptionThePasswordIsAskedInsteadOfWrittenInClear()
    {
        using var host = new WdsHost(canProtect: false);
        var secret = host.WdsPage.Client.ClientPassword;
        Assert.False(secret.IsTyped);
        secret.Kind = WdsSecretKind.Protected;
        secret.Input = "MotDePasse1";
        Assert.Equal(SecretStorage.Prompt, host.Wds.ClientPassword!.Storage);
        Assert.Equal(WdsSecretKind.Prompt, secret.Kind);
    }

    [Fact]
    public void BrowsingABootImageWritesItsPath()
    {
        using var host = new WdsHost();
        host.Dialogs.FilesToOpen.Enqueue(@"E:\WinPE\boot.wim");
        host.WdsPage.Import.BootImagePath.ActionCommand!.Execute(null);
        Assert.Equal(@"E:\WinPE\boot.wim", host.Wds.BootImagePath);
        host.WdsPage.Import.BootImagePath.ActionCommand.Execute(null);
        Assert.Equal(@"E:\WinPE\boot.wim", host.Wds.BootImagePath);
    }

    private static void Fill(WdsOptions wds)
    {
        (wds.Enabled, wds.Server, wds.UseRemoting, wds.ImageGroup) = (true, "srv", true, "Postes");
        (wds.InstallImageName, wds.InstallImageDescription, wds.InstallImageIndex) = ("Nom", "Description", 4);
        (wds.ImportInstallImage, wds.AttachUnattend, wds.AttachUnattendSecrets) = (false, false, true);
        (wds.ImportBootImage, wds.BootImagePath, wds.BootImageName, wds.IncludeBiosClients) = (true, @"D:\boot.wim", "WinPE", true);
        (wds.StagingPath, wds.RunImport) = (@"E:\Transit", true);
        (wds.ConfigureClientUnattend, wds.AllowHandsFreeOverride) = (true, true);
        (wds.ClientDomain, wds.ClientUsername, wds.ClientPassword) = ("contoso.local", "client", SecretValue.PromptAtBuild());
    }
}

/// <summary>Contrôle qu'une page modifie toutes les propriétés d'une section.</summary>
internal static class PresetProperties
{
    public static void AssertAllChanged<T>(T original, T edited)
    {
        var same = typeof(T).GetProperties()
            .Where(p => p.CanWrite)
            .Where(p => System.Text.Json.JsonSerializer.Serialize(p.GetValue(original)) == System.Text.Json.JsonSerializer.Serialize(p.GetValue(edited)))
            .Select(p => p.Name);
        Assert.Empty(same);
    }
}
