using System.Security.Cryptography;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Section « Client » : client FOG installé dans Windows.</summary>
public sealed partial class FogClientViewModel : FogSectionViewModel
{
    public FogClientViewModel(FogContext context)
        : base(context)
    {
        EnrollmentToken = Secret("Jeton d'inscription", () => Fog.AgentEnrollmentToken, v => Fog.AgentEnrollmentToken = v);
    }

    public override IReadOnlyList<string> IssuePaths => ["installClient", "client", "agentEnrollmentToken", "delayClient"];

    public bool InstallClient
    {
        get => Fog.InstallClient;
        set => Change(Fog.InstallClient, value, v => Fog.InstallClient = v, nameof(InstallClient));
    }

    public IReadOnlyList<Choice<FogClientKind>> Kinds { get; } =
    [
        new(FogClientKind.Agent, "Agent FOG 1.8"),
        new(FogClientKind.Legacy, "FOG Client 0.13"),
    ];

    public FogClientKind Kind
    {
        get => Fog.ClientKind;
        set => Change(Fog.ClientKind, value, v => Fog.ClientKind = v, nameof(Kind), nameof(IsAgent), nameof(IsLegacy));
    }

    public bool IsAgent => Kind == FogClientKind.Agent;

    public bool IsLegacy => !IsAgent;

    public string? MsiPath
    {
        get => Fog.ClientMsiPath;
        set => Change(Fog.ClientMsiPath, Optional(value), v => Fog.ClientMsiPath = v, nameof(MsiPath));
    }

    public string? DownloadUrl
    {
        get => Fog.ClientDownloadUrl;
        set => Change(Fog.ClientDownloadUrl, Optional(value), v => Fog.ClientDownloadUrl = v, nameof(DownloadUrl));
    }

    public string? Sha256
    {
        get => Fog.ClientMsiSha256;
        set => Change(Fog.ClientMsiSha256, Optional(value), v => Fog.ClientMsiSha256 = v, nameof(Sha256));
    }

    public string? ServerAddress
    {
        get => Fog.ClientServerAddress;
        set => Change(Fog.ClientServerAddress, Optional(value), v => Fog.ClientServerAddress = v, nameof(ServerAddress));
    }

    /// <summary>Adresse retenue sans saisie : celle du serveur FOG.</summary>
    public string? ServerPlaceholder => FogServerAddress.TryParse(Fog.ServerUrl, out var server) ? server.Host : null;

    public bool Https
    {
        get => Fog.ClientHttps;
        set => Change(Fog.ClientHttps, value, v => Fog.ClientHttps = v, nameof(Https));
    }

    public bool Tray
    {
        get => Fog.ClientTray;
        set => Change(Fog.ClientTray, value, v => Fog.ClientTray = v, nameof(Tray));
    }

    public bool DelayUntilSetupComplete
    {
        get => Fog.DelayClientUntilSetupComplete;
        set => Change(Fog.DelayClientUntilSetupComplete, value, v => Fog.DelayClientUntilSetupComplete = v, nameof(DelayUntilSetupComplete));
    }

    public FogSecretFieldViewModel EnrollmentToken { get; }

    [RelayCommand]
    private void BrowseMsi()
    {
        if (Context.Dialogs.OpenFile("Client FOG", "Paquets Windows Installer (*.msi)|*.msi") is { } path)
        {
            MsiPath = path;
        }
    }

    /// <summary>Empreinte du fichier MSI choisi.</summary>
    [RelayCommand]
    private async Task ComputeHashAsync()
    {
        var path = MsiPath;
        string? hash = null;
        var done = await Operation.RunAsync("Empreinte du fichier", async (_, token) =>
        {
            if (path is null)
            {
                throw new InvalidOperationException("Choisissez d'abord le fichier MSI.");
            }

            hash = await Task.Run(
                async () =>
                {
                    await using var stream = File.OpenRead(path);
                    return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                },
                token);
        });
        if (done)
        {
            Sha256 = hash;
        }
    }

    public override void Reload()
    {
        EnrollmentToken.Reload();
        base.Reload();
    }

    public override void OnVisibleChanged(bool isVisible)
    {
        // L'adresse du serveur a pu changer dans une autre section.
        OnPropertyChanged(nameof(ServerPlaceholder));
    }
}
