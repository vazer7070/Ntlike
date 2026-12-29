using Ntlike.App.Services;
using Ntlike.App.Services.Remove;
using Ntlike.App.Services.Search;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.Services.Search;

public sealed class SearchTests : IDisposable
{
    private readonly TestHost _host = new();

    private SearchViewModel Search => _host.Main.Search;

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData("services", "Services")]
    [InlineData("pilotes", "Pilotes")]
    public async Task APage_ComesFirst(string text, string title)
    {
        await FindAsync(text);
        Assert.Equal(title, Search.Results[0].Name);
        Assert.Null(Search.Results[0].Path);
    }

    [Theory]
    [InlineData("bing actual", "components.removeAppx", typeof(ComponentsViewModel))]
    [InlineData("DIAGTRACK", "services.changes", typeof(ServicesViewModel))]
    [InlineData("directplay", "components.disableFeatures", typeof(FeaturesViewModel))]
    [InlineData("7-zip", "postSetup.software", typeof(SoftwareViewModel))]
    [InlineData("espagnol mexique", "languages.add", typeof(LanguagesViewModel))]
    public async Task AnItem_OpensItsPageOnIt(string text, string path, Type page)
    {
        await FindAsync(text);
        Assert.Equal(path, Search.Selected?.Path);
        Search.OpenCommand.Execute(null);
        Assert.IsType(page, _host.Main.SelectedPage);
        Assert.Empty(Search.Text);
        Assert.False(Search.IsOpen);
    }

    [Fact]
    public async Task ASetting_AsksThePageForItsField()
    {
        var asked = new List<string>();
        _host.Main.FieldRequested += (_, label) => asked.Add(label);
        await FindAsync("fuseau horaire");
        Assert.NotNull(Search.Selected?.Label);
        Search.OpenCommand.Execute(null);
        Assert.Equal([PresetNames.Settings.First(s => s.Name.StartsWith("Fuseau horaire", StringComparison.Ordinal)).Label], asked);
    }

    [Fact]
    public async Task TheKeyboardIsEnough()
    {
        await FindAsync("wifi");
        var results = Search.Results;
        Assert.True(results.Count > 1);
        Search.PreviousCommand.Execute(null);
        Assert.Same(results[0], Search.Selected);
        Search.NextCommand.Execute(null);
        Assert.Same(results[1], Search.Selected);
        Search.CloseCommand.Execute(null);
        Assert.False(Search.IsOpen);
        await FindAsync("zzzz inconnu");
        Assert.True(Search.IsNotFound);
        Assert.False(Search.OpenCommand.CanExecute(null));
    }

    /// <summary>Chaque élément trouvé a une page qui sait le montrer, et chaque réglage du système du preset est trouvé.</summary>
    [Theory]
    [InlineData(PresetSystem.Windows)]
    [InlineData(PresetSystem.Linux)]
    public void EveryEntryLeadsSomewhere(PresetSystem system)
    {
        _host.Session.LoadPreset(new Preset { System = system }, null);
        var pages = _host.Main.VisiblePages.ToDictionary(p => p.GetType().Name);
        var index = SearchIndex.Build(pages.Values.Select(p => (p.GetType().Name, p.Title)).ToList(), _host.Get<RemovalCatalogs>(), []);
        Assert.All(index.Entries, e => Assert.Contains(e.PageTypeName, pages.Keys));
        foreach (var group in index.Entries.Where(e => e.Item is not null).GroupBy(e => e.Path!))
        {
            var entry = group.First();
            Assert.True(pages[entry.PageTypeName].ShowItem(entry.Path!, entry.Item!), $"{group.Key} : {entry.PageTypeName}");
        }

        var missing = PresetNames.Settings
            .Where(s => s.Path.StartsWith("linux.", StringComparison.Ordinal) == (system == PresetSystem.Linux))
            .Where(s => !index.Entries.Any(e => e.Path == s.Path))
            .Select(s => s.Path);
        Assert.Equal([], missing);
    }

    private async Task FindAsync(string text)
    {
        _ = _host.Main;
        Search.Text = text;
        await Search.Searching;
    }
}
