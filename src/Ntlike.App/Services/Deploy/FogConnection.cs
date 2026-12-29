using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Publishing;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Services.Deploy;

/// <summary>État de la connexion au serveur FOG.</summary>
public enum FogConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Failed,
}

/// <summary>Objet du serveur proposé dans une liste.</summary>
public sealed record FogNamed(int Id, string Name);

/// <summary>Objets du serveur proposés par la page ; une liste illisible (droit manquant) est vide.</summary>
public sealed record FogServerLists
{
    public static FogServerLists Empty { get; } = new();

    public IReadOnlyList<FogNamed> Images { get; init; } = [];

    public IReadOnlyList<FogNamed> Groups { get; init; } = [];

    public IReadOnlyList<FogNamed> Snapins { get; init; } = [];

    public IReadOnlyList<FogNamed> StorageGroups { get; init; } = [];

    public IReadOnlyList<FogNamed> OperatingSystems { get; init; } = [];

    public IReadOnlyList<FogNamed> ImageTypes { get; init; } = [];

    public IReadOnlyList<FogNamed> PartitionTypes { get; init; } = [];

    public IReadOnlyList<FogNamed> TaskTypes { get; init; } = [];
}

/// <summary>
/// Connexion au serveur FOG du preset, partagée par les pages « FOG » et « PXE ». Rien n'est demandé au serveur avant
/// <see cref="ConnectAsync"/> ; ouvrir un autre preset, ou changer de serveur, ferme la connexion.
/// </summary>
/// <remarks>S'utilise sur le fil de l'interface ; les échanges ont lieu ailleurs.</remarks>
public sealed partial class FogConnection : ObservableObject, IDisposable
{
    private readonly ProjectSession _session;
    private readonly FogConnector _connector;
    private readonly ActivityLog _log;
    private readonly IAppSettingsStore _settingsStore;
    private CancellationTokenSource? _connecting;

    /// <summary>Serveur et compte de la dernière connexion.</summary>
    private object? _connectedTo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnected), nameof(IsConnecting), nameof(IsFailed), nameof(StateText))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(DisconnectCommand))]
    private FogConnectionState _state;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private string? _detail;

    /// <summary>Le certificat du serveur a été refusé : lire et accepter son autorité peut suffire.</summary>
    [ObservableProperty]
    private bool _isCertificateRefused;

    /// <summary>Version, services et stockage ; null tant qu'ils ne sont pas lus ou si le compte n'y a pas droit.</summary>
    [ObservableProperty]
    private FogServerState? _server;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText))]
    private string? _version;

    /// <summary>Refus du compte de l'interface web ; l'API reste utilisable.</summary>
    [ObservableProperty]
    private string? _accountError;

    public FogConnection(ProjectSession session, FogConnector connector, ISecretResolver secrets, IUiDispatcher dispatcher, ActivityLog log, IAppSettingsStore settingsStore)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        Secrets = new FogUiSecrets(secrets ?? throw new ArgumentNullException(nameof(secrets)), dispatcher ?? throw new ArgumentNullException(nameof(dispatcher)));
        _session.PresetReplaced += (_, e) =>
        {
            // Annuler un réglage d'une autre page ne coupe pas la connexion.
            if (e.IsOpened || !Equals(_connectedTo, AccessOf(_session.Preset.Deployment.Fog)))
            {
                Disconnect();
            }
        };
    }

    /// <summary>Résolution des secrets, utilisable depuis tous les fils.</summary>
    public ISecretResolver Secrets { get; }

    /// <summary>Client de l'API ; null sans connexion.</summary>
    public FogApiClient? Client { get; private set; }

    /// <summary>Session de l'interface web, si le preset donne un compte.</summary>
    public FogWebSession? WebSession { get; private set; }

    public FogServerLists Lists { get; private set; } = FogServerLists.Empty;

    public bool IsConnected => State == FogConnectionState.Connected;

    public bool IsConnecting => State == FogConnectionState.Connecting;

    public bool IsFailed => State == FogConnectionState.Failed;

    public string StateText => State switch
    {
        FogConnectionState.Connecting => "Connexion…",
        FogConnectionState.Connected => string.IsNullOrWhiteSpace(Version) ? "Connecté" : "Connecté, FOG " + Version,
        FogConnectionState.Failed => "Échec",
        _ => "Non connecté",
    };

    /// <summary>La connexion s'est ouverte ou fermée, ou les listes ont été relues.</summary>
    public event EventHandler? Changed;

    /// <summary>Réglages dont dépend la connexion.</summary>
    private static object AccessOf(FogOptions fog) => (
        fog.ServerUrl, fog.AuthMode, Of(fog.ApiToken), Of(fog.UserToken), (fog.OAuthClientId, fog.OAuthScope, Of(fog.OAuthClientSecret)),
        (fog.CaFingerprint, fog.CaCertificatePath, fog.AllowInsecureHttp, fog.IgnoreCertificateErrors), (fog.Publish.UserName, Of(fog.Publish.Password)));

    private static (SecretStorage, string?, string?)? Of(SecretValue? secret) => secret is null ? null : (secret.Storage, secret.Data, secret.Protector);

    /// <summary>Client de l'API, ou l'erreur à montrer sans connexion.</summary>
    /// <exception cref="InvalidOperationException">Pas de connexion.</exception>
    public FogApiClient Require() => Client ?? throw new InvalidOperationException("Connectez-vous d'abord au serveur FOG.");

    /// <summary>Options du client d'après le preset.</summary>
    public FogApiClientOptions CreateOptions() =>
        FogApiClientOptions.FromPreset(_session.Preset.Deployment.Fog, Secrets, message => _log.Warning("FOG : " + message));

    /// <summary>Ouvre une session de l'interface web ; null si le preset ne donne pas de compte.</summary>
    public Task<FogWebSession?> SignInAsync(Core.Presets.FogPublishOptions publish, CancellationToken cancellationToken) =>
        _connector.SignInAsync(publish, CreateOptions(), cancellationToken);

    private bool CanConnect => State != FogConnectionState.Connecting;

    /// <summary>Ouvre la connexion avec les réglages du preset, à la place de la précédente.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    public async Task ConnectAsync()
    {
        Disconnect();
        using var cancellation = new CancellationTokenSource();
        _connecting = cancellation;
        State = FogConnectionState.Connecting;
        var fog = _session.Preset.Deployment.Fog;
        var address = fog.ServerUrl;
        _connectedTo = AccessOf(fog);
        FogApiClient? client = null;
        FogWebSession? web = null;
        try
        {
            var options = CreateOptions();
            var publish = fog.Publish;
            var hasAccount = FogWebSession.HasAccount(publish);
            var token = cancellation.Token;
            FogConnectionInfo info = null!;
            FogServerState? server = null;
            var lists = FogServerLists.Empty;
            string? accountError = null;
            await Task.Run(
                async () =>
                {
                    client = await _connector.ConnectAsync(options, token).ConfigureAwait(false);
                    info = await client.TestConnectionAsync(token).ConfigureAwait(false);
                    if (hasAccount)
                    {
                        try
                        {
                            web = await _connector.SignInAsync(publish, options, token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException && FogErrors.IsExpected(ex))
                        {
                            accountError = FogErrors.Describe(ex).Message;
                        }
                    }

                    server = await TryAsync(() => FogServerState.ReadAsync(client, web, token)).ConfigureAwait(false);
                    lists = await ReadListsAsync(client, token).ConfigureAwait(false);
                },
                token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            Client = client;
            WebSession = web;
            Server = server;
            Lists = lists;
            Version = server?.Version ?? info.Version;
            AccountError = accountError;
            State = FogConnectionState.Connected;
            Remember(address);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (FogErrors.IsExpected(ex))
        {
            web?.Dispose();
            client?.Dispose();
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            var error = FogErrors.Describe(ex);
            Error = error.Message;
            Detail = error.Detail;
            IsCertificateRefused = ex is FogConnectionException { IsCertificateError: true };
            State = FogConnectionState.Failed;
            _log.Error("FOG : " + error.Message);
        }
        finally
        {
            if (ReferenceEquals(_connecting, cancellation))
            {
                _connecting = null;
            }
        }
    }

    private bool CanDisconnect => State is FogConnectionState.Connecting or FogConnectionState.Connected;

    /// <summary>Ferme la connexion, ou abandonne celle qui s'ouvre.</summary>
    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    public void Disconnect()
    {
        var wasConnected = IsConnected;
        Close();
        State = FogConnectionState.Disconnected;
        if (wasConnected)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Relit les listes, après la création d'un groupe ou d'une image.</summary>
    public async Task ReloadListsAsync(CancellationToken cancellationToken = default)
    {
        if (Client is { } client)
        {
            var lists = await Task.Run(() => ReadListsAsync(client, cancellationToken), cancellationToken).ConfigureAwait(true);
            if (ReferenceEquals(client, Client))
            {
                Lists = lists;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Dispose() => Close();

    private static async Task<FogServerLists> ReadListsAsync(FogApiClient client, CancellationToken token)
    {
        var images = Read<FogImage>(FogClasses.Image, i => i.Name);
        var groups = Read<FogGroup>(FogClasses.Group, g => g.Name);
        var snapins = Read<FogSnapin>(FogClasses.Snapin, s => s.Name);
        var storage = Read<FogStorageGroup>(FogClasses.StorageGroup, s => s.Name);
        var systems = Read<FogOperatingSystem>("os", s => s.Name);
        var types = Read<FogImageType>("imagetype", t => t.Name);
        var partitions = Read<FogImagePartitionType>("imagepartitiontype", t => t.Name);
        var tasks = Read<FogTaskType>("tasktype", t => t.Name);
        return new FogServerLists
        {
            Images = await images.ConfigureAwait(false),
            Groups = await groups.ConfigureAwait(false),
            Snapins = await snapins.ConfigureAwait(false),
            StorageGroups = await storage.ConfigureAwait(false),
            OperatingSystems = await systems.ConfigureAwait(false),
            ImageTypes = await types.ConfigureAwait(false),
            PartitionTypes = await partitions.ConfigureAwait(false),
            TaskTypes = await tasks.ConfigureAwait(false),
        };

        async Task<IReadOnlyList<FogNamed>> Read<T>(string fogClass, Func<T, string?> name)
            where T : FogEntity
        {
            var items = await TryAsync(() => client.ListAllAsync<T>(fogClass, null, token)).ConfigureAwait(false);
            return (items ?? [])
                .Where(i => i.Id is not null && !string.IsNullOrWhiteSpace(name(i)))
                .Select(i => new FogNamed(i.Id!.Value, name(i)!))
                .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Lecture facultative : un refus du serveur donne null, une panne du réseau remonte.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> read)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (FogApiException)
        {
            return null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or SecretResolutionException)
        {
            return null;
        }
    }

    private void Close()
    {
        _connecting?.Cancel();
        _connecting = null;
        WebSession?.Dispose();
        WebSession = null;
        Client?.Dispose();
        Client = null;
        Lists = FogServerLists.Empty;
        Server = null;
        Version = null;
        Error = null;
        Detail = null;
        AccountError = null;
        IsCertificateRefused = false;
    }

    /// <summary>L'adresse sera proposée pour un nouveau preset.</summary>
    private void Remember(string address)
    {
        if (!string.Equals(_session.Settings.LastFogServer, address, StringComparison.OrdinalIgnoreCase))
        {
            _session.Settings.LastFogServer = address;
            try
            {
                _settingsStore.Save(_session.Settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.Warning("Réglages non enregistrés : " + ex.Message);
            }
        }
    }
}
