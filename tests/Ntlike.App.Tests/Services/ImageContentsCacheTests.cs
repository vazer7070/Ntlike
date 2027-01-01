using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Imaging;

namespace Ntlike.App.Tests.Services;

/// <summary>Listes lues par DISM : la page peut être quittée, DISM finit sa lecture et la liste sert au retour.</summary>
public sealed class ImageContentsCacheTests : IDisposable
{
    private static readonly DismImageRef Image = DismImageRef.Offline(@"C:\NTLike\Mount\Browse");

    private readonly FakeDismService _dism = new();
    private readonly TaskCompletionSource _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TestHost _host;

    public ImageContentsCacheTests()
    {
        _host = new TestHost(services => services.AddSingleton<IDismService>(_dism));
        _dism.Features.Add(new FeatureInfo { Name = "TelnetClient" });
        _dism.Hold = _end.Task;
    }

    private ImageContentsCache Contents => _host.Session.Contents;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task List_of_a_page_that_was_left_is_read_to_its_end_and_kept()
    {
        await LeaveAsync();
        var back = Contents.GetFeaturesAsync(Image);

        Assert.False(back.IsCompleted);
        _end.SetResult();

        Assert.Equal("TelnetClient", Assert.Single(await back).Name);
        Assert.Equal([$"GetFeatures {Image.Path}"], _dism.Calls);
    }

    [Fact]
    public async Task List_read_before_the_image_changed_is_not_kept()
    {
        var reading = Contents.GetFeaturesAsync(Image);
        Contents.Invalidate();
        _end.SetResult();
        await reading;

        await Contents.GetFeaturesAsync(Image);

        Assert.Equal(2, _dism.Calls.Count);
    }

    [Fact]
    public async Task Failure_of_an_abandoned_reading_leaves_the_next_one_free()
    {
        _dism.FailNext = new DismException("échec", 5, "0x80070005", string.Empty);
        await LeaveAsync();
        _end.SetResult();

        Assert.Single(await Contents.GetFeaturesAsync(Image));
        Assert.Equal(2, _dism.Calls.Count);
    }

    /// <summary>Lance la lecture d'une page, puis la quitte : elle n'attend pas DISM.</summary>
    private async Task LeaveAsync()
    {
        using var page = new CancellationTokenSource();
        var reading = Contents.GetFeaturesAsync(Image, cancellationToken: page.Token);
        await page.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
    }
}
