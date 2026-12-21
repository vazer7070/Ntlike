using System.Net;
using System.Text;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Requête reçue par le faux serveur (corps lu au moment de l'envoi).</summary>
internal sealed record RecordedRequest(
    HttpMethod Method,
    Uri Uri,
    string Route,
    string Query,
    IReadOnlyDictionary<string, string> Headers,
    string? Body,
    byte[]? BodyBytes)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;
}

/// <summary>
/// Faux serveur FOG : gestionnaire HTTP qui enregistre les requêtes et répond selon des routes relatives à
/// <c>/fog/api/v1/</c>. Une route enregistrée avec <c>?</c> doit correspondre aussi à la chaîne de requête (décodée).
/// Les routes inconnues répondent 404 <c>route.not_found</c>.
/// </summary>
internal sealed class FakeFogServer : HttpMessageHandler
{
    public const string ServerUrl = "https://fog.example.test/fog";
    public const string ApiPrefix = "/fog/api/v1/";

    private readonly List<(HttpMethod Method, string Route, Func<RecordedRequest, HttpResponseMessage> Respond)> _routes = [];

    public List<RecordedRequest> Requests { get; } = [];

    public bool Disposed { get; private set; }

    public IEnumerable<RecordedRequest> To(HttpMethod method, string route) =>
        Requests.Where(r => r.Method == method && (r.Route == route || r.Route + "?" + r.Query == route));

    public FakeFogServer On(HttpMethod method, string route, Func<RecordedRequest, HttpResponseMessage> respond)
    {
        _routes.Add((method, route, respond));
        return this;
    }

    public FakeFogServer OnJson(HttpMethod method, string route, string json, HttpStatusCode status = HttpStatusCode.OK) =>
        On(method, route, _ => Json(json, status));

    /// <summary>Réponses successives ; la dernière est répétée.</summary>
    public FakeFogServer OnSequence(HttpMethod method, string route, params Func<HttpResponseMessage>[] responses)
    {
        var index = 0;
        return On(method, route, _ => responses[Math.Min(index++, responses.Length - 1)]());
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Problem(HttpStatusCode status, string code, string title, string? detail = null, string? requestId = null)
    {
        var body = $$"""{"type":"https://docs.fogproject.org/errors/{{code}}","title":"{{title}}","status":{{(int)status}},"detail":{{(detail is null ? "null" : "\"" + detail + "\"")}},"instance":"urn:fog:request:{{requestId ?? "r-1"}}","code":"{{code}}"}""";
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8) };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/problem+json");
        if (requestId is not null)
        {
            response.Headers.TryAddWithoutValidation("FOG-Request-Id", requestId);
        }

        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(", ", header.Value);
        }

        string? body = null;
        byte[]? bytes = null;
        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }

            bytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            body = Encoding.UTF8.GetString(bytes);
        }

        var uri = request.RequestUri ?? throw new InvalidOperationException("URI absente.");
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var route = path.StartsWith(ApiPrefix, StringComparison.Ordinal) ? path[ApiPrefix.Length..] : path;
        var query = Uri.UnescapeDataString(uri.Query.TrimStart('?'));
        var recorded = new RecordedRequest(request.Method, uri, route, query, headers, body, bytes);
        Requests.Add(recorded);

        // Les routes qui précisent une chaîne de requête sont prioritaires sur la route seule.
        var candidates = _routes
            .Where(r => r.Method == request.Method)
            .OrderBy(r => r.Route.Contains('?', StringComparison.Ordinal) ? 0 : 1);
        foreach (var (_, pattern, respond) in candidates)
        {
            var matches = pattern.Contains('?', StringComparison.Ordinal)
                ? pattern == route + "?" + query
                : pattern == route;
            if (matches)
            {
                var response = respond(recorded);
                response.RequestMessage = request;
                return response;
            }
        }

        return Problem(HttpStatusCode.NotFound, "route.not_found", "Not Found", $"{request.Method} {route}");
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }
}

/// <summary>Horloge manuelle.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}
