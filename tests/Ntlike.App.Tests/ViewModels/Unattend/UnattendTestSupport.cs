using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.ViewModels.Pages;
using Ntlike.App.ViewModels.Unattend;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Unattend;

/// <summary>Hôte de test des pages « Fichier de réponses » et « Domaine » : tout est en mémoire, sans délai.</summary>
internal sealed class UnattendHost : IDisposable
{
    public UnattendHost(Preset? preset = null, bool isWindows = true, bool canProtect = true, FakeImageInventory? inventory = null)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IPlanInputs>(Inputs);
            services.AddSingleton<IImageInventory>(inventory ?? new FakeImageInventory());
            services.AddSingleton<IProcessRunner>(Processes);
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IDismService>(new FakeDismService());
            services.AddSingleton<IHostEnvironment>(new Environment(isWindows));
            services.AddSingleton<ISecretProtector>(new ReversingProtector(canProtect));
            services.AddSingleton<ISrvLookup>(Dns);
            services.AddSingleton<ITcpProbe>(Tcp);
            services.AddSingleton<ILdapProbe>(Ldap);
            services.AddSingleton<IServerPageReader>(Pages);
        });
        Host.Session.LoadPreset(preset ?? new Preset(), @"D:\Presets\postes.ntlike.json");
        Host.Session.Settings.WorkspaceRoot = @"C:\NTLike";
    }

    public TestHost Host { get; }

    public InMemoryPlanInputs Inputs { get; } = new();

    public FakeProcessRunner Processes { get; } = new();

    public FakeFileSystem Files { get; } = new();

    public FakeDns Dns { get; } = new();

    public FakeTcp Tcp { get; } = new();

    public FakeLdap Ldap { get; } = new();

    public FakePages Pages { get; } = new();

    public ProjectSession Session => Host.Session;

    public UnattendOptions Unattend => Session.Preset.Unattend;

    public DomainJoinOptions Domain => Session.Preset.Domain;

    public FakeDialogService Dialogs => Host.Dialogs;

    /// <summary>Page affichée, contrôles terminés, preset sans modification.</summary>
    public async Task<T> OpenAsync<T>()
        where T : UnattendPageViewModel
    {
        var page = Host.Main.Pages.OfType<T>().Single();
        page.EditDelay = TimeSpan.Zero;
        await page.OnActivatedAsync();
        await page.Check;
        return page;
    }

    public Task<UnattendViewModel> OpenUnattendAsync() => OpenAsync<UnattendViewModel>();

    public Task<DomainViewModel> OpenDomainAsync() => OpenAsync<DomainViewModel>();

    /// <summary>Exécute une modification et vérifie que le preset est marqué comme modifié.</summary>
    public void AssertDirty(Action edit)
    {
        Session.LoadPreset(Session.Preset, Session.PresetPath);
        Assert.False(Session.IsDirty);
        edit();
        Assert.True(Session.IsDirty);
    }

    public void Dispose() => Host.Dispose();

    private sealed class Environment(bool isWindows) : IHostEnvironment
    {
        public bool IsWindows => isWindows;

        public bool IsElevated => true;

        public string OsDescription => "Test";

        public Architecture OsArchitecture => Architecture.X64;
    }
}

/// <summary>« Chiffrement » visible dans les tests : le texte à l'envers.</summary>
internal sealed class ReversingProtector(bool isAvailable) : ISecretProtector
{
    public string Id => "test";

    public bool IsAvailable => isAvailable;

    public string Protect(string plainText) => new(plainText.Reverse().ToArray());

    public string Unprotect(string protectedData) => new(protectedData.Reverse().ToArray());
}

internal sealed class FakeDns : ISrvLookup
{
    public List<SrvRecord> Records { get; } = [];

    public Exception? Failure { get; set; }

    /// <summary>Attend l'annulation au lieu de répondre.</summary>
    public bool Hangs { get; set; }

    public string? LastName { get; private set; }

    public async Task<IReadOnlyList<SrvRecord>> LookupAsync(string name, CancellationToken cancellationToken = default)
    {
        LastName = name;
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return Failure is null ? Records : throw Failure;
    }
}

internal sealed class FakeTcp : ITcpProbe
{
    public HashSet<string> Reachable { get; } = [];

    public Task<TimeSpan?> ConnectAsync(string host, int port, CancellationToken cancellationToken = default) =>
        Task.FromResult(Reachable.Contains(host) ? TimeSpan.FromMilliseconds(3) : (TimeSpan?)null);
}

/// <summary>Serveurs LDAP d'essai : le compte trouvé, ou le refus, par nom.</summary>
internal sealed class FakeLdap : ILdapProbe
{
    public Dictionary<string, object?> Servers { get; } = [];

    /// <summary>Refus de StartTLS.</summary>
    public LdapProbeException? EncryptionFailure { get; set; }

    public List<LdapQuestion> Questions { get; } = [];

    public Task<LdapAnswer> AskAsync(LdapQuestion question, CancellationToken cancellationToken = default)
    {
        Questions.Add(question);
        return Servers.GetValueOrDefault(question.Server.Host, new LdapProbeException("pas de réponse (port 389)")) switch
        {
            LdapProbeException refusal => Task.FromException<LdapAnswer>(refusal),
            var user => Task.FromResult(new LdapAnswer(question.StartTls || question.Server.IsTls, (string?)user)),
        };
    }

    public Task CheckEncryptionAsync(LdapQuestion question, CancellationToken cancellationToken = default) =>
        EncryptionFailure is null ? Task.CompletedTask : Task.FromException(EncryptionFailure);
}

/// <summary>Pages des serveurs d'essai.</summary>
internal sealed class FakePages : IServerPageReader
{
    public Dictionary<string, byte[]> Contents { get; } = [];

    public Task<byte[]?> ReadAsync(Uri address, CancellationToken cancellationToken = default) => Task.FromResult(Contents.GetValueOrDefault(address.ToString()));
}
