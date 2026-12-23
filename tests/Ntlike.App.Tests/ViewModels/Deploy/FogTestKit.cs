using System.Collections;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Deploy;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Finish;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.App.Tests.ViewModels.Deploy;

/// <summary>Application avec un serveur FOG en mémoire, des fichiers simulés et un chiffrement disponible.</summary>
internal sealed class FogHost : IDisposable
{
    public FogHost(bool canProtect = true, Action<IServiceCollection>? configure = null)
    {
        Host = new TestHost(services =>
        {
            services.AddSingleton<IFileSystem>(Files);
            services.AddSingleton<IProcessRunner>(Processes);
            services.AddSingleton<IShellService>(Shell);
            if (canProtect)
            {
                services.AddSingleton<ISecretProtector, FakeSecretProtector>();
            }

            configure?.Invoke(services);
        });
    }

    public TestHost Host { get; }

    public FakeFileSystem Files { get; } = new();

    public FakeShell Shell { get; } = new();

    public FakeProcessRunner Processes { get; } = new();

    public FakeFogSite Site => Host.Get<FakeFogSite>();

    public FakeFogAccess Access => (FakeFogAccess)Host.Get<FogSystemAccess>();

    public FakePxeNetwork Network => Host.Get<FakePxeNetwork>();

    public FakeDialogService Dialogs => Host.Dialogs;

    public FogConnection Connection => Host.Get<FogConnection>();

    public FogViewModel Page => Host.Get<FogViewModel>();

    public PxeViewModel Pxe => Host.Get<PxeViewModel>();

    public FogOptions Fog => Host.Session.Preset.Deployment.Fog;

    public string Log => Host.Main.Log.ToText();

    /// <summary>Ouvre la connexion avec le jeton que le serveur accepte.</summary>
    public async Task<FogViewModel> ConnectAsync(bool withAccount = false)
    {
        Fog.ServerUrl = FakeFogSite.Url;
        Fog.ApiToken = SecretValue.FromPlain(FakeFogSite.Token);
        if (withAccount)
        {
            Fog.Publish.UserName = "fog";
            Fog.Publish.Password = SecretValue.FromPlain(FakeFogSite.WebPassword);
        }

        var page = Page;
        await Connection.ConnectAsync();
        Assert.True(Connection.IsConnected, Connection.Error + " " + Connection.Detail);
        return page;
    }

    /// <summary>Attend la fin d'un travail lancé par la page.</summary>
    public static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "Rien ne s'est passé après 5 s.");
    }

    public void Dispose() => Host.Dispose();
}

/// <summary>Propriétés d'une partie du preset, trouvées par réflexion.</summary>
internal static class PresetPaths
{
    /// <summary>Chemins des valeurs (<c>Publish.UserName</c>) ; les listes et les secrets comptent pour une valeur.</summary>
    public static IEnumerable<string> Of(Type type) => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p is { CanRead: true, CanWrite: true })
        .SelectMany(p => IsGroup(p.PropertyType) ? Of(p.PropertyType).Select(c => p.Name + "." + c) : [p.Name]);

    /// <summary>Valeurs de tous les chemins, en texte comparable.</summary>
    public static Dictionary<string, string> Read(object root) => Of(root.GetType()).ToDictionary(p => p, p => Text(Value(root, p)));

    private static bool IsGroup(Type type) => type is { IsClass: true } && type != typeof(string) && type != typeof(SecretValue) && !type.IsAssignableTo(typeof(IEnumerable));

    private static object? Value(object root, string path) =>
        path.Split('.').Aggregate((object?)root, (current, name) => current!.GetType().GetProperty(name)!.GetValue(current));

    private static string Text(object? value) => value switch
    {
        null => "null",
        string text => "« " + text + " »",
        SecretValue secret => secret.Storage + ":" + secret.Data,
        FogModelDrivers model => $"{model.Enabled}|{model.Model}|{model.Match}|{model.Path}|{model.Pack?.Model}",
        IEnumerable items => "[" + string.Join(", ", items.Cast<object>().Select(Text)) + "]",
        _ => value.ToString()!,
    };
}
