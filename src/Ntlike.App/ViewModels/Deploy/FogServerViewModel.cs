using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Services.Finish;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Nœud de stockage et sa place disponible.</summary>
public sealed record FogNodeLine(string Name, string State, bool IsOffline, string? Space, double? UsedPercent);

/// <summary>Section « Connexion » : identifiants, certificat, compte web, et état du serveur une fois connecté.</summary>
public sealed partial class FogServerViewModel : FogSectionViewModel
{
    public FogServerViewModel(FogContext context)
        : base(context)
    {
        ApiToken = Credential("Jeton d'API", () => Fog.ApiToken, v => Fog.ApiToken = v);
        UserToken = Credential("Jeton de l'utilisateur", () => Fog.UserToken, v => Fog.UserToken = v);
        OAuthClientSecret = Credential("Secret du client", () => Fog.OAuthClientSecret, v => Fog.OAuthClientSecret = v);
        Password = Credential("Mot de passe", () => Publish.Password, v => Publish.Password = v);
        Connection.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanAcceptCertificate));
    }

    public override IReadOnlyList<string> IssuePaths =>
        ["serverUrl", "apiToken", "userToken", "authMode", "oAuth", "caFingerprint", "caCertificatePath", "ignoreCertificateErrors", "allowInsecureHttp", "publish.userName", "publish.password"];

    // ----- Adresse (en haut de la page) -----

    public string ServerUrl
    {
        get => Typed.Show(Fog.ServerUrl);
        set => ChangeConnection(Fog.ServerUrl, Typed.Keep(value, (value ?? string.Empty).Trim()), v => Fog.ServerUrl = v, nameof(ServerUrl), nameof(IsHttp));
    }

    /// <summary>Dernier serveur auquel cet ordinateur s'est connecté.</summary>
    public IReadOnlyList<string> KnownServers => Session.Settings.LastFogServer is { Length: > 0 } last ? [last] : [];

    /// <summary>Adresse en http : FOG 1.8 la refuse par défaut, l'accord est à donner ici.</summary>
    public bool IsHttp => Fog.AllowInsecureHttp || Fog.ServerUrl.StartsWith("http:", StringComparison.OrdinalIgnoreCase);

    // ----- Identifiants -----

    public IReadOnlyList<Choice<FogAuthMode>> AuthModes { get; } =
    [
        new(FogAuthMode.Auto, "Automatique", "Selon les valeurs remplies"),
        new(FogAuthMode.BearerToken, "Jeton porteur", "Jeton fog_… de FOG 1.8"),
        new(FogAuthMode.OAuthClientCredentials, "Client OAuth 2"),
        new(FogAuthMode.LegacyTokens, "Jetons d'API et d'utilisateur", "FOG 1.5 et suivants"),
    ];

    public FogAuthMode AuthMode
    {
        get => Fog.AuthMode;
        set => ChangeConnection(Fog.AuthMode, value, v => Fog.AuthMode = v, nameof(AuthMode), nameof(UsesApiToken), nameof(UsesUserToken), nameof(UsesOAuth));
    }

    public bool UsesApiToken => AuthMode != FogAuthMode.OAuthClientCredentials;

    public bool UsesUserToken => AuthMode is FogAuthMode.Auto or FogAuthMode.LegacyTokens;

    public bool UsesOAuth => AuthMode is FogAuthMode.Auto or FogAuthMode.OAuthClientCredentials;

    public FogSecretFieldViewModel ApiToken { get; }

    public FogSecretFieldViewModel UserToken { get; }

    public string? OAuthClientId
    {
        get => Typed.Show(Fog.OAuthClientId);
        set => ChangeConnection(Fog.OAuthClientId, Typed.Keep(value, Optional(value)), v => Fog.OAuthClientId = v, nameof(OAuthClientId));
    }

    public FogSecretFieldViewModel OAuthClientSecret { get; }

    public string? OAuthScope
    {
        get => Fog.OAuthScope;
        set => ChangeConnection(Fog.OAuthScope, Verbatim(value), v => Fog.OAuthScope = v, nameof(OAuthScope));
    }

    /// <summary>Compte de l'interface web : place des nœuds, WinPE et groupes d'un profil d'inscription, hors de portée de l'API.</summary>
    public string? UserName
    {
        get => Publish.UserName;
        set => ChangeConnection(Publish.UserName, Verbatim(value), v => Publish.UserName = v, nameof(UserName));
    }

    public FogSecretFieldViewModel Password { get; }

    // ----- Certificat -----

    public string? CaFingerprint
    {
        get => Typed.Show(Fog.CaFingerprint);
        set => ChangeConnection(Fog.CaFingerprint, Typed.Keep(value, Optional(value)), v => Fog.CaFingerprint = v, nameof(CaFingerprint));
    }

    public string? CaCertificatePath
    {
        get => Fog.CaCertificatePath;
        set => ChangeConnection(Fog.CaCertificatePath, Verbatim(value), v => Fog.CaCertificatePath = v, nameof(CaCertificatePath));
    }

    public bool IgnoreCertificateErrors
    {
        get => Fog.IgnoreCertificateErrors;
        set => ChangeConnection(Fog.IgnoreCertificateErrors, value, v => Fog.IgnoreCertificateErrors = v, nameof(IgnoreCertificateErrors));
    }

    public bool AllowInsecureHttp
    {
        get => Fog.AllowInsecureHttp;
        set => ChangeConnection(Fog.AllowInsecureHttp, value, v => Fog.AllowInsecureHttp = v, nameof(AllowInsecureHttp), nameof(IsHttp));
    }

    /// <summary>Le serveur vient d'être refusé pour son certificat : la page propose de l'accepter.</summary>
    public bool CanAcceptCertificate => Connection.IsCertificateRefused;

    /// <summary>Lit l'autorité publiée par le serveur, retient son empreinte, puis reprend une connexion refusée.</summary>
    [RelayCommand]
    private async Task AcceptCertificateAsync()
    {
        var retry = Connection.IsCertificateRefused;
        FogPublishedAuthority? authority = null;
        var done = await Operation.RunAsync("Lecture du certificat", async (_, token) =>
        {
            var server = FogServerAddress.Parse(Fog.ServerUrl);
            authority = await Context.Access.ReadAuthorityAsync(server, token);
        });
        if (!done || authority is null)
        {
            return;
        }

        CaFingerprint = authority.Fingerprint;
        Operation.Result = $"{authority.Name}, valide jusqu'au {authority.ExpiresAt.ToLocalTime().ToString("d", FrenchFormat.Culture)}";
        if (retry)
        {
            await Connection.ConnectAsync();
        }
    }

    [RelayCommand]
    private void BrowseCertificate()
    {
        if (Context.Dialogs.OpenFile("Certificat de l'autorité", "Certificats (*.cer;*.crt;*.der;*.pem)|*.cer;*.crt;*.der;*.pem|Tous les fichiers (*.*)|*.*") is { } path)
        {
            CaCertificatePath = path;
        }
    }

    // ----- État du serveur -----

    public FogServerState? State => Connection.Server;

    public bool HasState => State is not null;

    public IReadOnlyList<FogServiceState> Services => State?.Services ?? [];

    public IReadOnlyList<FogNodeLine> Nodes => (State?.Nodes ?? []).Select(Line).ToList();

    public string? AuthorityText => State?.Authority is { } authority
        ? $"{authority.Name}, jusqu'au {authority.ExpiresAt.ToLocalTime().ToString("d", FrenchFormat.Culture)}"
        : null;

    public override void OnConnectionChanged()
    {
        base.OnConnectionChanged();
        foreach (var property in new[] { nameof(State), nameof(HasState), nameof(Services), nameof(Nodes), nameof(AuthorityText), nameof(KnownServers) })
        {
            OnPropertyChanged(property);
        }
    }

    public override void Reload()
    {
        ApiToken.Reload();
        UserToken.Reload();
        OAuthClientSecret.Reload();
        Password.Reload();
        Operation.Clear();
        base.Reload();
    }

    private static FogNodeLine Line(FogNodeState node)
    {
        var space = node.Space;
        return new FogNodeLine(
            node.Node.Name ?? node.Node.Ip ?? "?",
            node.Online switch { true => "En ligne", false => "Hors ligne", _ => "Inconnu" },
            node.Online == false,
            space is null ? null : $"{FinishText.Gigabytes(space.Free)} libres sur {FinishText.Gigabytes(space.Total)}",
            space is { Total: > 0 } ? 100.0 * space.Used / space.Total : null);
    }

    /// <summary>Un réglage de la connexion a changé : la connexion ouverte ne lui correspond plus.</summary>
    private void ChangeConnection<T>(T current, T value, Action<T> write, params string[] properties)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(value);
            Connection.Disconnect();
            Changed(properties);
        }
    }

    private FogSecretFieldViewModel Credential(string label, Func<Core.Security.SecretValue?> read, Action<Core.Security.SecretValue?> write) =>
        new(label, Context.Protectors, read, write, () =>
        {
            Connection.Disconnect();
            Changed();
        });
}
