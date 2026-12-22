using Ntlike.Core.Downloads;

namespace Ntlike.Core.Tests.Downloads;

public sealed class TransferRateTests
{
    private readonly ManualTime _time = new();

    [Fact]
    public void Rate_needs_one_second_then_follows_the_transfer()
    {
        var rate = new TransferRate(_time);
        Assert.Null(rate.BytesPerSecond(0));
        rate.Add(0);
        _time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Null(rate.BytesPerSecond(500));

        var bytes = Run(rate, 0, 1000, seconds: 20);
        Assert.Equal(1000, rate.BytesPerSecond(bytes)!.Value, 50d);

        // Après un ralentissement, la fenêtre oublie l'ancien débit.
        bytes = Run(rate, bytes, 100, seconds: 10);
        Assert.Equal(100, rate.BytesPerSecond(bytes)!.Value, 10d);
    }

    [Fact]
    public void Resumed_bytes_do_not_count_as_speed()
    {
        var rate = new TransferRate(_time);
        rate.Reset();
        rate.Add(5_000_000);
        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1000, rate.BytesPerSecond(5_002_000));
    }

    [Fact]
    public void Remaining_time_needs_a_rate_and_a_total()
    {
        Assert.Equal(TimeSpan.FromSeconds(9), TransferRate.Remaining(100, 1000, 100));
        Assert.Null(TransferRate.Remaining(100, null, 100));
        Assert.Null(TransferRate.Remaining(100, 1000, null));
        Assert.Null(TransferRate.Remaining(100, 1000, 0));
    }

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(59, "59 s")]
    [InlineData(61, "2 min")]
    [InlineData(3600, "1 h 00")]
    [InlineData(3900, "1 h 05")]
    public void Durations(int seconds, string expected) => Assert.Equal(expected, DownloadText.Duration(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Sizes()
    {
        Assert.Equal("2,9 Go sur 6,6 Go", DownloadText.Amount(3_113_851_290, 7_086_696_038));
        Assert.Equal("52 Mo/s", DownloadText.Rate(52 * 1024 * 1024));
        Assert.Equal("12 Mo", DownloadText.Amount(12 * 1024 * 1024, null));
        Assert.Equal("512 o", DownloadText.Size(512));
    }

    private long Run(TransferRate rate, long bytes, int perSecond, int seconds)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            bytes += perSecond / 10;
            rate.Add(bytes);
        }

        return bytes;
    }
}
