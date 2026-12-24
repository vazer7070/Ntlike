using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.PostSetup;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Registration;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Onglet « Abonnement » de la page « Dépôts ».</summary>
public sealed class LinuxRegistrationViewModelTests : IDisposable
{
    private readonly TestHost _host = new(s => s.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop(20))));

    private LinuxRepositoriesViewModel Page => _host.Main.Pages.OfType<LinuxRepositoriesViewModel>().Single();

    private LinuxRegistrationViewModel Tab => Page.Registration;

    private LinuxRegistrationOptions Options => _host.Session.Preset.Linux.Registration;

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData("ubuntu", LinuxFamily.Debian, "Jeton Ubuntu Pro", "", "Services activés", "esm-infra")]
    [InlineData("rhel", LinuxFamily.RedHat, "Clé d'activation", "Organisation,Compte,Mot de passe", "Dépôts activés", "codeready-builder-for-rhel-10-x86_64-rpms")]
    [InlineData("almalinux", LinuxFamily.RedHat, "Clé d'activation", "Organisation,Compte,Mot de passe", "Dépôts activés", "codeready-builder-for-rhel-10-x86_64-rpms")]
    [InlineData("sles", LinuxFamily.Suse, "Code d'enregistrement", "Adresse électronique", "Modules et extensions activés", "PackageHub")]
    public void Fields_are_those_of_the_publisher(string distribution, LinuxFamily family, string key, string others, string list, string known) => UiThread.Run(() =>
    {
        Open(new Preset(), distribution, family);

        Assert.True(Tab.IsVisible);
        Assert.False(Tab.ShowPublishers);
        Assert.Equal((key, true), (Tab.Key.Label, Tab.ShowKey));
        Assert.Equal(others, string.Join(',', new[] { (Tab.Organization.Label, Tab.Organization.IsVisible), (Tab.Account.Label, Tab.Account.IsVisible), (Tab.Password.Label, Tab.ShowPassword), (Tab.Email.Label, Tab.Email.IsVisible) }.Where(f => f.Item2).Select(f => f.Label)));
        Assert.Equal(list, Tab.Enabled.Editor.Header);
        Assert.Contains(Tab.Enabled.Known, k => k.Value == known);
        return Task.CompletedTask;
    });

    [Fact]
    public void Each_field_is_written() => UiThread.Run(async () =>
    {
        Open(new Preset(), "rhel", LinuxFamily.RedHat);
        await ActivateAsync();
        Assert.Null(Tab.Issue.Issue);

        Tab.Key.Mode = SecretMode.Environment;
        Tab.Key.Text = "CLE_RHEL";
        await Tab.Checking;
        Assert.Contains("Organisation manquante", Tab.Organization.Issue?.Message);
        Tab.Organization.Text = " 1234567 ";
        Tab.Server.Text = "satellite.exemple.fr";
        await Tab.Checking;
        Assert.Null(Tab.Organization.Issue);
        Assert.Contains("autorité de certification", Tab.ServerCertificate.Issue?.Message);
        _host.Dialogs.FilesToOpen.Enqueue(@"D:\katello-server-ca.crt");
        Tab.ServerCertificate.ActionCommand!.Execute(null);
        Tab.Enabled.Editor.AddRange([Tab.Enabled.Known[0].Value]);
        Tab.Disabled.Editor.AddRange(["*"]);
        Tab.When = LinuxRegistrationTime.Install;
        await Tab.Checking;

        Assert.Equal((SecretStorage.Environment, "CLE_RHEL"), (Options.Key!.Storage, Options.Key.Data));
        Assert.Equal(("1234567", "satellite.exemple.fr", @"D:\katello-server-ca.crt"), (Options.Organization, Options.Server, Options.ServerCertificate));
        Assert.Equal(["codeready-builder-for-rhel-10-x86_64-rpms"], Options.Enable);
        Assert.Equal(["*"], Options.Disable);
        Assert.Equal(LinuxRegistrationTime.Install, Options.When);
        Assert.Null(Tab.ServerCertificate.Issue);
        Assert.True(_host.Session.IsDirty);

        Tab.Account.Text = "admin";
        await Tab.Checking;
        Assert.Contains("Mot de passe du compte manquant", Tab.PasswordIssue.Issue?.Message);
        Tab.Password.Mode = SecretMode.Prompt;
        await Tab.Checking;
        Assert.Equal(SecretStorage.Prompt, Options.Password!.Storage);
        Assert.Null(Tab.PasswordIssue.Issue);
    });

    [Fact]
    public void A_distribution_without_subscription_only_shows_what_the_preset_holds() => UiThread.Run(async () =>
    {
        Open(new Preset(), "debian", LinuxFamily.Debian);
        Assert.False(Tab.IsVisible);
        await ActivateAsync();
        Page.SelectedTab = 4;

        var preset = new Preset();
        preset.Linux.Registration.Key = SecretValue.PromptAtBuild();
        preset.Linux.Registration.Enable.Add("livepatch");
        Open(preset, "debian", LinuxFamily.Debian);
        await Tab.Checking;
        Assert.Equal((true, true, true, false, false, false), (Tab.IsVisible, Tab.ShowKey, Tab.Enabled.IsVisible, Tab.Disabled.IsVisible, Tab.Server.IsVisible, Tab.ShowWhen));
        Assert.Contains("sans objet", Tab.Issue.Issue?.Message);

        Open(new Preset(), "debian", LinuxFamily.Debian);
        Assert.False(Tab.IsVisible);
        Assert.Equal(0, Page.SelectedTab);
    });

    [Fact]
    public void Without_an_image_the_publisher_is_chosen() => UiThread.Run(() =>
    {
        var preset = new Preset { System = PresetSystem.Linux };
        preset.Linux.Registration.Email = "admin@exemple.fr";
        _host.Session.LoadPreset(preset, null);
        Assert.Equal((true, LinuxPublisher.Suse, "Code d'enregistrement"), (Tab.ShowPublishers, Tab.Publisher, Tab.Key.Label));

        Tab.Publisher = LinuxPublisher.Ubuntu;
        Assert.Equal("Jeton Ubuntu Pro", Tab.Key.Label);
        Assert.True(Tab.Email.IsVisible);
        Assert.False(Tab.Organization.IsVisible);
        return Task.CompletedTask;
    });

    private async Task ActivateAsync()
    {
        Tab.EditDelay = TimeSpan.Zero;
        await Page.OnActivatedAsync();
        await Tab.Checking;
        _host.Session.IsDirty = false;
    }

    private void Open(Preset preset, string distribution, LinuxFamily family)
    {
        preset.System = PresetSystem.Linux;
        _host.Session.LoadPreset(preset, null);
        _host.Session.LinuxImage = LinuxSamples.UbuntuServer() with { Distribution = distribution, Family = family, Version = family == LinuxFamily.Suse ? "15.7" : "10.0", Name = distribution };
    }
}
