using System.Net;
using System.Text;
using Ntlike.Cli.Commands.Deploy;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Requête reçue par le faux serveur FOG.</summary>
internal sealed record FogRequest(string Method, string Route, string Query, string? Authorization, string? Body)
{
    public string Call => $"{Method} {Route}";
}

/// <summary>
/// Faux serveur FOG : répond selon « MÉTHODE route » (route relative à <c>/fog/api/v1/</c>) et mémorise les requêtes.
/// Plusieurs réponses pour une même route sont servies dans l'ordre, la dernière étant répétée ; une route inconnue répond 404.
/// </summary>
internal sealed class FakeFogServer : HttpMessageHandler, IFogClientFactory
{
    public const string Url = "https://fog.exemple.local/fog";
    private const string ApiPrefix = "/fog/api/v1/";

    private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _routes = new(StringComparer.Ordinal);

    public List<FogRequest> Requests { get; } = [];

    /// <summary>Options reçues du dernier client créé.</summary>
    public FogApiClientOptions? Options { get; private set; }

    /// <summary>Appelé avant chaque réponse (annulation pendant une requête…).</summary>
    public Action<FogRequest>? BeforeResponse { get; set; }

    public IEnumerable<string> Calls => Requests.Select(r => r.Call);

    public FakeFogServer On(string call, string json, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json") =>
        On(call, () => new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, mediaType) });

    public FakeFogServer On(string call, Func<HttpResponseMessage> respond)
    {
        if (!_routes.TryGetValue(call, out var responses))
        {
            _routes[call] = responses = new Queue<Func<HttpResponseMessage>>();
        }

        responses.Enqueue(respond);
        return this;
    }

    public FakeFogServer Fails(string call, HttpStatusCode status, string code, string detail) =>
        On(call, $$"""{"title":"Erreur","status":{{(int)status}},"detail":"{{detail}}","code":"{{code}}"}""", status, "application/problem+json");

    public Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken)
    {
        Options = options;
        return Task.FromResult(new FogApiClient(options with { Delay = (_, token) => token.IsCancellationRequested ? Task.FromCanceled(token) : Task.CompletedTask }, this, disposeHandler: false));
    }

    /// <summary>Session de l'interface web rendue aux commandes.</summary>
    public FogWebSession? WebSession { get; set; }

    /// <summary>Autorité publiée par le serveur ; null = aucune.</summary>
    public FogPublishedAuthority? Authority { get; set; }

    public Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) => Task.FromResult(WebSession);

    public Task<FogPublishedAuthority> ReadAuthorityAsync(FogServerAddress server, CancellationToken cancellationToken) =>
        Authority is null ? throw new HttpRequestException("404") : Task.FromResult(Authority);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        var recorded = new FogRequest(
            request.Method.Method,
            path.StartsWith(ApiPrefix, StringComparison.Ordinal) ? path[ApiPrefix.Length..] : path,
            Uri.UnescapeDataString(request.RequestUri.Query.TrimStart('?')),
            request.Headers.Authorization?.ToString(),
            request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        Requests.Add(recorded);
        BeforeResponse?.Invoke(recorded);
        cancellationToken.ThrowIfCancellationRequested();
        if (!_routes.TryGetValue(recorded.Call, out var responses))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent($$"""{"title":"Not Found","status":404,"detail":"{{recorded.Call}}","code":"route.not_found"}""", Encoding.UTF8, "application/problem+json"),
            };
        }

        return (responses.Count > 1 ? responses.Dequeue() : responses.Peek())();
    }
}
