using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.Downloads;

/// <summary>Demande reçue par <see cref="TestHttpServer"/>.</summary>
internal sealed record ServedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>Fichier servi, avec les défauts à simuler.</summary>
internal sealed class ServedFile
{
    public required byte[] Content { get; set; }

    public string? ETag { get; set; } = "\"v1\"";

    /// <summary>Le serveur accepte <c>Range</c>.</summary>
    public bool AcceptRanges { get; set; } = true;

    /// <summary>Renvoie la plage demandée même si la version a changé.</summary>
    public bool IgnoreIfRange { get; set; }

    /// <summary>Codes d'erreur renvoyés avant de servir le fichier.</summary>
    public Queue<int> Failures { get; } = new();

    /// <summary>Nombre d'octets envoyés avant de couper la connexion, une valeur par demande.</summary>
    public Queue<int> Cuts { get; } = new();

    /// <summary>Se met en attente après ces octets, jusqu'à la fermeture.</summary>
    public int? HangAfter { get; set; }

    public string ContentType { get; set; } = "application/octet-stream";

    public string? Location { get; set; }

    public string? Disposition { get; set; }

    /// <summary>Omet <c>Content-Length</c>.</summary>
    public bool HideLength { get; set; }
}

/// <summary>Petit serveur HTTP local (aucune réservation d'adresse ni droit particulier).</summary>
internal sealed class TestHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly List<Task> _clients = [];

    public TestHttpServer()
    {
        _listener.Start();
        Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _loop = AcceptAsync();
    }

    public string Address { get; }

    public Dictionary<string, ServedFile> Files { get; } = new(StringComparer.Ordinal);

    public List<ServedRequest> Requests { get; } = [];

    /// <summary>Client identique à celui du programme, sans le proxy du poste.</summary>
    public static HttpClient CreateClient() => DownloadHttp.Configure(new HttpClient(new SocketsHttpHandler { UseProxy = false }));

    /// <summary>
    /// Client qui trouve sur ce serveur toutes les adresses d'Internet (<c>https://hôte/chemin</c> → <c>/hôte/chemin</c>) : aucune demande ne
    /// sort du poste, même après une redirection.
    /// </summary>
    public HttpClient CreateMirror(bool followRedirects) => DownloadHttp.Configure(new HttpClient(new MirrorHandler(Address, followRedirects)));

    /// <summary>Sert un texte à une adresse d'Internet.</summary>
    public void Serve(string address, string text) => Files[PathOf(address)] = new ServedFile { Content = Encoding.UTF8.GetBytes(text), ContentType = "text/html" };

    /// <summary>Redirige une adresse d'Internet.</summary>
    public void Redirect(string address, string target) => Files[PathOf(address)] = new ServedFile { Content = [], Location = target };

    /// <summary>Nombre de demandes reçues pour une adresse d'Internet.</summary>
    public int Hits(string address)
    {
        lock (Requests)
        {
            return Requests.Count(r => r.Path == PathOf(address));
        }
    }

    public static string PathOf(string address) => new Uri(address) is var uri ? "/" + uri.Host + uri.PathAndQuery : string.Empty;

    public async ValueTask DisposeAsync()
    {
        if (_loop.IsCompleted)
        {
            return;
        }

        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        await Task.WhenAll(_clients);
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _clients.Add(ServeAsync(client));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Arrêt du serveur.
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            await using var stream = client.GetStream();
            var request = await ReadAsync(stream);
            ServedFile? file;
            lock (Requests)
            {
                Requests.Add(request);
                Files.TryGetValue(request.Path, out file);
            }

            await AnswerAsync(stream, request, file);
            client.Client.Shutdown(SocketShutdown.Send);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            // Le client a fermé la connexion.
        }
    }

    private async Task<ServedRequest> ReadAsync(NetworkStream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (bytes.Count < 4 || !bytes[^4..].SequenceEqual("\r\n\r\n"u8.ToArray()))
        {
            if (await stream.ReadAsync(one, _stop.Token) == 0)
            {
                throw new IOException("Connexion fermée.");
            }

            bytes.Add(one[0]);
        }

        var lines = Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).ToDictionary(p => p[0], p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var body = new byte[headers.TryGetValue("Content-Length", out var length) ? int.Parse(length, CultureInfo.InvariantCulture) : 0];
        await stream.ReadExactlyAsync(body, _stop.Token);
        var start = lines[0].Split(' ');
        return new ServedRequest(start[0], start[1], headers, Encoding.UTF8.GetString(body));
    }

    private async Task AnswerAsync(NetworkStream stream, ServedRequest request, ServedFile? file)
    {
        var failure = 0;
        if (file is null || file.Failures.TryDequeue(out failure))
        {
            await HeadAsync(stream, file is null ? 404 : failure, "Content-Length: 0");
            return;
        }

        if (file.Location is not null)
        {
            await HeadAsync(stream, 302, "Content-Length: 0", "Location: " + file.Location);
            return;
        }

        var offset = 0;
        var status = 200;
        var extra = new List<string> { "Content-Type: " + file.ContentType };
        if (file.ETag is not null)
        {
            extra.Add("ETag: " + file.ETag);
        }

        if (file.Disposition is not null)
        {
            extra.Add("Content-Disposition: " + file.Disposition);
        }

        if (file.AcceptRanges && request.Header("Range") is { } range && (file.IgnoreIfRange || request.Header("If-Range") is not { } condition || condition == file.ETag))
        {
            offset = int.Parse(range["bytes=".Length..^1], CultureInfo.InvariantCulture);
            if (offset >= file.Content.Length)
            {
                await HeadAsync(stream, 416, "Content-Length: 0", $"Content-Range: bytes */{file.Content.Length}");
                return;
            }

            status = 206;
            extra.Add($"Content-Range: bytes {offset}-{file.Content.Length - 1}/{file.Content.Length}");
        }

        if (!file.HideLength)
        {
            extra.Add($"Content-Length: {file.Content.Length - offset}");
        }

        await HeadAsync(stream, status, [.. extra]);
        var count = file.Content.Length - offset;
        if (file.Cuts.TryDequeue(out var cut))
        {
            count = Math.Min(count, cut);
        }

        if (file.HangAfter is { } hang)
        {
            await stream.WriteAsync(file.Content.AsMemory(offset, Math.Min(count, hang)), _stop.Token);
            await Task.Delay(Timeout.Infinite, _stop.Token);
        }

        await stream.WriteAsync(file.Content.AsMemory(offset, count), _stop.Token);
    }

    private async Task HeadAsync(NetworkStream stream, int status, params string[] headers) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nConnection: close\r\n{string.Join("\r\n", headers)}\r\n\r\n"), _stop.Token);
}

/// <summary>Envoie chaque demande au serveur d'essai ; les adresses qui y mènent déjà restent telles quelles.</summary>
internal sealed class MirrorHandler(string server, bool followRedirects) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var address = request.RequestUri!;
        for (var hop = 0; ; hop++)
        {
            using var copy = new HttpRequestMessage(request.Method, address.AbsoluteUri.StartsWith(server, StringComparison.Ordinal) ? address.AbsoluteUri : server + TestHttpServer.PathOf(address.AbsoluteUri));
            foreach (var header in request.Headers)
            {
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            var response = await base.SendAsync(copy, cancellationToken);
            response.RequestMessage = new HttpRequestMessage(request.Method, address);

            // Le vrai client écrit lui aussi dans la demande l'adresse qui a répondu.
            request.RequestUri = address;
            if (!followRedirects || response.Headers.Location is not { } location || hop == 10)
            {
                return response;
            }

            address = new Uri(address, location);
            response.Dispose();
        }
    }
}

/// <summary>Dossier temporaire et contenus d'essai.</summary>
internal sealed class DownloadSandbox : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("ntlike-dl-").FullName;

    public string At(string name) => Path.Combine(Folder, name);

    public static byte[] RandomBytes(int size, int seed = 1)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    /// <summary>Contenu aléatoire portant la signature d'une image ISO.</summary>
    public static byte[] Iso(int size = 600_000, int seed = 1)
    {
        var bytes = RandomBytes(size, seed);
        "\u0001CD001"u8.CopyTo(bytes.AsSpan(0x8000));
        return bytes;
    }

    /// <summary>En-tête WIM suivi d'un XML.</summary>
    public static byte[] Wim(string xml = "<WIM></WIM>", int size = 100_000)
    {
        var bytes = RandomBytes(size);
        var text = Encoding.Unicode.GetBytes(xml);
        "MSWIM\0\0\0"u8.CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(72), (long)text.Length | (2L << 56));
        BitConverter.TryWriteBytes(bytes.AsSpan(80), 5000L);
        text.CopyTo(bytes, 5000);
        return bytes;
    }

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Sha1(byte[] data) => Convert.ToHexStringLower(SHA1.HashData(data));

    public void Dispose() => TestFolder.Delete(Folder);
}

/// <summary>Horloge avancée à la main.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _ticks = 1;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero).AddTicks(_ticks);

    public void Advance(TimeSpan duration) => _ticks += duration.Ticks;
}
