using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Linux.Packages;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Packages;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;

namespace Ntlike.App.Tests.ViewModels.Linux.Packages;

/// <summary>Page « Dépôts » avec un bureau Ubuntu en mémoire.</summary>
public sealed class LinuxRepositoriesViewModelTests : IDisposable
{
    private readonly TestHost _host = new(s => s.AddSingleton<ILinuxRootReader>(new FakeLinuxRootReader(_ => LinuxRootSamples.UbuntuDesktop(20))));

    private LinuxRepositoriesViewModel Page => _host.Main.Pages.OfType<LinuxRepositoriesViewModel>().Single();

    private LinuxRepositoryOptions Options => _host.Session.Preset.Linux.Repositories;

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Repositories_of_the_image_are_listed() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        Assert.Equal(["google-chrome", "ubuntu", "ubuntu"], page.AllRows.Select(r => r.Name).Order(StringComparer.Ordinal));
        Assert.Equal(LinuxRepositoryState.Disabled, Row("dl.google.com").State);
        Assert.Equal(("noble-security", "main restricted universe multiverse"), (Row("security.").Suites, Row("security.").Components));
        Assert.DoesNotContain(page.AllRows, r => r.IsChanged);

        page.SearchText = "GOOGLE";
        Assert.Equal("google-chrome", Assert.Single(page.Rows).Name);
    });

    [Fact]
    public void Each_state_writes_the_list_the_engine_reads() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        Row("dl.google.com").State = LinuxRepositoryState.Enabled;
        Assert.Equal(["google-chrome"], Options.Enable);
        Assert.True(_host.Session.IsDirty);
        Assert.True(Row("dl.google.com").IsChanged);

        Row("dl.google.com").State = LinuxRepositoryState.Removed;
        Assert.Empty(Options.Enable);
        Assert.Equal(["google-chrome"], Options.Remove);
        Assert.Equal(["google-chrome"], page.Removed.Editor.Items);

        Row("dl.google.com").State = LinuxRepositoryState.Disabled;
        Assert.Empty(Options.Remove);

        // Deux dépôts dans un fichier : un seul est désigné.
        Row("security.").State = LinuxRepositoryState.Disabled;
        Assert.Equal(["http://security.ubuntu.com/ubuntu/"], Options.Disable);
        Assert.Equal(LinuxRepositoryState.Enabled, Row("archive.").State);
    });

    [Fact]
    public void A_pattern_is_replaced_by_the_other_repositories_it_names() => UiThread.Run(async () =>
    {
        var page = await OpenAsync(o => o.Disable.Add("ubuntu.com"));
        Assert.Equal(LinuxRepositoryState.Disabled, Row("archive.").State);

        Row("archive.").State = LinuxRepositoryState.Enabled;
        Assert.Equal(["http://security.ubuntu.com/ubuntu/"], Options.Disable);
        Assert.Equal((LinuxRepositoryState.Enabled, LinuxRepositoryState.Disabled), (Row("archive.").State, Row("security.").State));

        page.Removed.Editor.AddRange(["*google*"]);
        Assert.Equal(LinuxRepositoryState.Removed, Row("dl.google.com").State);
    });

    [Fact]
    public void Vendor_repositories_and_every_property_are_written() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Added.AddTemplateCommand.Execute(page.Added.Templates.Single(t => t.Label == "PostgreSQL"));
        Assert.NotNull(Options.Add.Single().Fingerprint);
        await page.Completion;
        Assert.Null(page.Added.Selected!.Attention);

        var row = (LinuxRepositoryViewModel)page.Added.Add([new LinuxRepository()])[0];
        await page.Completion;
        Assert.Equal("À indiquer.", row.Url.Issue?.Message);
        row.RepositoryName.Text = "interne";
        row.Url.Text = "https://paquets.example.lan/deb";
        row.Suite.Text = "stable";
        row.Components.Text = "main, extra";
        row.Architectures.Text = "amd64 arm64";
        row.Key.Text = "\"D:\\cles\\interne.asc\"";
        row.Fingerprint.Text = "9DC8 5822 9FC7 DD38 854A E2D8 8D81 803C 0EBF CD88";
        row.Priority.Text = "-1";
        row.Signature = LinuxSignature.Required;
        row.BuildOnly = true;
        row.IsActive = false;
        page.Added.EditDelay = TimeSpan.Zero;
        await page.Completion;

        var item = Options.Add[1];
        Assert.Equal(("interne", "https://paquets.example.lan/deb", "stable", "main extra", "amd64 arm64"), (item.Name, item.Url, item.Suite, string.Join(' ', item.Components), string.Join(' ', item.Architectures)));
        Assert.Equal((@"D:\cles\interne.asc", -1, LinuxSignature.Required, true, false), (item.Key, item.Priority, item.Signature, item.BuildOnly, item.Enabled));
        Assert.Null(row.Url.Issue);

        row.Priority.Text = "haute";
        Assert.Equal("Nombre entier attendu.", row.Priority.Issue?.Message);
        Assert.Equal(-1, item.Priority);
        row.Priority.Text = string.Empty;
        Assert.Null(item.Priority);
    });

    [Fact]
    public void A_repository_without_key_is_accepted_with_a_warning() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        var row = page.Added.Add([new LinuxRepository { Name = "interne", Url = "https://paquets.example.lan/deb" }])[0];
        await page.Completion;
        Assert.Equal(IssueSeverity.Warning, row.Attention?.Severity);
    });

    [Fact]
    public void Dropped_folders_and_files_become_repositories() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Added.AddPaths!([@"D:\Paquets locaux", @"D:\vendor.deb"]);
        Assert.Equal([("Paquets-locaux", @"D:\Paquets locaux"), ("vendor", @"D:\vendor.deb")], Options.Add.Select(r => (r.Name, r.Url)));
    });

    [Fact]
    public void Vendor_repositories_follow_the_image() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        Assert.Contains(page.Added.Templates, t => t.Label.StartsWith("Docker", StringComparison.Ordinal));
        _host.Session.LinuxImage = LinuxSamples.Arch();
        await page.Completion;
        Assert.DoesNotContain(page.Added.Templates, t => t.Label.StartsWith("Docker", StringComparison.Ordinal));
        var row = (LinuxRepositoryViewModel)page.Added.Add([new LinuxRepository { Suite = "stable" }])[0];
        Assert.Equal((true, false), (row.Suite.IsVisible, row.Components.IsVisible));
    });

    [Fact]
    public void Mirror_and_suites_are_written_and_reloaded() => UiThread.Run(async () =>
    {
        var page = await OpenAsync();
        page.Mirror.Text = "http://miroir.example.lan/ubuntu";
        page.SecurityMirror.Text = "pas une adresse";
        Assert.Equal("Adresse impossible.", page.SecurityMirror.Issue?.Message);
        page.MirrorBuildOnly = true;
        page.Suites.Editor.AddRange(["proposed"]);
        page.Components.Editor.AddRange(["universe", "deux mots"]);
        Assert.Equal(("http://miroir.example.lan/ubuntu", null, true), (Options.Mirror, Options.SecurityMirror, Options.MirrorBuildOnly));
        Assert.Equal(["proposed", "universe"], [.. Options.Suites, .. Options.Components]);

        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        await page.Completion;
        Assert.Equal((string.Empty, string.Empty, false, 0), (page.Mirror.Text, page.SecurityMirror.Text, page.MirrorBuildOnly, page.Suites.Editor.Items.Count));
    });

    [Fact]
    public void Without_image_the_page_stays_editable() => UiThread.Run(async () =>
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        await Page.OnActivatedAsync();
        Assert.Equal("Aucune image", Page.EmptyText);
        Page.Removed.Editor.AddRange(["google-chrome"]);
        Assert.Equal(["google-chrome"], Options.Remove);
        Assert.NotEmpty(Page.Added.Templates);
    });

    private LinuxRepositoryRow Row(string address) => Page.AllRows.Single(r => r.Address.Contains(address, StringComparison.Ordinal));

    private async Task<LinuxRepositoriesViewModel> OpenAsync(Action<LinuxRepositoryOptions>? change = null)
    {
        var preset = new Preset { System = PresetSystem.Linux };
        change?.Invoke(preset.Linux.Repositories);
        _host.Session.LoadPreset(preset, null);
        _host.Session.LinuxImage = LinuxSamples.UbuntuDesktop();
        _host.Session.SourcePath = "/images/ubuntu.iso";
        await Page.OnActivatedAsync();
        await Page.Completion;
        return Page;
    }
}
