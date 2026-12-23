using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Presets;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Systèmes de l'image et lectures gardées.</summary>
public sealed class LinuxContentsTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly Reader _reader = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public void Contents_are_read_once_per_system() => UiThread.Run(async () =>
    {
        var contents = Open();
        var reads = 0;
        Task<string?> Read() => contents.ReadAsync("nom", (root, _) => $"{root.ReadText("/etc/hostname")}{++reads}");

        Assert.Equal(["petit", "grand"], contents.Targets.Select(t => t.Id));
        Assert.Equal("petit1", await Read());
        Assert.Equal("petit1", await Read());
        contents.Target = contents.Targets[1];
        Assert.Equal("grand2", await Read());
        Assert.Equal(["petit", "grand"], _reader.Roots.Select(r => r.Name));
    });

    [Fact]
    public void Another_image_closes_the_first_one() => UiThread.Run(async () =>
    {
        var contents = Open();
        await contents.ReadAsync("nom", (root, _) => root.ReadText("/etc/hostname")!);
        var invalidated = 0;
        contents.Invalidated += (_, _) => invalidated++;

        _host.Session.LinuxImage = null;

        Assert.Equal(1, invalidated);
        Assert.Empty(contents.Targets);
        Assert.Null(contents.Target);
        Assert.True(_reader.Roots.Single().Disposed);
        Assert.Null(await contents.ReadAsync("nom", (_, _) => "rien"));
    });

    [Fact]
    public void The_chosen_system_stays_selected_when_the_choices_change()
    {
        var contents = Open();
        contents.Target = contents.Targets[1];

        _host.Session.Preset.Linux.Image.Variants.Add("grand");
        contents.Refresh();

        Assert.Equal("grand", contents.Target?.Id);
        Assert.Single(contents.Targets);
    }

    private LinuxContents Open()
    {
        _host.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        _host.Session.SourcePath = "/images/x.iso";
        _host.Session.LinuxImage = new LinuxImageInfo
        {
            Kind = LinuxImageKind.Casper,
            Layers = [new LinuxLayer("a", 0, 1)],
            Variants = [new LinuxVariant { Id = "petit", Layers = ["a"] }, new LinuxVariant { Id = "grand", Layers = ["a"] }],
        };
        return new LinuxContents(_host.Session, _reader);
    }

    private sealed class Reader : ILinuxRootReader
    {
        public List<Root> Roots { get; } = [];

        public Task<ILinuxRoot?> OpenAsync(string imagePath, LinuxImageInfo image, LinuxTarget target, CancellationToken cancellationToken = default)
        {
            Roots.Add(new Root(target.Id));
            return Task.FromResult<ILinuxRoot?>(Roots[^1]);
        }
    }

    private sealed class Root(string name) : ILinuxRoot
    {
        public string Name => name;

        public bool Disposed { get; private set; }

        public LinuxEntry? Find(string path, bool follow = true) => new("hostname", LinuxEntryType.File, name.Length);

        public IReadOnlyList<LinuxEntry> List(string directory) => [];

        public Stream OpenRead(string path) => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(name));

        public void Dispose() => Disposed = true;
    }
}
