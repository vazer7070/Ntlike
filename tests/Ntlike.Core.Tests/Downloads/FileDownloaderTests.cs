using System.Net;
using Ntlike.Core.Downloads;
using Ntlike.Core.Tests.Dism;

namespace Ntlike.Core.Tests.Downloads;

public sealed class FileDownloaderTests : IAsyncLifetime
{
    private const string Path = "/image.iso";

    private readonly DownloadSandbox _sandbox = new();
    private readonly TestHttpServer _server = new();
    private readonly HttpClient _client = TestHttpServer.CreateClient();
    private readonly RecordingProgress<DownloadProgress> _progress = new();
    private readonly byte[] _content = DownloadSandbox.RandomBytes(3_000_000);

    private string Destination => _sandbox.At("image.iso");

    private string Partial => FileDownloader.PartialPath(Destination);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        _sandbox.Dispose();
    }

    [Fact]
    public async Task Downloads_and_verifies()
    {
        Serve();
        var result = await Create().DownloadAsync(Request(), _progress);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.True(result.IsVerified);
        Assert.Equal(_content.Length, result.Size);
        Assert.False(File.Exists(Partial));
        Assert.False(File.Exists(Partial + ".json"));
        Assert.Equal(100, _progress.Values[^1].Percent);
        Assert.Matches(@"^NTLike/\d+\.\d+", _server.Requests[0].Header("User-Agent"));
    }

    [Fact]
    public async Task Zero_expected_bytes_still_requires_a_real_source()
    {
        await File.WriteAllTextAsync(Destination, "original");
        var request = Request() with { Address = _sandbox.At("absent.iso"), Size = 0, Sha256 = null };

        await FailsAsync(DownloadErrorKind.NotFound, request);

        Assert.Equal("original", await File.ReadAllTextAsync(Destination));
    }

    [Fact]
    public async Task Zero_expected_bytes_does_not_replace_an_image_without_consulting_the_server()
    {
        Serve();
        await File.WriteAllTextAsync(Destination, "original");
        var request = Request() with { Size = 0, Sha256 = null, AllowInsecure = true };

        await FailsAsync(DownloadErrorKind.SizeMismatch, request);

        Assert.Single(_server.Requests);
        Assert.Equal("original", await File.ReadAllTextAsync(Destination));
    }

    [Fact]
    public async Task An_empty_file_confirmed_by_the_server_is_still_supported()
    {
        _server.Files[Path] = new ServedFile { Content = [] };
        var request = Request() with { Size = 0, Sha256 = DownloadSandbox.Sha256([]) };

        var result = await Create().DownloadAsync(request);

        Assert.Single(_server.Requests);
        Assert.True(result.IsVerified);
        Assert.Equal(0, new FileInfo(Destination).Length);
    }

    [Fact]
    public async Task A_pre_cancelled_request_cannot_erase_a_different_paused_download()
    {
        Serve();
        await PauseAtAsync(500_000);
        var previous = await File.ReadAllBytesAsync(Partial);
        var state = await File.ReadAllTextAsync(Partial + ".json");
        var other = Request() with { Sha256 = new string('a', 64) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create().DownloadAsync(other, cancellationToken: new CancellationToken(canceled: true)));

        Assert.Equal(previous, await File.ReadAllBytesAsync(Partial));
        Assert.Equal(state, await File.ReadAllTextAsync(Partial + ".json"));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Cancellation_while_verifying_a_complete_partial_file_defers_publication()
    {
        Serve();
        await PauseAtAsync(_content.Length);
        using var stop = new CancellationTokenSource();
        var watcher = new Watcher(p =>
        {
            if (p.Stage == DownloadStage.Verify && p.Bytes == _content.Length)
            {
                stop.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().DownloadAsync(Request(), watcher, stop.Token));

        Assert.False(File.Exists(Destination));
        Assert.Equal(_content.Length, FileDownloader.ReceivedBytes(Destination));
        await Create().DownloadAsync(Request());
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Cancellation_on_the_final_report_keeps_the_complete_partial_file()
    {
        Serve();
        await PauseAtAsync(_content.Length);
        using var stop = new CancellationTokenSource();
        var watcher = new Watcher(p =>
        {
            if (p.Stage == DownloadStage.Download)
            {
                stop.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().DownloadAsync(Request(), watcher, stop.Token));

        Assert.False(File.Exists(Destination));
        Assert.Equal(_content.Length, FileDownloader.ReceivedBytes(Destination));
        await Create().DownloadAsync(Request());
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task A_negative_size_is_refused_before_opening_the_partial_file()
    {
        await FailsAsync(DownloadErrorKind.InvalidAddress, Request() with { Size = -1 });

        Assert.Empty(_server.Requests);
        Assert.False(File.Exists(Partial));
    }

    [Fact]
    public async Task Sha1_only_is_checked()
    {
        Serve();
        var request = Request() with { Sha256 = null, Sha1 = DownloadSandbox.Sha1(_content) };
        Assert.True((await Create().DownloadAsync(request)).IsVerified);
    }

    [Fact]
    public async Task Cut_connections_resume_where_they_stopped()
    {
        var file = Serve();
        file.Cuts.Enqueue(1_000_000);
        file.Cuts.Enqueue(500_000);
        file.Failures.Enqueue(503);

        await Create().DownloadAsync(Request(), _progress);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.Equal([null, null, "bytes=1000000-", "bytes=1500000-"], _server.Requests.Select(r => r.Header("Range")));
        Assert.Equal("\"v1\"", _server.Requests[^1].Header("If-Range"));
        Assert.Contains(_progress.Values, p => p.Notice is not null);
        var bytes = _progress.Values.Where(p => p.Stage == DownloadStage.Download).Select(p => p.Bytes).ToList();
        Assert.Equal(bytes.Order(), bytes);
    }

    [Fact]
    public async Task Pause_then_restart_of_the_program_resumes()
    {
        var file = Serve();
        file.HangAfter = 1_200_000;
        using var pause = new CancellationTokenSource();
        var watcher = new Watcher(p =>
        {
            if (p.Bytes >= 1_200_000)
            {
                pause.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().DownloadAsync(Request(), watcher, pause.Token));
        Assert.Equal(1_200_000, FileDownloader.ReceivedBytes(Destination));
        Assert.False(File.Exists(Destination));

        file.HangAfter = null;
        using var otherClient = TestHttpServer.CreateClient();
        await new FileDownloader(otherClient, Options()).DownloadAsync(Request(), _progress);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.Equal("bytes=1200000-", _server.Requests[^1].Header("Range"));
        Assert.Contains(_progress.Values, p => p.Stage == DownloadStage.Verify);
    }

    [Fact]
    public async Task Bytes_not_confirmed_by_the_state_are_received_again()
    {
        Serve();
        await PauseAtAsync(1_000_000);
        await using (var part = new FileStream(Partial, FileMode.Append))
        {
            part.Write(new byte[50_000]);
        }

        await Create().DownloadAsync(Request());
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Partial_file_already_complete_is_only_verified()
    {
        Serve();
        await PauseAtAsync(_content.Length);
        var before = _server.Requests.Count;

        await Create().DownloadAsync(Request());

        Assert.Equal(before, _server.Requests.Count);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task File_changed_on_the_server_restarts_from_zero()
    {
        var file = Serve();
        var request = Request() with { Sha256 = null, Size = null, AllowInsecure = true };
        await PauseAtAsync(1_000_000, request);
        file.Content = DownloadSandbox.RandomBytes(2_000_000, seed: 2);
        file.ETag = "\"v2\"";

        var result = await Create().DownloadAsync(request, _progress);

        Assert.Equal(file.Content, await File.ReadAllBytesAsync(Destination));
        Assert.False(result.IsVerified);
        Assert.Equal(DownloadSandbox.Sha256(file.Content), result.Sha256);
        Assert.Contains(_progress.Values, p => p.Notice == "Le fichier a changé sur le serveur : téléchargement repris du début.");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("W/\"v1\"", "W/\"v1\"")]
    [InlineData("\"v1\"", "\"v2\"")]
    [InlineData("\"v1\"", null)]
    public async Task An_unverified_resume_never_splices_versions_of_the_same_length(string? first, string? second)
    {
        var file = Serve();
        var request = Request() with { Sha256 = null, AllowInsecure = true };
        file.ETag = first;
        await PauseAtAsync(500_000, request);
        file.Content = DownloadSandbox.RandomBytes(_content.Length, seed: 2);
        file.ETag = second;
        file.IgnoreIfRange = true;

        var result = await Create().DownloadAsync(request, _progress);

        Assert.Null(_server.Requests[^1].Header("Range"));
        Assert.False(result.IsVerified);
        Assert.Equal(file.Content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task A_checksum_allows_a_resume_without_a_version()
    {
        Serve().ETag = null;
        await PauseAtAsync(500_000);
        var received = FileDownloader.ReceivedBytes(Destination);

        var result = await Create().DownloadAsync(Request());

        Assert.Equal($"bytes={received}-", _server.Requests[^1].Header("Range"));
        Assert.True(result.IsVerified);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task An_unverified_resume_keeps_matching_versions()
    {
        Serve();
        var request = Request() with { Sha256 = null, AllowInsecure = true };
        await PauseAtAsync(500_000, request);
        var received = FileDownloader.ReceivedBytes(Destination);

        await Create().DownloadAsync(request);

        Assert.Equal($"bytes={received}-", _server.Requests[^1].Header("Range"));
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    /// <summary>Après <c>If-Range</c>, un 206 peut se passer de <c>Last-Modified</c> : il confirme déjà la version.</summary>
    [Fact]
    public async Task A_resume_confirmed_without_repeating_the_date_continues()
    {
        using var http = new HttpClient(new DatedHandler(_content, null));

        await PauseThenResumeAsync(http);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Theory]
    [InlineData("\"v2\"")]
    [InlineData("2026-02-02")]
    public async Task A_resume_with_another_version_than_the_date_restarts(string version)
    {
        var changed = DownloadSandbox.RandomBytes(_content.Length, seed: 2);
        var handler = new DatedHandler(_content, version);
        using var http = new HttpClient(handler);

        await PauseThenResumeAsync(http, () => handler.Content = changed, restarts: true);

        Assert.Equal(changed, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task A_renewed_link_confirmed_without_the_date_continues()
    {
        using var http = new HttpClient(new DatedHandler(_content, null));
        var request = Request() with { Sha256 = null, AllowInsecure = true };
        await PauseAtAsync(500_000, request, new FileDownloader(http, Options()));

        Assert.True(await new FileDownloader(http, Options()).CanContinueAsync(request with { Address = request.Address + "?jeton=2" }, CancellationToken.None));
    }

    private async Task PauseThenResumeAsync(HttpClient http, Action? change = null, bool restarts = false)
    {
        var request = Request() with { Sha256 = null, AllowInsecure = true };
        await PauseAtAsync(500_000, request, new FileDownloader(http, Options()));
        change?.Invoke();

        await new FileDownloader(http, Options()).DownloadAsync(request, _progress);

        Assert.Equal(restarts, _progress.Values.Any(p => p.Notice == "Le fichier a changé sur le serveur : téléchargement repris du début."));
        Assert.Equal(restarts, _progress.Values.Any(p => p is { Stage: DownloadStage.Download, Bytes: 0 }));
    }

    /// <summary>Serveur sans ETag, qui coupe chaque plage après 1 Mo.</summary>
    private sealed class DatedHandler(byte[] content, string? rangeVersion) : HttpMessageHandler
    {
        public byte[] Content { get; set; } = content;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var start = (int?)request.Headers.Range?.Ranges.Single().From;
            var response = new HttpResponseMessage(start is null ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(Content, start ?? 0, start is null ? Content.Length : Math.Min(Content.Length - start.Value, 1_000_000)),
            };
            response.Content.Headers.ContentLength = Content.Length - (start ?? 0);
            var version = start is null ? "2026-01-01" : rangeVersion;
            if (start is not null)
            {
                Assert.NotNull(request.Headers.IfRange?.Date);
                response.Content.Headers.ContentRange = new(start.Value, Content.Length - 1, Content.Length);
            }

            if (version?.StartsWith('"') == true)
            {
                response.Headers.ETag = new(version);
            }
            else if (version is not null)
            {
                response.Content.Headers.LastModified = DateTimeOffset.Parse(version, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
            }

            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Server_without_ranges_restarts_and_says_so()
    {
        var file = Serve();
        file.AcceptRanges = false;
        file.Cuts.Enqueue(1_000_000);

        await Create().DownloadAsync(Request(), _progress);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.Contains(_progress.Values, p => p.Notice == "Le serveur ne permet pas la reprise : téléchargement repris du début.");
    }

    [Fact]
    public async Task Server_without_ranges_that_keeps_cutting_fails()
    {
        var file = Serve();
        file.AcceptRanges = false;
        for (var i = 0; i < 20; i++)
        {
            file.Cuts.Enqueue(1_000_000);
        }

        await FailsAsync(DownloadErrorKind.ResumeNotSupported, Request());
        Assert.Equal(5, _server.Requests.Count);
    }

    /// <summary>Le serveur accepte la reprise : c'est la version du fichier qui manque.</summary>
    [Fact]
    public async Task A_file_without_a_version_that_keeps_being_cut_asks_for_its_checksum()
    {
        var file = Serve();
        file.ETag = null;
        for (var i = 0; i < 20; i++)
        {
            file.Cuts.Enqueue(1_000_000);
        }

        var request = Request() with { Sha256 = null, AllowInsecure = true };
        var error = await Assert.ThrowsAsync<DownloadException>(() => Create().DownloadAsync(request, _progress));

        Assert.Equal(DownloadErrorKind.VersionUnknown, error.Kind);
        Assert.Equal("Le serveur n'identifie pas la version du fichier : indiquez son empreinte SHA-256 pour permettre la reprise.", error.Message);
        Assert.InRange(error.Message.Length, 1, 120);
        Assert.Contains(_progress.Values, p => p.Notice == "Le serveur n'identifie pas la version du fichier : téléchargement repris du début.");

        var result = await Create().DownloadAsync(Request());
        Assert.True(result.IsVerified);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Partial_response_without_a_total_does_not_replace_an_existing_image()
    {
        await File.WriteAllTextAsync(Destination, "original");
        using var http = new HttpClient(new RangeHandler(_ => Reply(206, "bytes 0-3/*", "abcd")));
        var request = Request() with { Size = null, Sha256 = null, AllowInsecure = true };

        var error = await Assert.ThrowsAsync<DownloadException>(() => new FileDownloader(http, Options()).DownloadAsync(request));

        Assert.Equal(DownloadErrorKind.Server, error.Kind);
        Assert.Equal("original", await File.ReadAllTextAsync(Destination));
        Assert.Equal(0, FileDownloader.ReceivedBytes(Destination));
    }

    [Theory]
    [InlineData(206, "items 0-3/4", false)]
    [InlineData(206, "bytes 0-2/4", false)]
    [InlineData(206, "bytes 0-2/4", true)]
    [InlineData(206, "bytes 0-4/*", true)]
    [InlineData(200, "bytes 0-3/8", false)]
    [InlineData(200, "bytes 4-7/8", false)]
    [InlineData(200, "bytes 4-7/*", false)]
    public async Task Inconsistent_range_is_rejected_before_publication(int status, string range, bool hideLength)
    {
        using var http = new HttpClient(new RangeHandler(_ => Reply(status, range, "abcd", hideLength)));
        var request = Request() with { Size = 4, Sha256 = null, AllowInsecure = true };

        await Assert.ThrowsAsync<DownloadException>(() => new FileDownloader(http, Options()).DownloadAsync(request));

        Assert.False(File.Exists(Destination));
        Assert.Equal(0, FileDownloader.ReceivedBytes(Destination));
    }

    [Theory]
    [InlineData("4", null)]
    [InlineData("*", 4L)]
    public async Task Partial_ranges_can_use_the_total_from_the_server_or_the_request(string total, long? size)
    {
        using var http = new HttpClient(new RangeHandler(offset => offset is null
            ? Reply(206, $"bytes 0-1/{total}", "ab")
            : Reply(206, $"BYTES 2-3/{total}", "cd")));
        var request = Request() with { Size = size, Sha256 = null, AllowInsecure = true };

        await new FileDownloader(http, Options()).DownloadAsync(request);

        Assert.Equal("abcd", await File.ReadAllTextAsync(Destination));
    }

    [Theory]
    [InlineData("bytes 0-1")]
    [InlineData("items *")]
    public async Task Invalid_unsatisfied_range_cannot_complete_a_paused_file(string range)
    {
        Serve().HideLength = true;
        var request = Request() with { Size = null, Sha256 = null, AllowInsecure = true };
        await PauseAtAsync(500_000, request);
        var received = FileDownloader.ReceivedBytes(Destination);
        using var http = new HttpClient(new RangeHandler(_ => Reply(416, $"{range}/{received}", "")));

        await Assert.ThrowsAsync<DownloadException>(() => new FileDownloader(http, Options()).DownloadAsync(request));

        Assert.False(File.Exists(Destination));
        Assert.Equal(received, FileDownloader.ReceivedBytes(Destination));
        await Create().DownloadAsync(request);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Valid_unsatisfied_byte_range_confirms_a_file_paused_at_its_end()
    {
        Serve().HideLength = true;
        var request = Request() with { Size = null, Sha256 = null, AllowInsecure = true };
        await PauseAtAsync(_content.Length, request);
        using var http = new HttpClient(new RangeHandler(offset =>
        {
            Assert.Equal(_content.Length, offset);
            return Reply(416, $"bytes */{_content.Length}", "");
        }));

        await new FileDownloader(http, Options()).DownloadAsync(request);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Theory]
    [InlineData("bytes 0-3/4")]
    [InlineData("bytes 0-3/*")]
    [InlineData("bytes */4")]
    [InlineData("illisible")]
    public async Task A_whole_file_is_accepted_whatever_header_repeats_its_range(string range)
    {
        using var http = new HttpClient(new RangeHandler(_ =>
        {
            var response = Reply(200, null, "abcd");
            response.Content.Headers.TryAddWithoutValidation("Content-Range", range);
            return response;
        }));

        await new FileDownloader(http, Options()).DownloadAsync(Request() with { Size = null, Sha256 = null, AllowInsecure = true });

        Assert.Equal("abcd", await File.ReadAllTextAsync(Destination));
    }

    /// <summary>Réponses inutilisables à une demande de reprise ; le fichier entier, lui, est bien servi.</summary>
    [Theory]
    [InlineData(416, null, false)]
    [InlineData(416, null, true)]
    [InlineData(416, "bytes */900000000", true)]
    [InlineData(206, null, true)]
    [InlineData(206, "bytes 0-9/3000000", true)]
    [InlineData(206, "bytes {0}-2999999/*", false)]
    [InlineData(206, "bytes {0}-2999999/*", true)]
    [InlineData(200, "bytes {0}-2999999/3000000", false)]
    public async Task An_unusable_answer_to_a_resume_asks_once_for_the_whole_file(int status, string? range, bool hasChecksum)
    {
        var request = await PauseWithoutLengthAsync(hasChecksum);
        var asked = new List<long?>();
        using var http = new HttpClient(new RangeHandler(offset =>
        {
            asked.Add(offset);
            return offset is { } start ? Refusal(status, range, start) : Whole(_content);
        }));

        var result = await new FileDownloader(http, Options()).DownloadAsync(request, _progress);

        Assert.Equal(2, asked.Count);
        Assert.NotNull(asked[0]);
        Assert.Null(asked[1]);
        Assert.Equal(hasChecksum, result.IsVerified);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        Assert.Contains(_progress.Values, p => p.Notice == "Le serveur ne permet pas la reprise : téléchargement repris du début.");
    }

    [Theory]
    [InlineData(404, null, "")]
    [InlineData(206, "bytes 0-3/8", "abcd")]
    [InlineData(200, "bytes 0-3/8", "abcd")]
    [InlineData(200, null, "<html>")]
    public async Task What_was_received_stays_until_the_whole_file_arrives(int status, string? range, string text)
    {
        var request = await PauseWithoutLengthAsync(hasChecksum: true);
        var received = FileDownloader.ReceivedBytes(Destination);
        var requests = 0;
        using var http = new HttpClient(new RangeHandler(offset =>
        {
            requests++;
            var response = offset is null ? Reply(status, range, text) : Reply(416, null, "");
            response.Content.Headers.ContentType = text == "<html>" ? new("text/html") : null;
            return response;
        }));

        await Assert.ThrowsAsync<DownloadException>(() => new FileDownloader(http, Options()).DownloadAsync(request));

        Assert.Equal(2, requests);
        Assert.Equal(received, FileDownloader.ReceivedBytes(Destination));
        await Create().DownloadAsync(request);
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    /// <summary>Met en pause un fichier de taille inconnue.</summary>
    private async Task<DownloadRequest> PauseWithoutLengthAsync(bool hasChecksum)
    {
        Serve().HideLength = true;
        var request = Request() with { Size = null, Sha256 = hasChecksum ? Request().Sha256 : null, AllowInsecure = true };
        await PauseAtAsync(500_000, request);
        return request;
    }

    private static HttpResponseMessage Refusal(int status, string? range, long start) =>
        Reply(status, range is null ? null : string.Format(System.Globalization.CultureInfo.InvariantCulture, range, start), "", hideLength: true);

    private static HttpResponseMessage Whole(byte[] content)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        response.Headers.ETag = new("\"v1\"");
        return response;
    }

    private sealed class RangeHandler(Func<long?, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request.Headers.Range?.Ranges.Single().From));
    }

    private static HttpResponseMessage Reply(int status, string? range, string text, bool hideLength = false)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes(text)) };
        response.Headers.ETag = new("\"v1\"");
        if (range is not null)
        {
            response.Content.Headers.Add("Content-Range", range);
        }

        if (hideLength)
        {
            response.Content.Headers.ContentLength = null;
        }

        return response;
    }

    [Fact]
    public async Task Wrong_checksum_deletes_the_file()
    {
        Serve();
        await FailsAsync(DownloadErrorKind.ChecksumMismatch, Request() with { Sha256 = new string('a', 64) });
        Assert.Empty(Directory.EnumerateFileSystemEntries(_sandbox.Folder));
    }

    [Fact]
    public async Task Different_size_is_refused_before_writing()
    {
        Serve();
        await FailsAsync(DownloadErrorKind.SizeMismatch, Request() with { Size = _content.Length + 1 });
        Assert.Equal(0, new FileInfo(Partial).Length);
    }

    [Theory]
    [InlineData(404, DownloadErrorKind.NotFound)]
    [InlineData(403, DownloadErrorKind.Forbidden)]
    [InlineData(407, DownloadErrorKind.ProxyAuthentication)]
    [InlineData(400, DownloadErrorKind.Server)]
    public async Task Final_answers_are_not_retried(int status, DownloadErrorKind kind)
    {
        Serve().Failures.Enqueue(status);
        await FailsAsync(kind, Request());
        Assert.Single(_server.Requests);
    }

    [Fact]
    public async Task Retries_stop_and_keep_what_was_received()
    {
        var file = Serve();
        file.Cuts.Enqueue(1_000_000);
        await FailsAsync(DownloadErrorKind.Server, Request(), beforeRetry: () =>
        {
            for (var i = 0; i < 10; i++)
            {
                file.Failures.Enqueue(500);
            }
        });
        Assert.Equal(1_000_000, FileDownloader.ReceivedBytes(Destination));
    }

    [Fact]
    public async Task Unreachable_server_is_a_network_error()
    {
        await _server.DisposeAsync();
        Serve();
        var error = await FailsAsync(DownloadErrorKind.Network, Request());
        Assert.Equal("Serveur injoignable : vérifiez la connexion à Internet.", error.Message);
        Assert.True(error.CanRetry);
    }

    [Fact]
    public async Task Silent_server_is_given_up()
    {
        Serve().HangAfter = 0;
        var error = await FailsAsync(DownloadErrorKind.Network, Request(), Options() with { StallTimeout = TimeSpan.FromMilliseconds(150), RetryDelays = [TimeSpan.Zero] });
        Assert.Equal("Le serveur ne répond plus.", error.Message);
    }

    [Fact]
    public async Task Missing_space_is_reported_before_downloading()
    {
        Serve();
        var error = await FailsAsync(
            DownloadErrorKind.DiskFull, Request() with { ExtraSpace = 2L << 30 }, Options() with { FreeSpace = _ => 1L << 30 });
        Assert.Equal("Place insuffisante : il faut 2,0 Go, il reste 1,0 Go.", error.Message);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public async Task Disk_full_during_the_transfer_keeps_the_part()
    {
        Serve();
        var full = Options() with { OpenPart = path => new LimitedStream(path, 1_000_000), CheckpointBytes = 200_000 };
        await FailsAsync(DownloadErrorKind.DiskFull, Request(), full);
        Assert.InRange(FileDownloader.ReceivedBytes(Destination), 1, 1_000_000);

        await Create().DownloadAsync(Request());
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Length_may_be_unknown()
    {
        Serve().HideLength = true;
        await Create().DownloadAsync(Request() with { Size = null });
        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task Redirected_link_to_another_language_is_refused()
    {
        _server.Files["/link"] = new ServedFile { Content = [], Location = "/SERVER_EVAL_x64FRE_en-us.iso" };
        _server.Files["/SERVER_EVAL_x64FRE_en-us.iso"] = new ServedFile { Content = _content };
        var request = Request() with { Address = _server.Address + "/link", Language = "fr-FR" };

        var error = await FailsAsync(DownloadErrorKind.WrongLanguage, request);
        Assert.Equal("Le serveur propose une autre langue (en-US).", error.Message);

        await Create().DownloadAsync(request with { Language = "en-US" });
        Assert.True(File.Exists(Destination));
    }

    [Fact]
    public async Task Web_page_is_refused()
    {
        Serve().ContentType = "text/html; charset=utf-8";
        await FailsAsync(DownloadErrorKind.InvalidAddress, Request());
    }

    [Theory]
    [InlineData("http://serveur/x.iso", null, false, false)]
    [InlineData("http://serveur/x.iso", null, true, true)]
    [InlineData("https://serveur/x.iso", null, false, true)]
    [InlineData("https://serveur/x.iso", "abc", false, false)]
    [InlineData(@"\\serveur\iso\x.iso", null, false, true)]
    [InlineData("ftp://serveur/x.iso", null, true, false)]
    [InlineData("x.iso", null, true, false)]
    [InlineData("", null, true, false)]
    public void Addresses_are_checked(string address, string? sha256, bool insecure, bool accepted)
    {
        var message = FileDownloader.Check(new DownloadRequest { Address = address, Destination = "x", Sha256 = sha256, AllowInsecure = insecure });
        Assert.Equal(accepted, message is null);
        Assert.True(message is null || message.Length <= 120);
    }

    [Fact]
    public async Task Copies_from_a_folder_with_the_same_resume()
    {
        var source = _sandbox.At("source.iso");
        await File.WriteAllBytesAsync(source, _content);
        var request = Request() with { Address = source };
        await PauseAtAsync(1_000_000, request);
        Assert.InRange(FileDownloader.ReceivedBytes(Destination), 1_000_000, _content.Length);

        await Create().DownloadAsync(request, _progress);

        Assert.Equal(_content, await File.ReadAllBytesAsync(Destination));
        await FailsAsync(DownloadErrorKind.NotFound, request with { Address = _sandbox.At("absent.iso"), Destination = _sandbox.At("b.iso") });
    }

    [Fact]
    public async Task State_never_holds_the_query_of_an_address()
    {
        Serve("/image.iso?sig=secret");
        await PauseAtAsync(500_000, Request() with { Address = _server.Address + "/image.iso?sig=secret" });
        Assert.DoesNotContain("secret", await File.ReadAllTextAsync(Partial + ".json"));
    }

    [Fact]
    public async Task Same_file_cannot_be_downloaded_twice_at_once()
    {
        Serve().HangAfter = 100_000;
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var first = Create().DownloadAsync(Request(), new Watcher(_ => started.TrySetResult()), stop.Token);
        await started.Task;

        await FailsAsync(DownloadErrorKind.InUse, Request());

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
    }

    private ServedFile Serve(string path = Path)
    {
        var file = new ServedFile { Content = _content };
        _server.Files[path] = file;
        return file;
    }

    private DownloadRequest Request() => new()
    {
        Address = _server.Address + Path,
        Destination = Destination,
        Size = _content.Length,
        Sha256 = DownloadSandbox.Sha256(_content),
    };

    private static FileDownloaderOptions Options() => new()
    {
        RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
        ProgressInterval = TimeSpan.Zero,
        FreeSpace = _ => null,
    };

    private FileDownloader Create(FileDownloaderOptions? options = null) => new(_client, options ?? Options());

    private async Task PauseAtAsync(long bytes, DownloadRequest? request = null, FileDownloader? downloader = null)
    {
        using var pause = new CancellationTokenSource();
        var watcher = new Watcher(p =>
        {
            if (p.Stage == DownloadStage.Download && p.Bytes >= bytes)
            {
                pause.Cancel();
            }
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => (downloader ?? Create()).DownloadAsync(request ?? Request(), watcher, pause.Token));
    }

    private async Task<DownloadException> FailsAsync(DownloadErrorKind kind, DownloadRequest request, FileDownloaderOptions? options = null, Action? beforeRetry = null)
    {
        var watcher = new Watcher(p =>
        {
            if (p.Notice is not null)
            {
                beforeRetry?.Invoke();
                beforeRetry = null;
            }
        });
        var error = await Assert.ThrowsAsync<DownloadException>(() => Create(options).DownloadAsync(request, watcher));
        Assert.Equal(kind, error.Kind);
        Assert.InRange(error.Message.Length, 1, 120);
        return error;
    }

    private sealed class Watcher(Action<DownloadProgress> action) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => action(value);
    }

    /// <summary>Disque plein après un nombre d'octets.</summary>
    private sealed class LimitedStream(string path, long limit) : FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            Position + buffer.Length > limit
                ? ValueTask.FromException(new IOException("plein", unchecked((int)0x80070070)))
                : base.WriteAsync(buffer, cancellationToken);
    }
}
