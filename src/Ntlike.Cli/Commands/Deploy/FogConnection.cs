using System.ComponentModel;
using System.Text.Json;
using Ntlike.Cli.Planning;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.Capture;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.Deploy;

/// <summary>Accès HTTP au serveur FOG, remplaçable dans les tests (aucun réseau).</summary>
internal interface IFogClientFactory
{
    /// <summary>Client de l'API ; avec une empreinte épinglée, l'autorité publiée par le serveur est d'abord vérifiée.</summary>
    Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken);

    /// <summary>Session de l'interface web ; null si le preset n'en donne pas le compte.</summary>
    Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken);

    /// <summary>Autorité publiée par le serveur, lue sans identifiant.</summary>
    Task<FogPublishedAuthority> ReadAuthorityAsync(FogServerAddress server, CancellationToken cancellationToken);
}

/// <summary>Accès réel.</summary>
internal sealed class FogClientFactory : IFogClientFactory
{
    public Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken) =>
        FogApiClient.CreateAsync(options, cancellationToken);

    public Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) =>
        FogWebSession.FromPresetAsync(publish, options, null, cancellationToken);

    public Task<FogPublishedAuthority> ReadAuthorityAsync(FogServerAddress server, CancellationToken cancellationToken) =>
        FogApiClient.ReadPublishedAuthorityAsync(server, null, cancellationToken);
}

/// <summary>Mêmes accès pour les opérations que réalise le moteur (publication et capture d'un plan).</summary>
internal sealed class FogEngineServices(IFogClientFactory factory) : Core.Deployment.Fog.Publishing.FogConnector, IFogCaptureClientFactory
{
    public override Task<FogApiClient> ConnectAsync(FogApiClientOptions options, CancellationToken cancellationToken) => factory.CreateAsync(options, cancellationToken);

    public override Task<FogWebSession?> SignInAsync(FogPublishOptions publish, FogApiClientOptions options, CancellationToken cancellationToken) =>
        factory.SignInAsync(publish, options, cancellationToken);

    public Task<FogApiClient> CreateAsync(FogApiClientOptions options, CancellationToken cancellationToken) => factory.CreateAsync(options, cancellationToken);
}

/// <summary>Options de connexion au serveur FOG ; un jeton n'est jamais accepté sur la ligne de commande.</summary>
internal abstract class FogServerSettings : CommandSettings
{
    [CommandOption("--server <URL>")]
    [Description("Adresse du serveur FOG ; remplace celle du preset.")]
    public string? Server { get; set; }

    [CommandOption("--token-env <VARIABLE>")]
    [Description("Variable d'environnement du jeton d'API ; remplace celui du preset.")]
    public string? TokenVariable { get; set; }

    [CommandOption("--user-token-env <VARIABLE>")]
    [Description("Variable d'environnement du jeton de l'utilisateur (ancien FOG).")]
    public string? UserTokenVariable { get; set; }

    [CommandOption("--ca-fingerprint <SHA256>")]
    [Description("Empreinte SHA-256 de l'autorité de FOG ; remplace celle du preset.")]
    public string? CaFingerprint { get; set; }

    [CommandOption("--allow-http")]
    [Description("Accepte un serveur en HTTP : les jetons circulent en clair.")]
    public bool AllowHttp { get; set; }

    [CommandOption("--json")]
    [Description("Sortie JSON.")]
    public bool Json { get; set; }

    /// <summary>Preset dont les réglages FOG sont utilisés, ou null.</summary>
    internal abstract string? PresetFile { get; }

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(PresetFile) && string.IsNullOrWhiteSpace(Server))
        {
            return ValidationResult.Error("Indiquez un preset (réglages deployment.fog) ou l'adresse du serveur avec --server.");
        }

        if (Server is not null && !FogServerAddress.TryParse(Server, out _))
        {
            return ValidationResult.Error($"Adresse de serveur FOG invalide : « {Server} » (ex. https://fog.exemple.local/fog).");
        }

        if (UserTokenVariable is not null && string.IsNullOrWhiteSpace(TokenVariable))
        {
            return ValidationResult.Error("--user-token-env s'utilise avec --token-env (jeton global du serveur).");
        }

        return CaFingerprint is not null && !IsSha256(CaFingerprint)
            ? ValidationResult.Error("--ca-fingerprint attend une empreinte SHA-256 : 64 chiffres hexadécimaux, séparateurs « : » acceptés.")
            : ValidationResult.Success();
    }

    private static bool IsSha256(string text)
    {
        var digits = text.Trim().Replace(":", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);
        return digits.Length == 64 && digits.All(char.IsAsciiHexDigit);
    }
}

/// <summary>Options de connexion des consultations : le preset est l'argument de la commande.</summary>
internal abstract class FogQuerySettings : FogServerSettings
{
    [CommandArgument(0, "[preset]")]
    [Description("Preset qui indique le serveur ; inutile avec --server.")]
    public string? PresetPath { get; set; }

    internal override string? PresetFile => PresetPath;
}

/// <summary>Options de connexion des commandes dont l'argument désigne un objet du serveur : le preset est une option.</summary>
internal abstract class FogTaskSettings : FogServerSettings
{
    [CommandOption("-p|--preset <FICHIER>")]
    [Description("Preset qui indique le serveur ; inutile avec --server.")]
    public string? PresetPath { get; set; }

    internal override string? PresetFile => PresetPath;

    /// <summary>
    /// Commande de suivi qui vise le même serveur, à copier telle quelle : les options de connexion sont répétées (le nom des
    /// variables qui contiennent les jetons, jamais les jetons).
    /// </summary>
    /// <param name="command">Commande et arguments (ex. <c>fog task wait 45</c>).</param>
    internal string FollowUp(string command)
    {
        List<string> options = [];
        Add("--preset", PresetPath);
        Add("--server", FogServerAddress.TryParse(Server, out var address) ? address.ServerUrl : null);
        Add("--token-env", TokenVariable);
        Add("--user-token-env", UserTokenVariable);
        Add("--ca-fingerprint", CaFingerprint);
        if (AllowHttp)
        {
            options.Add("--allow-http");
        }

        return $"ntlike {command} {CommandLine.Join(options)}";

        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                options.AddRange([name, value]);
            }
        }
    }
}

/// <summary>Vérification du certificat du serveur.</summary>
internal enum FogCertificateCheck
{
    /// <summary>Connexion en HTTP : rien à vérifier.</summary>
    None,

    /// <summary>Autorités de confiance du système.</summary>
    System,

    /// <summary>Autorité de FOG épinglée.</summary>
    Pinned,

    /// <summary>Aucune vérification (<c>ignoreCertificateErrors</c>).</summary>
    Ignored,
}

/// <summary>Connexion ouverte par une commande.</summary>
internal sealed class FogConnection(FogApiClient client, FogApiClientOptions options, FogTargetPreset target, SecretSession secrets) : IDisposable
{
    public FogApiClient Client => client;

    public FogApiClientOptions Options => options;

    /// <summary>Preset de la commande ; vide avec <c>--server</c> seul.</summary>
    public Preset Preset => target.Preset;

    /// <summary>Réglages FOG, options de la commande comprises.</summary>
    public FogOptions Fog => target.Preset.Deployment.Fog;

    public SecretSession Secrets => secrets;

    public FogServerAddress Server => options.Server;

    public FogCredentials? Credentials => options.Credentials;

    public FogCertificateCheck Certificate => options switch
    {
        { Server.IsHttps: false } => FogCertificateCheck.None,
        { EffectivePinnedFingerprint: not null } => FogCertificateCheck.Pinned,
        { IgnoreCertificateErrors: true } => FogCertificateCheck.Ignored,
        _ => FogCertificateCheck.System,
    };

    /// <summary>Masqueur des jetons utilisés.</summary>
    public SecretMasker CreateMasker() => secrets.CreateMasker();

    public void Dispose() => client.Dispose();
}

/// <summary>Preset chargé pour une commande FOG, options de connexion appliquées.</summary>
internal sealed record FogTargetPreset(Preset Preset, string? Directory);

/// <summary>Ouvre la connexion au serveur FOG d'après un preset, les options de la commande ou une saisie masquée.</summary>
internal sealed class FogConnector(IHostEnvironment host, IEnumerable<ISecretProtector> protectors, IFogClientFactory factory)
{
    /// <param name="settings">Options de la commande.</param>
    /// <param name="allowAnonymous">Accepte de se connecter sans jeton (seules les routes publiques répondent).</param>
    /// <param name="prompts">Console des saisies.</param>
    /// <param name="warning">Reçoit les avertissements du client (français, sans secret).</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="CliException">Serveur ou jeton manquant, réglages invalides.</exception>
    public async Task<FogConnection> ConnectAsync(FogServerSettings settings, bool allowAnonymous, IAnsiConsole prompts, Action<string> warning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(prompts);
        var target = Read(settings);
        PresetSecrets.UseEnvironment(target.Preset, host.GetEnvironmentVariable);
        var fog = target.Preset.Deployment.Fog;
        var secrets = SecretSession.Create(SecretMode.Resolve, prompts, protectors, host, cancellationToken);
        FogApiClientOptions options;
        try
        {
            if (FogCredentials.FromPreset(fog) is null && AskToken(prompts, allowAnonymous, cancellationToken) is { } token)
            {
                fog.ApiToken = token;
            }

            options = FogApiClientOptions.FromPreset(fog, secrets.Resolver, warning);
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            throw new CliException(ExitCodes.ValidationFailed, ex.Message, null, ex);
        }

        if (!options.Server.IsHttps && options.Credentials is not null && !options.AllowInsecureHttp)
        {
            throw new CliException(
                ExitCodes.InvalidArguments,
                $"Le serveur FOG {options.Server} est en HTTP : les jetons y circuleraient en clair.",
                "Utilisez une adresse https:// ou ajoutez --allow-http.");
        }

        try
        {
            return new FogConnection(await factory.CreateAsync(options, cancellationToken).ConfigureAwait(false), options, target, secrets);
        }
        catch (Exception ex) when (IsCertificateError(ex))
        {
            throw await DescribeCertificateAsync(options.Server, ex, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Session de l'interface web avec le compte du preset ; null s'il n'en donne pas.</summary>
    public Task<FogWebSession?> SignInAsync(FogConnection connection, CancellationToken cancellationToken) =>
        factory.SignInAsync(connection.Fog.Publish, connection.Options, cancellationToken);

    /// <summary>Le certificat du serveur a été refusé.</summary>
    public static bool IsCertificateError(Exception exception) => exception is FogConnectionException { IsCertificateError: true } or FogCertificateException;

    /// <summary>Erreur de certificat, avec l'empreinte publiée par le serveur à épingler après contrôle.</summary>
    public async Task<CliException> DescribeCertificateAsync(FogServerAddress server, Exception error, CancellationToken cancellationToken)
    {
        string? advice = null;
        try
        {
            var authority = await factory.ReadAuthorityAsync(server, cancellationToken).ConfigureAwait(false);
            advice = $"Autorité publiée : {authority.Name}. Après contrôle : --ca-fingerprint {authority.Fingerprint}";
        }
        catch (Exception ex) when (ex is HttpRequestException or FogApiException or FogCertificateException)
        {
            // Rien de publié : l'erreur d'origine suffit.
        }

        return new CliException(ExitCodes.RemoteServiceFailed, error.Message, advice, error);
    }

    /// <summary>Preset de la commande, adresse, jetons et empreinte des options appliqués.</summary>
    public static FogTargetPreset Read(FogServerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var preset = new Preset();
        var fog = preset.Deployment.Fog;
        if (!string.IsNullOrWhiteSpace(settings.PresetFile))
        {
            preset = PresetFiles.Load(settings.PresetFile).Preset;
            var isDefined = preset.Deployment.Fog;
            if (settings.Server is null && !isDefined.Enabled && string.Equals(isDefined.ServerUrl, fog.ServerUrl, StringComparison.OrdinalIgnoreCase))
            {
                throw new CliException(
                    ExitCodes.InvalidArguments,
                    "Ce preset n'indique pas de serveur FOG (deployment.fog.serverUrl).",
                    "Indiquez --server <URL>.");
            }

            fog = isDefined;
            fog.CaCertificatePath = ResolveCertificate(fog.CaCertificatePath, PresetFiles.DirectoryOf(settings.PresetFile));
        }

        fog.ServerUrl = settings.Server ?? fog.ServerUrl;
        fog.AllowInsecureHttp |= settings.AllowHttp;
        if (settings.CaFingerprint is not null)
        {
            // L'empreinte demandée l'emporte aussi sur le certificat du preset, qui peut être celui d'un autre serveur.
            fog.CaFingerprint = settings.CaFingerprint;
            fog.CaCertificatePath = null;
        }

        if (!string.IsNullOrWhiteSpace(settings.TokenVariable))
        {
            fog.AuthMode = settings.UserTokenVariable is null ? FogAuthMode.BearerToken : FogAuthMode.LegacyTokens;
            fog.ApiToken = SecretValue.FromEnvironment(settings.TokenVariable.Trim());
            fog.UserToken = settings.UserTokenVariable is null ? null : SecretValue.FromEnvironment(settings.UserTokenVariable.Trim());
        }

        return new FogTargetPreset(preset, string.IsNullOrWhiteSpace(settings.PresetFile) ? null : PresetFiles.DirectoryOf(settings.PresetFile));
    }

    /// <summary>Certificat du preset : jeton <c>{preset}</c> et chemin relatif résolus dans le dossier du preset.</summary>
    private static string? ResolveCertificate(string? path, string presetDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var expanded = path.Trim().Replace("{preset}", presetDirectory, StringComparison.OrdinalIgnoreCase);
        var local = HostPaths.ToLocal(expanded) ?? expanded;
        var full = Path.IsPathRooted(local) ? local : Path.Combine(presetDirectory, local);
        return HostPaths.FindExisting(full) ?? full;
    }

    private static SecretValue? AskToken(IAnsiConsole prompts, bool allowAnonymous, CancellationToken cancellationToken)
    {
        if (!prompts.Profile.Capabilities.Interactive)
        {
            return allowAnonymous
                ? null
                : throw new CliException(
                    ExitCodes.InvalidArguments,
                    "Aucun jeton d'API FOG : saisie impossible, la console n'est pas interactive.",
                    "Indiquez --token-env <VARIABLE>, ou deployment.fog.apiToken dans le preset.");
        }

        var label = allowAnonymous ? "Jeton d'API FOG (vide : vérifier seulement que le serveur répond) :" : "Jeton d'API FOG :";
        var text = MaskedInput.Ask(prompts, label, cancellationToken, allowAnonymous).Trim();
        return text.Length == 0 ? null : SecretValue.FromPlain(text);
    }
}

/// <summary>Base des commandes qui interrogent le serveur FOG : connexion, avertissements et traduction des réponses illisibles.</summary>
internal abstract class FogCommand<TSettings>(IAnsiConsole console, ErrorConsole errors, FogConnector connector) : AsyncCommand<TSettings>
    where TSettings : FogServerSettings
{
    /// <summary>Taille des pages demandées ; le serveur respecte une valeur explicite.</summary>
    private const int PageSize = 1000;

    /// <summary>Garde-fou : nombre maximal de pages lues.</summary>
    private const int MaxPages = 200;

    protected IAnsiConsole Console => console;

    protected IAnsiConsole Errors => errors.Console;

    protected IAnsiConsole Prompts => errors.ForPrompts(console);

    protected FogConnector Connector => connector;

    protected virtual bool AllowAnonymous => false;

    public sealed override async Task<int> ExecuteAsync(CommandContext context, TSettings settings, CancellationToken cancellationToken)
    {
        BeforeConnection(settings);
        if (await WithoutServerAsync(settings, cancellationToken).ConfigureAwait(false) is { } result)
        {
            return result;
        }

        using var connection = await connector.ConnectAsync(settings, AllowAnonymous, Prompts, Errors.WriteWarning, cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunAsync(connection, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new CliException(
                ExitCodes.RemoteServiceFailed,
                $"La réponse de {connection.Server} n'est pas celle de l'API de FOG.",
                "Vérifiez l'adresse, et l'activation de l'API dans FOG (FOG_API_ENABLED).",
                ex);
        }
        catch (Exception ex) when (FogConnector.IsCertificateError(ex))
        {
            throw await connector.DescribeCertificateAsync(connection.Server, ex, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Contrôles à faire avant de contacter le serveur ou de demander un jeton.</summary>
    protected virtual void BeforeConnection(TSettings settings)
    {
    }

    /// <summary>Résultat d'une commande qui n'a pas besoin du serveur ; null s'il faut s'y connecter.</summary>
    protected virtual Task<int?> WithoutServerAsync(TSettings settings, CancellationToken cancellationToken) => Task.FromResult<int?>(null);

    protected abstract Task<int> RunAsync(FogConnection connection, TSettings settings, CancellationToken cancellationToken);

    /// <summary>Toutes les pages d'une liste, sans doublon.</summary>
    protected static async Task<List<T>> ReadAllAsync<T>(Func<FogQuery, Task<FogPage<T>>> read)
        where T : FogEntity
    {
        ArgumentNullException.ThrowIfNull(read);
        var items = new List<T>();
        var identifiers = new HashSet<int>();
        for (var count = 0; count < MaxPages; count++)
        {
            var page = await read(new FogQuery { Start = items.Count, Length = PageSize }).ConfigureAwait(false);
            var added = page.Data.Where(i => i.Id is not { } id || identifiers.Add(id)).ToList();
            items.AddRange(added);
            var isLast = page.Links is null ? page.Data.Count < PageSize : string.IsNullOrEmpty(page.Links.Next);

            // Aucun élément nouveau : le serveur ignore le décalage et renvoie toujours la même page.
            if (isLast || added.Count == 0)
            {
                break;
            }
        }

        return items;
    }
}
