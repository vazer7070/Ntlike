using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>Média WinPE enregistré dans FOG (Imaging &gt; Boot &gt; WinPE Boot Media).</summary>
/// <param name="Id">Identifiant, à donner à une entrée de menu (<c>winpeID</c>).</param>
/// <param name="Name">Nom.</param>
/// <param name="Description">Description.</param>
public sealed record FogWinPEMedia(int Id, string Name, string? Description);

/// <summary>Empreintes SHA-256 des fichiers d'un média WinPE ; null pour un fichier que le serveur n'a pas.</summary>
public sealed record FogWinPEHashes(string? Bcd, string? BootSdi, string? BootWim)
{
    /// <summary>Les trois fichiers sont sur le serveur.</summary>
    public bool IsComplete => Bcd is not null && BootSdi is not null && BootWim is not null;
}

/// <summary>Fichier d'un média WinPE à envoyer.</summary>
/// <param name="Name">Nom du fichier.</param>
/// <param name="Open">Ouvre le fichier en lecture.</param>
public sealed record FogWinPEFile(string Name, Func<Stream> Open);

/// <summary>Place disponible d'un nœud de stockage, en octets.</summary>
public sealed record FogDiskSpace(long Free, long Used)
{
    public long Total => Free + Used;
}

/// <summary>
/// Session de l'interface web de FOG, ouverte avec un compte de FOG. Elle sert à ce que l'API ne permet pas : envoyer un WinPE,
/// lire les snapins d'un groupe, donner des groupes à un profil d'inscription, lire la place disponible.
/// Aucun mot de passe ni jeton n'est journalisé ni inclus dans les messages.
/// </summary>
public sealed partial class FogWebSession : IDisposable
{
    private readonly HttpClient _http;
    private readonly FogServerAddress _server;
    private readonly bool _pinned;
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private string? _csrf;

    private FogWebSession(FogApiClientOptions options, HttpMessageHandler? handler)
    {
        _server = options.Server;
        _pinned = options.EffectivePinnedFingerprint is not null;
        if (handler is null)
        {
            var own = FogApiClient.CreateHandler(options);
            own.UseCookies = false;
            handler = own;
            _http = new HttpClient(handler, disposeHandler: true);
        }
        else
        {
            _http = new HttpClient(handler, disposeHandler: false);
        }

        // Un WinPE pèse plusieurs centaines de Mo : l'annulation est laissée à l'appelant.
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd(options.UserAgent);
    }

    /// <summary>Ouvre une session avec un compte de FOG.</summary>
    /// <param name="options">Serveur, épinglage et résolution des secrets.</param>
    /// <param name="userName">Compte de FOG.</param>
    /// <param name="password">Mot de passe.</param>
    /// <param name="handler">Gestionnaire HTTP (tests) ; null = celui du serveur configuré.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="InvalidOperationException">Serveur en HTTP, compte ou mot de passe absent.</exception>
    /// <exception cref="FogApiException">Compte refusé.</exception>
    public static async Task<FogWebSession> SignInAsync(
        FogApiClientOptions options,
        string userName,
        SecretValue password,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        if (!options.Server.IsHttps)
        {
            throw new InvalidOperationException("L'interface web de FOG n'est utilisée qu'en HTTPS : le mot de passe serait envoyé en clair.");
        }

        var secret = options.Secrets.Resolve(password, "Mot de passe du compte FOG");
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidOperationException("Mot de passe du compte FOG vide.");
        }

        if (options.PinnedCaFingerprint is { } fingerprint && options.PinnedCaCertificate is null && handler is null)
        {
            options = options with { PinnedCaCertificate = await FogApiClient.DownloadPinnedCaAsync(options.Server, fingerprint, null, cancellationToken).ConfigureAwait(false) };
        }

        var session = new FogWebSession(options, handler);
        try
        {
            var page = await session.GetTextAsync("management/index.php", cancellationToken).ConfigureAwait(false);
            session._csrf = CsrfToken().Match(page) is { Success: true } match
                ? match.Groups[1].Value
                : throw new FogApiException(HttpStatusCode.OK, null, "Page de connexion inattendue", "L'interface web de FOG n'a pas la forme attendue (FOG 1.8).");
            await session.PostAsync(
                "management/index.php?node=home&sub=login",
                [new("uname", userName.Trim()), new("upass", secret), new("login", "1")],
                cancellationToken).ConfigureAwait(false);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>Session du compte configuré dans le preset ; null si aucun compte n'est renseigné.</summary>
    public static async Task<FogWebSession?> FromPresetAsync(
        FogPublishOptions publish,
        FogApiClientOptions options,
        HttpMessageHandler? handler = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return HasAccount(publish)
            ? await SignInAsync(options, publish.UserName!, publish.Password!, handler, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Le preset donne un compte de l'interface web.</summary>
    public static bool HasAccount(FogPublishOptions publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return !string.IsNullOrWhiteSpace(publish.UserName) && publish.Password is { IsEmpty: false };
    }

    // ----- WinPE -----

    /// <summary>Médias WinPE du serveur.</summary>
    public async Task<IReadOnlyList<FogWinPEMedia>> ListWinPEAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync("management/index.php?node=winpe&sub=getWinpeList", cancellationToken).ConfigureAwait(false);
        var result = new List<FogWinPEMedia>();
        foreach (var row in Rows(document.RootElement))
        {
            if (Number(row, "id") is { } id && Text(row, "name") is { Length: > 0 } name)
            {
                result.Add(new FogWinPEMedia(id, WebUtility.HtmlDecode(Tags().Replace(name, string.Empty)).Trim(), Text(row, "description")));
            }
        }

        return result;
    }

    /// <summary>Empreintes des fichiers d'un média WinPE.</summary>
    public async Task<FogWinPEHashes> ReadWinPEHashesAsync(int id, CancellationToken cancellationToken = default)
    {
        var page = await GetTextAsync("management/index.php?node=winpe&sub=edit&id=" + Number(id), cancellationToken).ConfigureAwait(false);
        return ParseWinPEHashes(page);
    }

    /// <summary>L'empreinte de chaque fichier est affichée dans le paragraphe qui suit son champ d'envoi ; la page contient aussi des jetons de même forme.</summary>
    internal static FogWinPEHashes ParseWinPEHashes(string page)
    {
        var fields = WinPEField().Matches(page);
        string? Hash(string field)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                if (fields[i].Groups[1].Value == field)
                {
                    var start = fields[i].Index;
                    var limit = i + 1 < fields.Count ? fields[i + 1].Index : page.Length;
                    var end = page.IndexOf("</p>", start, limit - start, StringComparison.OrdinalIgnoreCase);
                    if (end < 0)
                    {
                        return null;
                    }

                    var match = Sha256().Match(page, start, end - start);
                    return match.Success ? match.Value.ToLowerInvariant() : null;
                }
            }

            return null;
        }

        return new FogWinPEHashes(Hash("winpebcd"), Hash("winpesdi"), Hash("winpewim"));
    }

    /// <summary>
    /// Crée un média WinPE, ou remplace les fichiers donnés du média <paramref name="id"/>. Un fichier null n'est pas envoyé (en
    /// création, les trois sont nécessaires).
    /// </summary>
    public async Task SaveWinPEAsync(
        int? id,
        string name,
        string? description,
        FogWinPEFile? bcd,
        FogWinPEFile? bootSdi,
        FogWinPEFile? bootWim,
        IProgress<long>? sentBytes = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var streams = new List<Stream>();
        try
        {
            using var form = new MultipartFormDataContent();
            if (id is not null)
            {
                form.Add(FogApiClient.TextPart("tab", "winpe-general"));
            }

            form.Add(FogApiClient.TextPart("winpe", name));
            form.Add(FogApiClient.TextPart("description", description ?? string.Empty));
            foreach (var (field, file) in new[] { ("winpebcd", bcd), ("winpesdi", bootSdi), ("winpewim", bootWim) })
            {
                if (file is not null)
                {
                    var stream = file.Open();
                    streams.Add(stream);
                    form.Add(FogApiClient.FilePart(field, file.Name, sentBytes is null ? stream : new CountingStream(stream, sentBytes)));
                }
            }

            var route = id is { } existing
                ? "management/index.php?node=winpe&sub=edit&id=" + Number(existing)
                : "management/index.php?node=winpe&sub=add";
            using var request = NewRequest(HttpMethod.Post, route);
            request.Content = form;
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var stream in streams)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // ----- Associations illisibles par l'API -----

    /// <summary>Identifiants des snapins associés à un groupe.</summary>
    public Task<IReadOnlyList<int>> ListGroupSnapinIdsAsync(int groupId, CancellationToken cancellationToken = default) =>
        ListAssociatedAsync("management/index.php?node=group&sub=getSnapinsList&id=" + Number(groupId), cancellationToken);

    /// <summary>Identifiants des groupes que donne un profil d'inscription.</summary>
    public Task<IReadOnlyList<int>> ListProfileGroupIdsAsync(int profileId, CancellationToken cancellationToken = default) =>
        ListAssociatedAsync("management/index.php?node=regprofile&sub=getGroupsList&id=" + Number(profileId), cancellationToken);

    /// <summary>Ajoute des groupes à un profil d'inscription.</summary>
    public Task AddProfileGroupsAsync(int profileId, IEnumerable<int> groupIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(groupIds);
        var form = new List<KeyValuePair<string, string>> { new("tab", "regprofile-group"), new("confirmadd", "1") };
        form.AddRange(groupIds.Distinct().Select(g => new KeyValuePair<string, string>("additems[]", Number(g))));
        return PostAsync("management/index.php?node=regprofile&sub=edit&id=" + Number(profileId), form, cancellationToken);
    }

    // ----- Stockage -----

    /// <summary>Place disponible du dossier des images d'un nœud ; null si le nœud ne répond pas.</summary>
    public async Task<FogDiskSpace?> ReadDiskSpaceAsync(FogStorageNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Id is not { } id)
        {
            return null;
        }

        try
        {
            // Le serveur interroge le nœud ; status/freespace.php ne parle que de la machine qui répond.
            using var document = await GetJsonAsync("management/index.php?node=home&sub=diskusage&id=" + Number(id), cancellationToken).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.TryGetProperty("error", out _)
                && Size(document.RootElement, "free") is { } free && Size(document.RootElement, "used") is { } used
                ? new FogDiskSpace(free, used)
                : null;
        }
        catch (FogApiException)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    // ----- Requêtes -----

    private async Task<IReadOnlyList<int>> ListAssociatedAsync(string route, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync(route, cancellationToken).ConfigureAwait(false);
        return Rows(document.RootElement)
            .Where(r => string.Equals(Text(r, "association"), "associated", StringComparison.OrdinalIgnoreCase))
            .Select(r => Number(r, "id"))
            .OfType<int>()
            .ToList();
    }

    private async Task PostAsync(string route, IEnumerable<KeyValuePair<string, string>> form, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, route);
        request.Content = new FormUrlEncodedContent(form);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> GetTextAsync(string route, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, route);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument> GetJsonAsync(string route, CancellationToken cancellationToken)
    {
        var text = await GetTextAsync(route, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new FogApiException(HttpStatusCode.OK, null, "Réponse illisible", "L'interface web de FOG n'a pas répondu comme attendu : le compte n'a peut-être pas ce droit.", innerException: ex);
        }
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string route)
    {
        var request = new HttpRequestMessage(method, new Uri(_server.ServerUrl + "/" + route));
        if (_cookies.Count > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value)));
        }

        if (_csrf is not null)
        {
            request.Headers.TryAddWithoutValidation("X-CSRF-Token", _csrf);
            request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        }

        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw FogConnectionException.FromRequest(_server, ex, null, _pinned);
        }

        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                var pair = cookie.Split(';', 2)[0];
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals > 0)
                {
                    _cookies[pair[..equals].Trim()] = pair[(equals + 1)..].Trim();
                }
            }
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                throw new FogApiException(response.StatusCode, null, "Redirection", "L'interface web de FOG redirige la requête : session refusée ou adresse incorrecte.");
            }

            throw await FogApiException.FromResponseAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    private static IEnumerable<JsonElement> Rows(JsonElement root)
    {
        var rows = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;
        return rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList() : [];
    }

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Number(JsonElement row, string name) => Size(row, name) is { } value and > 0 and <= int.MaxValue ? (int)value : null;

    private static long? Size(JsonElement row, string name) => row.TryGetProperty(name, out var value)
        ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => (long)number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => (long)number,
            _ => null,
        }
        : null;

    private static string Number(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        return value.ToString(CultureInfo.InvariantCulture);
    }

    [GeneratedRegex("name=\"csrf-token\"\\s+content=\"([0-9A-Za-z]+)\"")]
    private static partial Regex CsrfToken();

    [GeneratedRegex("name=\"(winpebcd|winpesdi|winpewim)\"")]
    private static partial Regex WinPEField();

    [GeneratedRegex("(?<![0-9A-Fa-f])[0-9A-Fa-f]{64}(?![0-9A-Fa-f])")]
    private static partial Regex Sha256();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    /// <summary>Flux de lecture qui signale les octets envoyés.</summary>
    private sealed class CountingStream(Stream inner, IProgress<long> progress) : Stream
    {
        private long _read;

        public override bool CanRead => true;

        public override bool CanSeek => inner.CanSeek;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            _read += read;
            progress.Report(_read);
            return read;
        }
    }
}
