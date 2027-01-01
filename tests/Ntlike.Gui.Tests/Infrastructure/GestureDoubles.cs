using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Conversion;
using Ntlike.App.Services.Desktop;
using Ntlike.App.Services.Downloads;
using Ntlike.App.Services.Exchange;
using Ntlike.App.Services.Integrate;
using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.App.Services.Unattend;
using Ntlike.App.Services.Usb;
using Ntlike.App.ViewModels.Exchange;
using Ntlike.Core.Imaging;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Presets;
using Ntlike.Gui.Tests.Scenarios;
using Ntlike.Tests.Shared;

namespace Ntlike.Gui.Tests.Infrastructure;

/// <summary>
/// Tout ce qu'un bouton peut atteindre hors de la fenêtre et que <c>TestHost</c> ne remplace pas : Explorateur, navigateur, fenêtres modales,
/// réseau, fichiers de preset, disques. Rien n'est fait, tout est noté.
/// </summary>
internal sealed class GestureDoubles : IDisposable, IUsbKeyDialog, IConversionDialog, IDriverPackPicker, IExchangeWindows, IPresetDialogs, IPresetFileStore,
    ISrvLookup, ITcpProbe, ILdapProbe, IServerPageReader, ILocalNetwork, IUsbDiskReader, ISleepBlocker
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ntlike-gestes-");

    /// <summary>Ce qui a été demandé, dans l'ordre.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>Le même scénario, sans accès à l'ordinateur ; ses propres doublures gardent la priorité.</summary>
    public GuiScenario Protect(GuiScenario scenario) => scenario with
    {
        Services = services =>
        {
            Register(services);
            scenario.Services?.Invoke(services);
        },
        Prepare = (host, dism) =>
        {
            host.Session.Settings.WorkspaceRoot = Path.Combine(_folder.FullName, "NTLike");
            host.Session.Settings.ImagesFolder = Path.Combine(_folder.FullName, "Images");
            scenario.Prepare(host, dism);
            host.Dialogs.Otherwise = Choose;
            if (host.Trials.States.Count == 0)
            {
                // Une machine d'essai déjà éteinte : l'essai finit aussitôt.
                host.Trials.States = [TrialSamples.Over, TrialSamples.Over];
                host.Trials.Screen ??= static _ => TrialScenarios.Picture(64, 48);
            }
        },
    };

    /// <summary>Ce que l'utilisateur choisit dans une boîte de fichiers : un vrai fichier vide, un vrai dossier, un fichier à écrire.</summary>
    private string Choose(string kind, string filter)
    {
        if (kind == "dossier")
        {
            return _folder.CreateSubdirectory("Choix").FullName;
        }

        var pattern = filter.Split('|').ElementAtOrDefault(1)?.Split(';')[0] ?? string.Empty;
        var name = "choix" + (pattern.StartsWith("*.", StringComparison.Ordinal) && pattern != "*.*" ? pattern[1..] : ".txt");
        var path = Path.Combine(_folder.CreateSubdirectory(kind == "enregistrer" ? "Sorties" : "Choix").FullName, name);
        if (kind != "enregistrer" && !File.Exists(path))
        {
            File.WriteAllText(path, string.Empty);
        }

        return path;
    }

    public void Dispose()
    {
        try
        {
            _folder.Delete(recursive: true);
        }
        catch (IOException)
        {
            // Un fichier se ferme encore : le système nettoiera.
        }
    }

    void IUsbKeyDialog.Show(string? source, string? name) => Calls.Add("fenêtre « Clé USB »");

    void IConversionDialog.Show(ConversionStart start) => Calls.Add("fenêtre « Convertir »");

    bool IExchangeWindows.Show(ExchangeWindowViewModel window) => Note("fenêtre " + window.GetType().Name, false);

    public Task<DriverPackReference?> PickAsync(DriverPackQuery? query, DriverPackReference? current = null) =>
        Task.FromResult(Note<DriverPackReference?>("fenêtre « Pack de pilotes »", null));

    public PresetTemplateChoice? ChooseTemplate(IReadOnlyList<PresetTemplateInfo> templates) => Note<PresetTemplateChoice?>("fenêtre « Modèles »", null);

    public PresetProperties? EditProperties(PresetProperties current) => Note<PresetProperties?>("fenêtre « Propriétés »", null);

    public PresetSaveChoice ConfirmSave(PresetSaveWarning warning) => Note("fenêtre « Enregistrer »", PresetSaveChoice.Cancel);

    public LoadedPreset Load(string path)
    {
        Calls.Add("lecture de " + path);
        return new LoadedPreset(new Preset(), [], Preset.CurrentSchemaVersion, WasMigrated: false);
    }

    public void Save(string path, Preset preset) => Calls.Add("écriture de " + path);

    public Task<IReadOnlyList<SrvRecord>> LookupAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(Note<IReadOnlyList<SrvRecord>>("DNS " + name, []));

    public Task<TimeSpan?> ConnectAsync(string host, int port, CancellationToken cancellationToken = default) =>
        Task.FromResult(Note<TimeSpan?>("connexion à " + host, null));

    public Task<LdapAnswer> AskAsync(LdapQuestion question, CancellationToken cancellationToken = default) =>
        Task.FromResult(Note("LDAP", new LdapAnswer(true, null)));

    public Task CheckEncryptionAsync(LdapQuestion question, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<byte[]?> IServerPageReader.ReadAsync(Uri address, CancellationToken cancellationToken) => Task.FromResult(Note<byte[]?>("page " + address, null));

    public IReadOnlyList<NetworkAdapterAddition> ReadCards() => Note<IReadOnlyList<NetworkAdapterAddition>>("cartes réseau", []);

    public ProxyAddition? ReadProxy() => Note<ProxyAddition?>("proxy", null);

    public IReadOnlyList<NetworkDriveAddition> ReadDrives() => Note<IReadOnlyList<NetworkDriveAddition>>("lecteurs réseau", []);

    Task<IReadOnlyList<UsbDisk>> IUsbDiskReader.ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Note("disques", UsbScenarios.Disks));

    public IDisposable Begin() => new MemoryStream();

    private void Register(IServiceCollection services)
    {
        services.AddSingleton<IShellService>(new ShellService(info => Calls.Add($"programme {info.FileName} {info.Arguments}")));
        services.AddSingleton<IUsbKeyDialog>(this);
        services.AddSingleton<IConversionDialog>(this);
        services.AddSingleton<IDriverPackPicker>(this);
        services.AddSingleton<IExchangeWindows>(this);
        services.AddSingleton<IPresetDialogs>(this);
        services.AddSingleton<IPresetFileStore>(this);
        services.AddSingleton<ISrvLookup>(this);
        services.AddSingleton<ITcpProbe>(this);
        services.AddSingleton<ILdapProbe>(this);
        services.AddSingleton<IServerPageReader>(this);
        services.AddSingleton<ILocalNetwork>(this);
        services.AddSingleton<IUsbDiskReader>(this);
        services.AddSingleton<ISleepBlocker>(this);

        // Le serveur de fichiers de TestHost, qui ne contacte personne.
        services.AddSingleton(sp => new ImageDownloader(sp.GetRequiredService<FileDownloader>(), new MediaPreparer(sp.GetRequiredService<IDismService>())));
    }

    private T Note<T>(string call, T answer)
    {
        Calls.Add(call);
        return answer;
    }
}
