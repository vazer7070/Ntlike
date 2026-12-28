using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Deployment.Fog;

/// <summary>
/// Client de l'API REST v1 de FOG Project 1.8 (<c>https://&lt;serveur&gt;/fog/api/v1/</c>).
/// Authentification par jeton porteur, OAuth 2 <c>client_credentials</c> (jeton en cache) ou paire historique ;
/// identifiants refusés en HTTP sauf <see cref="FogApiClientOptions.AllowInsecureHttp"/> ; épinglage facultatif de la racine
/// de FOG (SHA-256) ; erreurs RFC 9457 traduites en <see cref="FogApiException"/>, échecs de connexion en
/// <see cref="FogConnectionException"/> ; nouvelles tentatives sur 429/503.
/// Aucun jeton n'est journalisé ni inclus dans les messages.
/// </summary>
public sealed partial class FogApiClient : IDisposable
{
    private static readonly HashSet<int> ImageTaskTypes =
    [
        FogTaskTypes.Deploy, FogTaskTypes.Capture, FogTaskTypes.Multicast,
        FogTaskTypes.DeployDebug, FogTaskTypes.CaptureDebug, FogTaskTypes.DeployNoSnapins,
    ];

    /// <summary>Nombre maximal de pages lues pour une liste complète (garde-fou).</summary>
    internal const int MaxPages = 200;

    /// <summary>Débit d'envoi en dessous duquel un transfert est abandonné, en octets par seconde.</summary>
    private const long MinimumUploadRate = 128 * 1024;

    private readonly HttpClient _http;
    private readonly FogApiClientOptions _options;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _staticSecret;
    private string? _staticSecret2;
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiry;
    private volatile RefusedCertificate? _refusedCertificate;

    /// <param name="options">Configuration.</param>
    /// <param name="handler">Gestionnaire HTTP (tests, proxy) ; null = <see cref="CreateHandler"/>.</param>
    /// <param name="disposeHandler">Libère <paramref name="handler"/> avec le client.</param>
    /// <exception cref="InvalidOperationException">Identifiants configurés pour un serveur HTTP sans <see cref="FogApiClientOptions.AllowInsecureHttp"/>.</exception>
    public FogApiClient(FogApiClientOptions options, HttpMessageHandler? handler = null, bool disposeHandler = true)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (!options.Server.IsHttps && options.Credentials is not null)
        {
            if (!options.AllowInsecureHttp)
            {
                throw new InvalidOperationException(
                    $"{options.Server} : NTLike n'envoie les identifiants de l'API qu'en HTTPS, sauf si le preset accepte http.");
            }

            Warn($"Identifiants de l'API envoyés en clair (HTTP) à {options.Server}.");
            if (options.Credentials is FogOAuthClientCredentials)
            {
                Warn("FOG refuse l'authentification OAuth en HTTP.");
            }
        }

        if (options.IgnoreCertificateErrors && options.EffectivePinnedFingerprint is null && handler is null)
        {
            Warn("Certificat du serveur FOG non vérifié.");
        }

        var effectiveHandler = handler ?? RecordCertificateErrors(CreateHandler(options));
        _http = new HttpClient(effectiveHandler, handler is null || disposeHandler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.TryParseAdd(options.UserAgent);
    }

    /// <summary>Adresse du serveur.</summary>
    public FogServerAddress Server => _options.Server;

    /// <summary>Client configuré d'après le preset.</summary>
    public static FogApiClient FromPreset(FogOptions options, ISecretResolver? secrets = null, HttpMessageHandler? handler = null, Action<string>? warning = null) =>
        new(FogApiClientOptions.FromPreset(options, secrets, warning), handler);

    /// <summary>
    /// Crée le client ; avec une empreinte épinglée sans certificat, télécharge d'abord la racine publiée par FOG
    /// (<c>management/other/ca.cert.der</c>) et vérifie son empreinte (<see cref="DownloadPinnedCaAsync"/>).
    /// </summary>
    public static async Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.PinnedCaFingerprint is { } fingerprint && options.PinnedCaCertificate is null && options.Server.IsHttps)
        {
            var root = await DownloadPinnedCaAsync(options.Server, fingerprint, null, cancellationToken).ConfigureAwait(false);
            options = options with { PinnedCaCertificate = root };
        }

        return new FogApiClient(options);
    }

    /// <summary>
    /// Gestionnaire HTTP : pas de redirection automatique (une API désactivée répond 308 vers l'interface), décompression,
    /// épinglage de la racine si une empreinte est configurée, sinon validation standard (ou aucune si
    /// <see cref="FogApiClientOptions.IgnoreCertificateErrors"/>).
    /// </summary>
    public static SocketsHttpHandler CreateHandler(FogApiClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
        if (options.EffectivePinnedFingerprint is { } fingerprint)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = FogCertificatePinning.CreateCallback(fingerprint, options.PinnedCaCertificate);
        }
        else if (options.IgnoreCertificateErrors)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
        }

        return handler;
    }

    /// <summary>Garde les erreurs du dernier certificat refusé : elles expliquent l'échec de la connexion (<see cref="FogConnectionException"/>).</summary>
    private SocketsHttpHandler RecordCertificateErrors(SocketsHttpHandler handler)
    {
        var validate = handler.SslOptions.RemoteCertificateValidationCallback;
        handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
        {
            var accepted = validate?.Invoke(sender, certificate, chain, errors) ?? errors == SslPolicyErrors.None;
            _refusedCertificate = accepted ? null : new RefusedCertificate(FogCertificatePinning.CompleteNameCheck(sender, certificate, errors));
            return accepted;
        };
        return handler;
    }

    /// <summary>
    /// Lit l'autorité de certification publiée par le serveur, <b>sans aucune preuve de son authenticité</b> : son empreinte est à
    /// comparer avec celle qu'affiche FOG (FOG Configuration &gt; Certificates, ligne Root) avant d'être épinglée
    /// (<see cref="FogOptions.CaFingerprint"/>). Aucun identifiant n'est envoyé.
    /// </summary>
    /// <param name="server">Serveur FOG.</param>
    /// <param name="handler">Gestionnaire (tests) ; null = gestionnaire acceptant tout certificat pour ce seul fichier.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="FogCertificateException">Certificat absent ou illisible.</exception>
    public static async Task<FogPublishedAuthority> ReadPublishedAuthorityAsync(FogServerAddress server, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        using var certificate = await DownloadCaAsync(server, handler, cancellationToken).ConfigureAwait(false);
        return Describe(certificate);
    }

    /// <summary>
    /// Télécharge la racine publiée par FOG (publique) sans validation TLS, puis vérifie son empreinte : un certificat dont
    /// l'empreinte diffère est refusé (<see cref="FogCertificateException"/>), ce qui rend le téléchargement sûr.
    /// </summary>
    /// <param name="server">Serveur FOG dont la racine est téléchargée.</param>
    /// <param name="fingerprint">Empreinte SHA-256 attendue de la racine.</param>
    /// <param name="handler">Gestionnaire (tests) ; null = gestionnaire acceptant tout certificat pour ce seul fichier.</param>
    /// <param name="cancellationToken">Annulation.</param>
    public static async Task<X509Certificate2> DownloadPinnedCaAsync(FogServerAddress server, string fingerprint, HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        var pin = FogCertificatePinning.NormalizeFingerprint(fingerprint);
        var certificate = await DownloadCaAsync(server, handler, cancellationToken).ConfigureAwait(false);
        if (!FogCertificatePinning.MatchesFingerprint(certificate, pin))
        {
            var actual = FogCertificatePinning.ComputeFingerprint(certificate);
            certificate.Dispose();
            throw new FogCertificateException(
                $"L'autorité publiée par {server} n'a pas l'empreinte attendue : {actual}.");
        }

        return certificate;
    }

    private static async Task<X509Certificate2> DownloadCaAsync(FogServerAddress server, HttpMessageHandler? handler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(server);
        var ownHandler = handler is null;
        handler ??= new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = static (_, _, _, _) => true },
        };
        using var http = new HttpClient(handler, ownHandler) { Timeout = TimeSpan.FromSeconds(30) };
        byte[] content;
        try
        {
            content = await http.GetByteArrayAsync(server.CaCertificateDerUri, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            var reason = ex.StatusCode is { } status ? $"réponse {(int)status}" : FogConnectionException.FromRequest(server, ex).Message;
            throw new FogCertificateException($"Certificat de l'autorité de FOG non téléchargé : {reason}", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FogCertificateException(
                $"Certificat de l'autorité de FOG non téléchargé : {FogConnectionException.FromTimeout(server, http.Timeout, ex).Message}", ex);
        }

        try
        {
            return FogCertificatePinning.LoadCertificate(content);
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new FogCertificateException("Le fichier ca.cert.der publié par FOG n'est pas un certificat valide.", ex);
        }
    }

    /// <summary>Libère le client HTTP interne et le verrou du jeton.</summary>
    public void Dispose()
    {
        _http.Dispose();
        _tokenLock.Dispose();
    }

    // ----- Serveur -----

    /// <summary>Informations publiques (version) : <c>GET system/info</c>, sans authentification.</summary>
    public Task<FogSystemInfo> GetSystemInfoAsync(CancellationToken cancellationToken = default) =>
        GetRequiredAsync<FogSystemInfo>("system/info", authenticate: false, cancellationToken);

    /// <summary>
    /// Identité du serveur FOG (nom, adresse, type d'installation) : <c>GET whoami</c>, forme renvoyée telle quelle. La route
    /// exige des identifiants valides mais ne dit rien de leur propriétaire.
    /// </summary>
    public async Task<JsonElement> WhoAmIAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetRequiredAsync<JsonDocument>("whoami", authenticate: true, cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }

    /// <summary>Teste la connexion : version publique, puis route protégée <c>whoami</c> si des identifiants sont configurés.</summary>
    public async Task<FogConnectionInfo> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var info = await GetSystemInfoAsync(cancellationToken).ConfigureAwait(false);
        JsonElement? identity = _options.Credentials is null ? null : await WhoAmIAsync(cancellationToken).ConfigureAwait(false);
        return new FogConnectionInfo(info.Version, identity);
    }

    // ----- Images -----

    /// <summary>Une page d'images (<c>GET image</c>) selon les critères donnés.</summary>
    public Task<FogPage<FogImage>> ListImagesAsync(FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogImage>("image", query, cancellationToken);

    /// <summary>Images dont le nom contient le texte donné (<c>GET image/search/{terme}</c>).</summary>
    public Task<FogPage<FogImage>> SearchImagesAsync(string term, CancellationToken cancellationToken = default) =>
        SearchAsync<FogImage>("image", term, image => [image.Name], cancellationToken);

    /// <summary>Image par identifiant ; null si absente (ou hors de portée : v1 répond alors 404).</summary>
    public Task<FogImage?> GetImageAsync(int id, CancellationToken cancellationToken = default) =>
        GetOrNullAsync<FogImage>("image/" + Id(id), cancellationToken);

    /// <summary>Image par nom exact (insensible à la casse) ; null si absente.</summary>
    public Task<FogImage?> FindImageByNameAsync(string name, CancellationToken cancellationToken = default) =>
        FindByNameAsync<FogImage>("image", name, i => i.Name, cancellationToken);

    /// <summary>Crée une image (<c>POST image</c>, 201) après validation locale.</summary>
    public Task<FogImage> CreateImageAsync(FogImageDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition.ValidateForCreate());
        return PostJsonAsync<FogImage>("image", definition.ToJson(), cancellationToken);
    }

    /// <summary>Mise à jour partielle (<c>PUT image/{id}</c>) : seuls les champs renseignés sont envoyés.</summary>
    public Task<FogImage> UpdateImageAsync(int id, FogImageDefinition changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return SendJsonAsync<FogImage>(HttpMethod.Put, "image/" + Id(id), changes.ToJson(), cancellationToken);
    }

    /// <summary>Supprime une image (<c>DELETE image/{id}</c>).</summary>
    public Task DeleteImageAsync(int id, CancellationToken cancellationToken = default) => DeleteRouteAsync("image/" + Id(id), cancellationToken);

    // ----- Hôtes -----

    /// <summary>Une page d'hôtes (<c>GET host</c>) selon les critères donnés.</summary>
    public Task<FogPage<FogHost>> ListHostsAsync(FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogHost>("host", query, cancellationToken);

    /// <summary>Hôtes dont le nom ou l'adresse MAC contient le texte donné (<c>GET host/search/{terme}</c>).</summary>
    public Task<FogPage<FogHost>> SearchHostsAsync(string term, CancellationToken cancellationToken = default) =>
        SearchAsync<FogHost>("host", term, host => [host.Name, host.PrimaryMac], cancellationToken);

    /// <summary>Hôte par identifiant ; null si absent.</summary>
    public Task<FogHost?> GetHostAsync(int id, CancellationToken cancellationToken = default) =>
        GetOrNullAsync<FogHost>("host/" + Id(id), cancellationToken);

    /// <summary>Hôte par nom exact (insensible à la casse) ; null si absent.</summary>
    public Task<FogHost?> FindHostByNameAsync(string name, CancellationToken cancellationToken = default) =>
        FindByNameAsync<FogHost>("host", name, h => h.Name, cancellationToken);

    /// <summary>
    /// Hôte possédant l'adresse MAC (correspondance exacte, association non en attente) :
    /// <c>GET macaddressassociation?filter=mac=…</c> puis <c>GET host/{hostID}</c>. Null si aucun.
    /// </summary>
    public async Task<FogHost?> FindHostByMacAsync(string mac, CancellationToken cancellationToken = default)
    {
        var normalized = FogMacAddress.Normalize(mac);
        bool Matches(string? address) => FogMacAddress.TryNormalize(address, out var value) && value == normalized;

        var associations = await ListAllRouteAsync<FogMacAddressAssociation>(
            "macaddressassociation", new FogQuery().Where("mac", normalized), cancellationToken, requireComplete: true).ConfigureAwait(false);
        var association = UniqueMatch(associations.Where(a => a.Pending != true && (a.Mac is null || Matches(a.Mac))), a => a.HostId);
        if (association?.HostId is not { } hostId)
        {
            return null;
        }

        var confirmed = associations.Any(a => a.Pending != true && a.HostId == hostId && Matches(a.Mac));
        var host = await GetHostAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (host is null || host.Id != hostId ||
            (!confirmed && !Matches(host.PrimaryMac) && host.Macs?.Any(Matches) != true))
        {
            throw new FogApiException(HttpStatusCode.OK, null, "Réponse incohérente",
                "La fiche de l'hôte FOG ne confirme pas l'association avec l'adresse MAC demandée.");
        }

        return host;
    }

    /// <summary>Enregistre un hôte (<c>POST host</c>) : nom ≤ 15 caractères, MAC normalisées, champs AD (<c>ADPass</c> en base64 UTF-8).</summary>
    public Task<FogHost> RegisterHostAsync(FogHostRegistration registration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ThrowIfInvalid(registration.Validate());
        return PostJsonAsync<FogHost>("host", registration.ToJson(_options.Secrets), cancellationToken);
    }

    /// <summary>Mise à jour partielle (<c>PUT host/{id}</c>) ; les listes (MAC, groupes) remplacent l'existant.</summary>
    public Task<FogHost> UpdateHostAsync(int id, FogHostUpdate changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        return SendJsonAsync<FogHost>(HttpMethod.Put, "host/" + Id(id), changes.ToJson(_options.Secrets), cancellationToken);
    }

    /// <summary>Supprime un hôte (<c>DELETE host/{id}</c>).</summary>
    public Task DeleteHostAsync(int id, CancellationToken cancellationToken = default) => DeleteRouteAsync("host/" + Id(id), cancellationToken);

    // ----- Groupes, snapins, stockage, référentiels -----

    /// <summary>Une page de groupes (<c>GET group</c>) selon les critères donnés.</summary>
    public Task<FogPage<FogGroup>> ListGroupsAsync(FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogGroup>("group", query, cancellationToken);

    /// <summary>Groupe par identifiant ; null si absent.</summary>
    public Task<FogGroup?> GetGroupAsync(int id, CancellationToken cancellationToken = default) =>
        GetOrNullAsync<FogGroup>("group/" + Id(id), cancellationToken);

    /// <summary>Groupe par nom exact (insensible à la casse) ; null si absent.</summary>
    public Task<FogGroup?> FindGroupByNameAsync(string name, CancellationToken cancellationToken = default) =>
        FindByNameAsync<FogGroup>("group", name, g => g.Name, cancellationToken);

    /// <summary>Une page de snapins (<c>GET snapin</c>) selon les critères donnés.</summary>
    public Task<FogPage<FogSnapin>> ListSnapinsAsync(FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogSnapin>("snapin", query, cancellationToken);

    /// <summary>Snapin par nom exact (insensible à la casse) ; null si absent.</summary>
    public Task<FogSnapin?> FindSnapinByNameAsync(string name, CancellationToken cancellationToken = default) =>
        FindByNameAsync<FogSnapin>("snapin", name, s => s.Name, cancellationToken);

    /// <summary>Groupes de stockage (<c>GET storagegroup</c>, première page).</summary>
    public Task<FogPage<FogStorageGroup>> ListStorageGroupsAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogStorageGroup>("storagegroup", null, cancellationToken);

    /// <summary>Nœuds de stockage (<c>GET storagenode</c>, première page).</summary>
    public Task<FogPage<FogStorageNode>> ListStorageNodesAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogStorageNode>("storagenode", null, cancellationToken);

    /// <summary>Systèmes d'exploitation connus (<c>GET os</c>, première page).</summary>
    public Task<FogPage<FogOperatingSystem>> ListOperatingSystemsAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogOperatingSystem>("os", null, cancellationToken);

    /// <summary>Types d'image (<c>GET imagetype</c>, première page).</summary>
    public Task<FogPage<FogImageType>> ListImageTypesAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogImageType>("imagetype", null, cancellationToken);

    /// <summary>Types de partition d'image (<c>GET imagepartitiontype</c>, première page).</summary>
    public Task<FogPage<FogImagePartitionType>> ListImagePartitionTypesAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogImagePartitionType>("imagepartitiontype", null, cancellationToken);

    /// <summary>Types de tâche (<c>GET tasktype</c>, première page).</summary>
    public Task<FogPage<FogTaskType>> ListTaskTypesAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogTaskType>("tasktype", null, cancellationToken);

    /// <summary>États de tâche (<c>GET taskstate</c>, première page).</summary>
    public Task<FogPage<FogTaskState>> ListTaskStatesAsync(CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogTaskState>("taskstate", null, cancellationToken);

    /// <summary>
    /// Crée un snapin avec son fichier (<c>POST snapin/createwithfile</c>, multipart, champ <c>snapinfile</c>).
    /// Le flux n'est pas fermé ; il est relu depuis le début lors d'une nouvelle tentative s'il le permet.
    /// </summary>
    public Task<FogSnapin> UploadSnapinAsync(FogSnapinUpload upload, Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(content);
        CheckSnapinFileName(fileName);
        var start = content.CanSeek ? content.Position : 0;
        var attempts = 0;
        return SendForJsonAsync<FogSnapin>(
            () =>
            {
                Rewind(content, start, attempts++);
                var form = new MultipartFormDataContent();
                foreach (var (name, value) in upload.ToFields())
                {
                    form.Add(TextPart(name, value));
                }

                form.Add(FilePart("snapinfile", fileName, content));
                var request = NewRequest(HttpMethod.Post, "snapin/createwithfile");
                request.Content = form;
                AddIdempotencyKey(request);
                return request;
            },
            cancellationToken,
            content.CanSeek ? content.Length - start : 0);
    }

    // ----- Tâches -----

    /// <summary>Tâche par identifiant (état et progression) ; null si absente.</summary>
    public Task<FogTask?> GetTaskAsync(int id, CancellationToken cancellationToken = default) =>
        GetOrNullAsync<FogTask>("task/" + Id(id), cancellationToken);

    /// <summary>Tâches actives (en file, enregistrées ou en cours) : <c>GET task/current</c>.</summary>
    public async Task<IReadOnlyList<FogTask>> ListActiveTasksAsync(CancellationToken cancellationToken = default)
    {
        var tasks = await ListAllRouteAsync<FogTask>("task/current", null, cancellationToken).ConfigureAwait(false);
        return tasks.Where(t => t.StateId is null || FogTaskStates.IsActive(t.StateId)).ToList();
    }

    /// <summary>Tâche de capture (type 2) pour un hôte, après vérification des conditions préalables.</summary>
    public Task<int> CreateCaptureTaskAsync(int hostId, string? taskName = null, bool shutdown = false, bool wol = true, CancellationToken cancellationToken = default) =>
        CreateHostTaskAsync(hostId, new FogTaskRequest { TaskTypeId = FogTaskTypes.Capture, TaskName = taskName ?? "Capture NTLike", Shutdown = shutdown, Wol = wol }, cancellationToken);

    /// <summary>Tâche de déploiement (type 1, ou 17 sans snapins) pour un hôte, après vérification des conditions préalables.</summary>
    public Task<int> CreateDeployTaskAsync(int hostId, bool deploySnapins = true, string? taskName = null, bool shutdown = false, bool wol = true, CancellationToken cancellationToken = default) =>
        CreateHostTaskAsync(
            hostId,
            new FogTaskRequest
            {
                TaskTypeId = deploySnapins ? FogTaskTypes.Deploy : FogTaskTypes.DeployNoSnapins,
                TaskName = taskName ?? "Déploiement NTLike",
                Shutdown = shutdown,
                Wol = wol,
                DeployAllSnapins = deploySnapins,
            },
            cancellationToken);

    /// <summary>
    /// Crée une tâche pour un hôte (<c>POST host/{id}/task</c>). Vérifie d'abord que l'hôte existe, qu'il a une image valide et
    /// activée (types qui en utilisent une) et qu'il n'a pas de tâche active : le serveur renverrait sinon une erreur 500 masquée.
    /// </summary>
    /// <returns>Identifiant de la tâche créée.</returns>
    /// <exception cref="FogPreconditionException">Condition non remplie ; aucune requête de création n'est envoyée.</exception>
    public async Task<int> CreateHostTaskAsync(int hostId, FogTaskRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureHostTaskPreconditionsAsync(hostId, request.TaskTypeId, cancellationToken).ConfigureAwait(false);
        var ids = await CreateTasksAsync($"host/{Id(hostId)}/task", request.ToJson(), cancellationToken).ConfigureAwait(false);
        return ids[0];
    }

    /// <summary>Déploie un groupe (<c>POST group/{id}/task</c>) après vérification du groupe et de l'image éventuelle.</summary>
    /// <returns>Identifiants des tâches créées.</returns>
    public async Task<IReadOnlyList<int>> DeployToGroupAsync(int groupId, FogGroupTaskRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var group = await GetGroupAsync(groupId, cancellationToken).ConfigureAwait(false)
            ?? throw new FogPreconditionException(FogPreconditionReason.GroupNotFound, $"Le groupe FOG n° {groupId} est introuvable.");
        if (group.HostCount is 0)
        {
            throw new FogPreconditionException(FogPreconditionReason.GroupEmpty, $"Le groupe FOG « {group.Name} » ne contient aucun hôte.");
        }

        if (request.ImageId is { } imageId)
        {
            await EnsureImageUsableAsync(imageId, request.TaskTypeId, cancellationToken).ConfigureAwait(false);
        }

        return await CreateTasksAsync($"group/{Id(groupId)}/task", request.ToJson(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Annule la tâche active d'un hôte (<c>DELETE host/{id}/cancel</c>) ; faux si aucune tâche n'était active (409).</summary>
    public Task<bool> CancelHostTaskAsync(int hostId, CancellationToken cancellationToken = default) => CancelAsync($"host/{Id(hostId)}/cancel", cancellationToken);

    /// <summary>Annule une tâche (<c>DELETE task/{id}/cancel</c>) ; faux si elle n'était plus active (409).</summary>
    public Task<bool> CancelTaskAsync(int taskId, CancellationToken cancellationToken = default) => CancelAsync($"task/{Id(taskId)}/cancel", cancellationToken);

    /// <summary>Annule les tâches des membres d'un groupe (<c>DELETE group/{id}/cancel</c>).</summary>
    public Task<bool> CancelGroupTasksAsync(int groupId, CancellationToken cancellationToken = default) => CancelAsync($"group/{Id(groupId)}/cancel", cancellationToken);

    /// <summary>
    /// Interroge une tâche jusqu'à sa fin (terminée, annulée, en échec) ou jusqu'au délai, en rapportant la progression.
    /// </summary>
    public async Task<FogTaskResult> WaitForTaskAsync(
        int taskId,
        IProgress<FogTaskProgress>? progress = null,
        TimeSpan? pollInterval = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var interval = pollInterval ?? TimeSpan.FromSeconds(10);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), "L'intervalle d'interrogation doit être positif.");
        }

        var started = _options.TimeProvider.GetUtcNow();
        FogTask? last = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var task = await GetTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
            if (task is null)
            {
                return new FogTaskResult(FogTaskOutcome.NotFound, last);
            }

            last = task;
            progress?.Report(FogTaskProgress.From(taskId, task));
            switch (task.StateId)
            {
                case FogTaskStates.Complete:
                    return new FogTaskResult(FogTaskOutcome.Completed, task);
                case FogTaskStates.Cancelled:
                    return new FogTaskResult(FogTaskOutcome.Cancelled, task);
                case FogTaskStates.Failed:
                    return new FogTaskResult(FogTaskOutcome.Failed, task);
            }

            var wait = interval;
            if (timeout is { } limit)
            {
                var remaining = limit - (_options.TimeProvider.GetUtcNow() - started);
                if (remaining <= TimeSpan.Zero)
                {
                    return new FogTaskResult(FogTaskOutcome.TimedOut, task);
                }

                // Dernière interrogation à l'échéance plutôt qu'après.
                if (remaining < wait)
                {
                    wait = remaining;
                }
            }

            await _options.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }

    // ----- Menu iPXE -----

    /// <summary>Une page d'entrées du menu iPXE (<c>GET pxemenuoptions</c>) selon les critères donnés.</summary>
    public Task<FogPage<FogPxeMenuEntry>> ListPxeMenuEntriesAsync(FogQuery? query = null, CancellationToken cancellationToken = default) =>
        ListRouteAsync<FogPxeMenuEntry>("pxemenuoptions", query, cancellationToken);

    /// <summary>Entrée du menu iPXE par nom exact (insensible à la casse) ; null si absente.</summary>
    public Task<FogPxeMenuEntry?> FindPxeMenuEntryAsync(string name, CancellationToken cancellationToken = default) =>
        FindByNameAsync<FogPxeMenuEntry>("pxemenuoptions", name, e => e.Name, cancellationToken);

    /// <summary>Crée une entrée du menu iPXE (<c>POST pxemenuoptions</c>) après validation (nom réservé, fin <c>boot || goto MENU</c>).</summary>
    public Task<FogPxeMenuEntry> CreatePxeMenuEntryAsync(FogPxeMenuEntryDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition.Validate());
        return PostJsonAsync<FogPxeMenuEntry>("pxemenuoptions", definition.ToJson(), cancellationToken);
    }

    /// <summary>Remplace une entrée du menu iPXE (<c>PUT pxemenuoptions/{id}</c>) après la même validation qu'à la création.</summary>
    public Task<FogPxeMenuEntry> UpdatePxeMenuEntryAsync(int id, FogPxeMenuEntryDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition.Validate());
        return SendJsonAsync<FogPxeMenuEntry>(HttpMethod.Put, "pxemenuoptions/" + Id(id), definition.ToJson(), cancellationToken);
    }

    /// <summary>Crée l'entrée ou met à jour celle qui porte le même nom.</summary>
    public async Task<FogPxeMenuEntry> UpsertPxeMenuEntryAsync(FogPxeMenuEntryDefinition definition, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ThrowIfInvalid(definition.Validate());
        var existing = await FindPxeMenuEntryAsync(definition.Name, cancellationToken).ConfigureAwait(false);
        return existing?.Id is { } id
            ? await UpdatePxeMenuEntryAsync(id, definition, cancellationToken).ConfigureAwait(false)
            : await CreatePxeMenuEntryAsync(definition, cancellationToken).ConfigureAwait(false);
    }

    // ----- Conditions préalables -----

    internal static bool UsesImage(int taskTypeId) => ImageTaskTypes.Contains(taskTypeId);

    private async Task EnsureHostTaskPreconditionsAsync(int hostId, int taskTypeId, CancellationToken cancellationToken)
    {
        var host = await RequireHostAsync(hostId, cancellationToken).ConfigureAwait(false);
        if (UsesImage(taskTypeId))
        {
            if (!host.HasImage)
            {
                throw new FogPreconditionException(
                    FogPreconditionReason.HostWithoutImage,
                    $"L'hôte FOG « {host.Name} » n'a pas d'image associée : associez-lui une image avant de créer la tâche.");
            }

            await EnsureImageUsableAsync(host.ImageId!.Value, taskTypeId, cancellationToken).ConfigureAwait(false);
        }

        await EnsureNoActiveTaskAsync(host, hostId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<FogHost> RequireHostAsync(int hostId, CancellationToken cancellationToken) =>
        await GetHostAsync(hostId, cancellationToken).ConfigureAwait(false)
            ?? throw new FogPreconditionException(FogPreconditionReason.HostNotFound, $"L'hôte FOG n° {hostId} est introuvable.");

    private async Task EnsureNoActiveTaskAsync(FogHost host, int hostId, CancellationToken cancellationToken)
    {
        var active = await ListActiveTasksAsync(cancellationToken).ConfigureAwait(false);
        if (active.FirstOrDefault(t => t.HostId == hostId) is { } existing)
        {
            throw new FogPreconditionException(
                FogPreconditionReason.HostHasActiveTask,
                $"L'hôte FOG « {host.Name} » a déjà une tâche active (n° {existing.Id}, {FogTaskStates.Describe(existing.StateId)}).",
                existing.Id);
        }
    }

    private async Task EnsureImageUsableAsync(int imageId, int taskTypeId, CancellationToken cancellationToken)
    {
        var image = await GetImageAsync(imageId, cancellationToken).ConfigureAwait(false)
            ?? throw new FogPreconditionException(FogPreconditionReason.ImageNotFound, $"L'image FOG n° {imageId} est introuvable.");
        if (image.IsEnabled == false)
        {
            throw new FogPreconditionException(FogPreconditionReason.ImageDisabled, DisabledImage(image.Name));
        }

        if (image.Protected == true && taskTypeId is FogTaskTypes.Capture or FogTaskTypes.CaptureDebug)
        {
            Warn($"L'image FOG « {image.Name} » est protégée : une capture lancée par l'API la remplace quand même.");
        }
    }

    internal static string DisabledImage(string? name) => $"L'image FOG « {name} » est désactivée.";

    // ----- Plomberie HTTP -----

    private static string Id(int id)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
        return id.ToString(CultureInfo.InvariantCulture);
    }

    private static void ThrowIfInvalid(IReadOnlyList<string> errors)
    {
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors));
        }
    }

    private void Warn(string message) => _options.Warning?.Invoke(message);

    private HttpRequestMessage NewRequest(HttpMethod method, string route)
    {
        var request = new HttpRequestMessage(method, _options.Server.Api(route));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/problem+json"));
        return request;
    }

    private void AddIdempotencyKey(HttpRequestMessage request)
    {
        var key = _options.IdempotencyKeyFactory();
        if (string.IsNullOrEmpty(key) || key.Length > 255 || key.Any(c => c is < (char)0x21 or > (char)0x7E))
        {
            throw new InvalidOperationException("Clé d'idempotence invalide : 1 à 255 caractères ASCII imprimables attendus.");
        }

        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
    }

    private async Task<T> GetRequiredAsync<T>(string route, bool authenticate, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => NewRequest(HttpMethod.Get, route), authenticate, cancellationToken).ConfigureAwait(false);
        return await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T?> GetOrNullAsync<T>(string route, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await GetRequiredAsync<T>(route, authenticate: true, cancellationToken).ConfigureAwait(false);
        }
        catch (FogApiException ex) when (ex.IsNotFound)
        {
            return null;
        }
    }

    private Task<FogPage<T>> ListRouteAsync<T>(string route, FogQuery? query, CancellationToken cancellationToken)
    {
        var queryString = query?.ToQueryString();
        return ListPathAsync<T>(string.IsNullOrEmpty(queryString) ? route : route + "?" + queryString, cancellationToken);
    }

    private async Task<FogPage<T>> ListPathAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => NewRequest(HttpMethod.Get, path), authenticate: true, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseList<T>(body);
    }

    /// <summary>
    /// Chemin relatif à la base de l'API désigné par un lien <c>links.next</c>, ou <see langword="null"/> si le lien sort
    /// de l'API du serveur configuré (autre schéma, autre hôte ou autre chemin) : les identifiants ne sont jamais envoyés
    /// à une autre origine.
    /// </summary>
    internal static string? ResolveNextLink(FogServerAddress server, string? next)
    {
        if (string.IsNullOrWhiteSpace(next) || !Uri.TryCreate(server.ApiBaseUri, next.Trim(), out var target))
        {
            return null;
        }

        var apiBase = server.ApiBaseUri;
        if (!string.Equals(target.Scheme, apiBase.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.Authority, apiBase.Authority, StringComparison.OrdinalIgnoreCase)
            || !target.AbsolutePath.StartsWith(apiBase.AbsolutePath, StringComparison.Ordinal)
            || target.AbsolutePath.Length == apiBase.AbsolutePath.Length)
        {
            return null;
        }

        return target.PathAndQuery[apiBase.AbsolutePath.Length..];
    }

    /// <summary>Lit une liste v1 (<c>{"data":[…]}</c>) ou un tableau brut.</summary>
    internal static FogPage<T> ParseList<T>(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return new FogPage<T>();
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            return new FogPage<T> { Data = root.Deserialize<List<T>>(FogJson.Options) ?? [] };
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            var page = root.Deserialize<FogPage<T>>(FogJson.Options) ?? new FogPage<T>();
            page.Data ??= [];
            return page;
        }

        return new FogPage<T>();
    }

    /// <summary>
    /// Toutes les pages d'une liste, dans la limite de <see cref="MaxPages"/> pages. Le lien <c>links.next</c> est suivi
    /// s'il reste sur l'API du serveur (indispensable en mode curseur, où <c>page.start</c> est nul) ; sinon la page
    /// suivante est demandée par décalage (<c>start</c>).
    /// </summary>
    private async Task<List<T>> ListAllRouteAsync<T>(string route, FogQuery? query, CancellationToken cancellationToken, bool requireComplete = false)
    {
        var items = new List<T>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var page = await ListRouteAsync<T>(route, query, cancellationToken).ConfigureAwait(false);
        var offset = query?.Start ?? 0;
        for (var count = 1; ; count++)
        {
            if (requireComplete && page.Data.Any(item => item is null))
            {
                break;
            }

            items.AddRange(page.Data);
            if (string.IsNullOrEmpty(page.Links?.Next))
            {
                return items;
            }

            if (page.Data.Count == 0 || count >= MaxPages)
            {
                break;
            }

            offset = (page.Page?.Start ?? offset) + page.Data.Count;
            if (ResolveNextLink(_options.Server, page.Links.Next) is { } nextPath)
            {
                if (!visited.Add(nextPath) || (requireComplete && nextPath.Split('?')[0].TrimEnd('/') != route))
                {
                    break;
                }

                page = await ListPathAsync<T>(nextPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                page = await ListRouteAsync<T>(route, (query ?? new FogQuery()).CopyWithStart(offset), cancellationToken).ConfigureAwait(false);
            }
        }

        if (requireComplete)
        {
            throw new FogApiException(HttpStatusCode.OK, null, "Recherche incomplète",
                "La pagination de FOG ne permet pas de confirmer une correspondance unique.");
        }

        return items;
    }

    /// <summary>
    /// Recherche textuelle. Le routeur de FOG compare le chemin tel quel, sans décoder les caractères encodés : un terme
    /// contenant une espace ou un accent ne trouverait jamais rien. La recherche se fait alors ici, sur la liste complète.
    /// </summary>
    private async Task<FogPage<T>> SearchAsync<T>(string route, string term, Func<T, IEnumerable<string?>> texts, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(term);
        var text = term.Trim();
        if (text.Any(char.IsAsciiLetterOrDigit) && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~' or ':' or '@'))
        {
            return await ListRouteAsync<T>(route + "/search/" + text, null, cancellationToken).ConfigureAwait(false);
        }

        var all = await ListAllRouteAsync<T>(route, null, cancellationToken).ConfigureAwait(false);
        var found = all.FindAll(item => texts(item).Any(value => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true));
        return new FogPage<T> { Data = found, Page = new FogPageInfo { Start = 0, Returned = found.Count } };
    }

    // Deux lignes du même objet peuvent se chevaucher entre pages. Deux identifiants distincts interdisent de choisir.
    private static T? UniqueMatch<T>(IEnumerable<T> matches, Func<T, int?> getId)
        where T : class
    {
        T? found = null;
        foreach (var item in matches)
        {
            var id = getId(item);
            if (id is not > 0)
            {
                throw new FogApiException(HttpStatusCode.OK, null, "Réponse incomplète", "FOG a renvoyé une correspondance sans identifiant valide.");
            }

            if (found is not null && getId(found) != id)
            {
                throw new FogApiException(HttpStatusCode.OK, null, "Recherche ambiguë", "FOG a renvoyé plusieurs correspondances. Vérifiez la cible avant de continuer.");
            }

            found ??= item;
        }

        return found;
    }

    private async Task<T?> FindByNameAsync<T>(string route, string name, Func<T, string?> getName, CancellationToken cancellationToken)
        where T : FogEntity
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        IEnumerable<T> candidates;
        if (name.IndexOfAny(['*', '+', ',', '&', '=', '[', ']']) < 0)
        {
            try
            {
                candidates = await ListAllRouteAsync<T>(route, new FogQuery().Where("name", name), cancellationToken, requireComplete: true).ConfigureAwait(false);
            }
            catch (FogApiException ex) when (ex.Code == FogProblemCodes.RequestUnknownFilter || ex.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                candidates = await ListAllRouteAsync<T>(route, null, cancellationToken, requireComplete: true).ConfigureAwait(false);
            }
        }
        else
        {
            // Les jokers et séparateurs du filtre seraient interprétés : filtrage local.
            candidates = await ListAllRouteAsync<T>(route, null, cancellationToken, requireComplete: true).ConfigureAwait(false);
        }

        return UniqueMatch(candidates.Where(item => string.Equals(getName(item), name, StringComparison.OrdinalIgnoreCase)), item => item.Id);
    }

    private async Task<T> PostJsonAsync<T>(string route, JsonNode body, CancellationToken cancellationToken)
    {
        using var response = await PostResponseAsync(route, body, cancellationToken).ConfigureAwait(false);
        return await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private Task<HttpResponseMessage> PostResponseAsync(string route, JsonNode body, CancellationToken cancellationToken) =>
        SendAsync(
            () =>
            {
                var request = NewRequest(HttpMethod.Post, route);
                request.Content = JsonContent(body);
                AddIdempotencyKey(request);
                return request;
            },
            authenticate: true,
            cancellationToken);

    private Task<T> SendJsonAsync<T>(HttpMethod method, string route, JsonNode body, CancellationToken cancellationToken) =>
        SendForJsonAsync<T>(
            () =>
            {
                var request = NewRequest(method, route);
                request.Content = JsonContent(body);
                return request;
            },
            cancellationToken);

    private async Task<T> SendForJsonAsync<T>(Func<HttpRequestMessage> factory, CancellationToken cancellationToken, long uploadBytes = 0)
    {
        using var response = await SendAsync(factory, authenticate: true, cancellationToken, uploadBytes).ConfigureAwait(false);
        return await ReadJsonAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteRouteAsync(string route, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => NewRequest(HttpMethod.Delete, route), authenticate: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> CancelAsync(string route, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(() => NewRequest(HttpMethod.Delete, route), authenticate: true, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (FogApiException ex) when (ex.IsConflict)
        {
            return false;
        }
    }

    private static StringContent JsonContent(JsonNode body) =>
        new(body.ToJsonString(FogJson.Options), Encoding.UTF8, "application/json");

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (typeof(T) == typeof(JsonDocument))
        {
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return (T)(object)await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(FogJson.Options, cancellationToken).ConfigureAwait(false)
                ?? throw new FogApiException(response.StatusCode, null, "Réponse vide", "Le serveur FOG a renvoyé une réponse vide.");
        }
        catch (JsonException ex)
        {
            throw new FogApiException(response.StatusCode, null, "Réponse illisible", "La réponse du serveur FOG n'est pas du JSON attendu.", innerException: ex);
        }
    }

    /// <summary>
    /// Envoie une requête (recréée à chaque tentative) : authentification, nouvelle tentative sur 429/503 en respectant
    /// <c>Retry-After</c>, renouvellement unique d'un jeton OAuth refusé (401), traduction des erreurs.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> factory, bool authenticate, CancellationToken cancellationToken, long uploadBytes = 0)
    {
        var retries = 0;
        var renewed = false;
        while (true)
        {
            using var request = factory();
            if (authenticate)
            {
                await AuthenticateAsync(request, cancellationToken).ConfigureAwait(false);
            }

            var response = await SendOnceAsync(request, cancellationToken, uploadBytes).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            FogApiException error;
            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    throw new FogApiException(
                        response.StatusCode,
                        null,
                        "Redirection",
                        $"FOG redirige vers {response.Headers.Location} : API désactivée ou adresse incorrecte.");
                }

                error = await FogApiException.FromResponseAsync(response, cancellationToken).ConfigureAwait(false);
            }

            if (error.IsUnauthorized && !renewed && _options.Credentials is FogOAuthClientCredentials)
            {
                renewed = true;
                InvalidateAccessToken();
                continue;
            }

            if (error.IsRetryable && retries < _options.MaxRetries)
            {
                retries++;
                var delay = error.RetryAfter ?? TimeSpan.FromSeconds(Math.Pow(2, retries));
                if (delay > _options.MaxRetryDelay)
                {
                    delay = _options.MaxRetryDelay;
                }

                await _options.Delay(delay, cancellationToken).ConfigureAwait(false);
                continue;
            }

            throw error;
        }
    }

    /// <summary>
    /// Une seule requête ; un échec de connexion est expliqué en français (<see cref="FogConnectionException"/>). Le délai est
    /// allongé d'une seconde par <see cref="MinimumUploadRate"/> octets envoyés.
    /// </summary>
    private async Task<HttpResponseMessage> SendOnceAsync(HttpRequestMessage request, CancellationToken cancellationToken, long uploadBytes = 0)
    {
        _refusedCertificate = null;
        var timeout = _options.RequestTimeout == Timeout.InfiniteTimeSpan
            ? Timeout.InfiniteTimeSpan
            : _options.RequestTimeout + TimeSpan.FromSeconds(uploadBytes / MinimumUploadRate);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            return await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw FogConnectionException.FromRequest(_options.Server, ex, _refusedCertificate?.Errors, _options.EffectivePinnedFingerprint is not null);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw FogConnectionException.FromTimeout(_options.Server, timeout, ex);
        }
    }

    private async Task AuthenticateAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        switch (_options.Credentials)
        {
            case null:
                return;
            case FogBearerTokenCredentials bearer:
                _staticSecret ??= ResolveRequired(bearer.Token, "Jeton d'API FOG");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _staticSecret);
                return;
            case FogLegacyTokenCredentials legacy:
                _staticSecret ??= ResolveRequired(legacy.ApiToken, "Jeton d'API global FOG (fog-api-token)");
                _staticSecret2 ??= ResolveRequired(legacy.UserToken, "Jeton d'API de l'utilisateur FOG (fog-user-token)");
                request.Headers.TryAddWithoutValidation("fog-api-token", _staticSecret);
                request.Headers.TryAddWithoutValidation("fog-user-token", _staticSecret2);
                return;
            case FogOAuthClientCredentials oauth:
                var token = await GetAccessTokenAsync(oauth, cancellationToken).ConfigureAwait(false);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return;
        }
    }

    private string ResolveRequired(SecretValue secret, string purpose)
    {
        var value = _options.Secrets.Resolve(secret, purpose);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new SecretResolutionException($"{purpose} : le secret est vide.");
        }

        return value.Trim();
    }

    private void InvalidateAccessToken()
    {
        _accessToken = null;
        _accessTokenExpiry = DateTimeOffset.MinValue;
    }

    /// <summary>Jeton OAuth en cache, renouvelé avant son expiration (<see cref="FogApiClientOptions.TokenRefreshMargin"/>).</summary>
    private async Task<string> GetAccessTokenAsync(FogOAuthClientCredentials oauth, CancellationToken cancellationToken)
    {
        await _tokenLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _options.TimeProvider.GetUtcNow();
            if (_accessToken is not null && now < _accessTokenExpiry)
            {
                return _accessToken;
            }

            var secret = ResolveRequired(oauth.ClientSecret, "Secret du client OAuth FOG");
            var form = new List<KeyValuePair<string, string>> { new("grant_type", "client_credentials") };
            if (!string.IsNullOrWhiteSpace(oauth.Scope))
            {
                form.Add(new("scope", oauth.Scope.Trim()));
            }

            using var request = NewRequest(HttpMethod.Post, "oauth/token");
            request.Content = new FormUrlEncodedContent(form);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(oauth.ClientId + ":" + secret)));
            using var response = await SendOnceAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw await FogApiException.FromResponseAsync(response, cancellationToken).ConfigureAwait(false);
            }

            var token = await response.Content.ReadFromJsonAsync<FogOAuthToken>(FogJson.Options, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(token?.AccessToken))
            {
                throw new FogApiException(response.StatusCode, null, "Jeton OAuth absent", "La réponse du point oauth/token ne contient pas de jeton d'accès.");
            }

            if (token.TokenType is { } type && !type.Equals("Bearer", StringComparison.OrdinalIgnoreCase))
            {
                throw new FogApiException(response.StatusCode, null, "Jeton OAuth inattendu", $"Type de jeton non pris en charge : {type}.");
            }

            var lifetime = TimeSpan.FromSeconds(token.ExpiresIn is > 0 ? token.ExpiresIn.Value : 3600);
            var margin = _options.TokenRefreshMargin < lifetime / 2 ? _options.TokenRefreshMargin : lifetime / 2;
            _accessToken = token.AccessToken;
            _accessTokenExpiry = now + lifetime - margin;
            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private sealed record RefusedCertificate(SslPolicyErrors Errors);

    /// <summary>Flux qui ne ferme pas le flux sous-jacent (le contenu multipart est libéré à chaque tentative).</summary>
    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;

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

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
