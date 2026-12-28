using System.Text;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests;

/// <summary>
/// Aucune commande n'affiche les secrets d'un preset, sous quelque forme que ce soit (texte, base64). Le preset de ces tests
/// renseigne tous les secrets possibles, en clair et avec des valeurs que la détection automatique ne peut pas deviner.
/// </summary>
public sealed class SecretLeakTests : IDisposable
{
    private const string Source = @"D:\ISO\Win11.iso";

    private readonly CliTestHost _host = new();
    private readonly TemporaryDirectory _directory = new();
    private readonly List<string> _values = [];
    private readonly string _preset;

    public SecretLeakTests()
    {
        var preset = TestPresets.Simple();
        preset.Unattend.Enabled = true;
        preset.Unattend.EmbedInImage = true;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = Secret("compte") });
        preset.Unattend.AdministratorPassword = Secret("administrateur");
        preset.Unattend.AutoLogon = new AutoLogonOptions { Enabled = true, Username = "admin", Password = Secret("session") };
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "exemple.local";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = Secret("jonction");
        preset.Domain.MachinePassword = Secret("machine");
        var fog = preset.Deployment.Fog;
        fog.Enabled = true;
        fog.ServerUrl = "https://fog.exemple.local/fog";
        fog.InstallClient = false;
        fog.GenerateIpxeMenu = true;
        fog.GenerateSnapins = true;
        fog.ApiToken = Secret("api");
        fog.UserToken = Secret("utilisateur");
        fog.OAuthClientId = "ntlike";
        fog.OAuthClientSecret = Secret("oauth");
        fog.AgentEnrollmentToken = Secret("inscription");
        fog.Publish.Enabled = true;
        fog.Publish.UploadSnapins = true;
        fog.Publish.ActiveDirectoryDefaults = true;
        fog.Publish.UserName = "ntlike";
        fog.Publish.Password = Secret("interface-web");
        fog.Ssh.Enabled = true;
        fog.Ssh.UserName = "ntlike";
        fog.Ssh.HostKeyFingerprint = "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU";
        fog.Ssh.Password = Secret("ssh");
        preset.Additions.Certificates.Add(new CertificateAddition { Path = _directory.Write("poste.pfx", "certificat"), Store = CertificateStoreKind.Personal, Password = Secret("certificat") });
        preset.Additions.WifiProfiles.Add(new WifiProfileAddition { Ssid = "Bureau", Key = Secret("wifi") });
        preset.Additions.NetworkDrives.Add(new NetworkDriveAddition { Letter = "S", Path = @"\\serveur\commun", Account = @"exemple\lecture", Password = Secret("lecteur") });
        var wds = preset.Deployment.Wds;
        wds.Enabled = true;
        wds.Server = "wds01";
        wds.ConfigureClientUnattend = true;
        wds.AllowHandsFreeOverride = true;
        wds.ClientDomain = "exemple.local";
        wds.ClientUsername = "wds";
        wds.ClientPassword = Secret("wds");
        var network = preset.Deployment.Network;
        network.Enabled = true;
        network.SharePath = @"\\serveur\images$";
        network.ShareUser = @"exemple\lecture";
        network.SharePassword = Secret("partage");
        network.EmbedSharePassword = true;
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Agent", Kind = SoftwareKind.Exe, Source = _directory.Write("agent.exe", "agent"), Arguments = "/S /cle={secret}", SecretArguments = Secret("logiciel") });
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Inscription", Kind = ScriptKind.Cmd, Content = "echo inscription", SecretArguments = Secret("script") });
        _preset = _directory.Save(preset);

        // Tout secret ajouté au format des presets doit l'être aussi ici.
        Assert.Equal(_values.Order(StringComparer.Ordinal), PresetSecrets.Find(preset).Select(s => s.Secret.Data!).Order(StringComparer.Ordinal));
        Assert.Equal(CountSecretProperties(), _values.Count);
    }

    public void Dispose()
    {
        _host.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public void Commands_NeverPrintSecrets()
    {
        string[][] commands =
        [
            ["plan", _preset, "--source", Source],
            ["plan", _preset, "--source", Source, "--commands"],
            ["plan", _preset, "--source", Source, "--commands", "--resolve-secrets"],
            ["plan", _preset, "--source", Source, "--commands", "--resolve-secrets", "--json"],
            ["validate", _preset],
            ["validate", _preset, "--json"],
            ["validate", _preset, "--source", Source, "--resolve-secrets", "--json"],
            ["build", _preset, "--source", Source, "--what-if", "--verbose"],
            ["export-script", _preset, "--source", Source, "-o", _directory.File("construction.ps1")],
            ["export-script", _preset, "--source", Source, "-o", _directory.File("construction.ps1"), "--sensitive-dir", _directory.File("sensibles")],
            ["preset", "show", _preset],
            ["preset", "show", _preset, "--json"],
            ["preset", "upgrade", _preset, "-o", _directory.File("nouveau.ntlike.json")],
            ["secret", "check", _preset],
            ["secret", "check", _preset, "--decrypt", "--json"],
            ["unattend", "generate", _preset, "-o", _directory.File("autounattend.xml")],
            ["unattend", "generate", _preset, "--no-secrets"],
            ["fog", "artifacts", _preset, "-o", _directory.File("fog")],
            ["wds", "scripts", _preset, "-o", _directory.File("wds")],
            ["network-kit", "generate", _preset, "-o", _directory.File("kit")],
            ["fog", "test", _preset, "--server", "http://fog.exemple.local/fog"],
        ];

        foreach (var command in commands)
        {
            var text = string.Join(' ', command);
            var result = _host.Run(command);

            // Les commandes vont jusqu'au bout ; seul l'envoi d'un jeton en HTTP est refusé.
            Assert.True(result.ExitCode == (command[0] == "fog" && command[1] == "test" ? ExitCodes.InvalidArguments : ExitCodes.Success), $"{text} : {result.All}");
            Assert.True(result.All.Trim().Length > 0, text);
            AssertNoSecret(result.All, text);
        }

        // Le script exporté ne contient aucun secret ; les fichiers sensibles sont à part.
        AssertNoSecret(File.ReadAllText(_directory.File("construction.ps1")), "script exporté");
        Assert.NotEmpty(Directory.GetFiles(_directory.File("sensibles")));
    }

    private SecretValue Secret(string name)
    {
        var value = $"Xq7-{name}-Zk4";
        _values.Add(value);
        return SecretValue.FromPlain(value);
    }

    private void AssertNoSecret(string text, string context)
    {
        foreach (var value in _values)
        {
            string[] forms =
            [
                value,
                Uri.EscapeDataString(value),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value)),
                Convert.ToBase64String(Encoding.Unicode.GetBytes(value)),

                // Forme « masquée » des fichiers de réponses : base64 de la valeur suivie du nom de l'élément.
                Convert.ToBase64String(Encoding.Unicode.GetBytes(value + "Password")),
                Convert.ToBase64String(Encoding.Unicode.GetBytes(value + "AdministratorPassword")),
            ];
            Assert.All(forms, form => Assert.False(text.Contains(form, StringComparison.Ordinal), $"{context} : secret affiché ({value})."));
        }
    }

    /// <summary>Nombre de propriétés <see cref="SecretValue"/> du modèle (une par élément de liste).</summary>
    private static int CountSecretProperties()
    {
        var types = typeof(Preset).Assembly.GetTypes().Where(t => t is { IsClass: true, IsPublic: true, Namespace: "Ntlike.Core.Presets" });
        return types.SelectMany(t => t.GetProperties()).Count(p => p.PropertyType == typeof(SecretValue) && p.SetMethod is { IsPublic: true } && p.DeclaringType != typeof(PresetSecretReference));
    }
}
