using System.Text;
using System.Text.Json.Nodes;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

/// <summary>Un assistant lit et change un preset sans jamais en apprendre un secret.</summary>
public class PresetViewTests
{
    private const string Variable = "NTLIKE_ESSAI_SECRET";

    /// <summary>Un secret de chaque sorte : champs de secret, valeurs marquées, clés de produit, mots de passe dans un texte.</summary>
    internal static (Preset Preset, IReadOnlyList<string> Secrets) WithEverySecret()
    {
        var preset = PresetFiller.Full();
        var secrets = new List<string> { "valeur-de-la-variable" };
        foreach (var (i, found) in PresetSecrets.Find(preset).Index())
        {
            var value = $"Mot2passe-{i:000}é&";
            (found.Secret.Storage, found.Secret.Data) = i % 3 == 2 ? (SecretStorage.Protected, value) : (SecretStorage.Plain, value);
            secrets.Add(value);
        }

        preset.Domain.Password = SecretValue.FromEnvironment(Variable);
        preset.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "Licence", Type = RegistryValueType.String, Data = "Marque-1!", Sensitive = true });
        preset.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "DefaultPassword", Type = RegistryValueType.String, Data = "Marque-2!" });
        preset.Additions.EnvironmentVariables.Add(new() { Name = "API_TOKEN", Value = "Marque-3!" });
        preset.PostSetup.Scripts.Add(new() { Name = "Inscription", Content = "inscrire Marque-4!", Arguments = "Marque-5!", ContainsSecret = true });
        preset.PostSetup.Scripts.Add(new() { Name = "Compte", Content = "net user martin Marque-6! /add" });
        preset.Unattend.Fragments.Add(new() { Name = "A", Xml = "<component name=\"A\"><AutoLogon><Password><Value>Marque-7!</Value></Password></AutoLogon></component>" });
        preset.Unattend.ProductKey = "ABCDE-FGHIJ-KLMNO-PQRST-UVWXY";
        secrets.AddRange(["Marque-1!", "Marque-2!", "Marque-3!", "inscrire Marque-4!", "Marque-4!", "Marque-5!", "Marque-6!", "Marque-7!", preset.Unattend.ProductKey]);
        return (preset, secrets);
    }

    private static PresetView View(Preset preset, bool showNames = false) => PresetView.Of(preset, showNames, name => name == Variable ? "valeur-de-la-variable" : null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoSecret_IsShown(bool showNames)
    {
        var (preset, secrets) = WithEverySecret();
        var view = View(preset, showNames);

        var text = view.Read()!.ToJsonString(PresetSerializer.WriteOptions);
        Assert.All(secrets, s => Assert.DoesNotContain(s, text, StringComparison.Ordinal));
        Assert.Contains(Variable, text, StringComparison.Ordinal);

        // Un texte qui n'est pas le preset : message, plan, fichier de réponses.
        foreach (var secret in view.Secrets)
        {
            var said = view.Clean($"a {secret} b {Convert.ToBase64String(Encoding.Unicode.GetBytes(secret))} c {Uri.EscapeDataString(secret)} d");
            Assert.DoesNotContain(secret, said, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToBase64String(Encoding.Unicode.GetBytes(secret)), said, StringComparison.Ordinal);
            Assert.DoesNotContain(Uri.EscapeDataString(secret), said, StringComparison.Ordinal);
        }
    }

    /// <summary>Chaque texte que l'export anonyme remplacerait est masqué, sauf les textes libres et les noms d'images ; un réglage inconnu aussi.</summary>
    [Fact]
    public void Names_AreHiddenUnlessAsked()
    {
        var preset = PresetFiller.Full(text: path => $"Zorglub {path.Replace("[]", string.Empty, StringComparison.Ordinal)}");
        var hidden = View(preset).Read()!;
        var shown = View(preset, showNames: true).Read()!;
        var masked = 0;
        PresetAnonymizer.Walk(PresetTree.ToJson(preset), PresetParts.Defaults, PresetContract.PresetTypeInfo, string.Empty, (path, property, value) =>
        {
            var kind = PrivacyMap.Of(path);
            var isKey = PresetComparison.IsSecretName(property.Name);
            var text = (string?)PresetContract.FindNode(hidden, path) ?? string.Empty;

            // D'un disque, seul le numéro de série est masqué.
            if (kind is not (PrivacyKind.Public or PrivacyKind.Free or PrivacyKind.Name or PrivacyKind.Disk) && value.Contains("Zorglub", StringComparison.Ordinal))
            {
                Assert.True(!text.Contains("Zorglub", StringComparison.Ordinal), path);
                masked++;
            }

            if (!isKey && value.StartsWith("Zorglub", StringComparison.Ordinal))
            {
                // Ce que le preset dit secret le reste.
                var visible = (string?)PresetContract.FindNode(shown, path) ?? string.Empty;
                Assert.True(visible == value || visible.Contains(PresetView.HiddenSecret, StringComparison.Ordinal), path);
            }

            return value;
        });
        Assert.True(masked > 100, $"{masked} réglages masqués");
    }

    [Fact]
    public void AnElsewhereKnownName_IsHiddenInTexts()
    {
        var preset = new Preset { Unattend = { LocalAccounts = [new() { Name = "camille" }] }, Drivers = { Sources = [new() { Path = @"C:\Users\camille\Pilotes\carte.inf" }] } };
        var view = View(preset);

        Assert.Equal("Compte [masqué : compte] ajouté", view.Clean("Compte camille ajouté"));
        Assert.Equal(@"[masqué]\carte.inf", (string?)view.Read("drivers.sources[0].path"));
        Assert.Equal("[masqué : compte]", (string?)view.Read("unattend.localAccounts[0].name"));
        Assert.True(view.Hides("unattend"));
        Assert.False(view.Hides("services"));
        Assert.Null(view.Read("unattend.rien"));
    }

    [Fact]
    public void Patch_ChangesOnlyWhatItSays()
    {
        var preset = new Preset { Unattend = { TimeZone = "UTC", LocalAccounts = [new() { Name = "camille", Password = SecretValue.FromPlain("Mot2passe") }] } };
        var result = Apply(preset, """
            [{"op":"replace","path":"/unattend/timeZone","value":"Romance Standard Time"},
             {"op":"add","path":"unattend.localAccounts[-]","value":{"name":"atelier","password":{"storage":"prompt"}}},
             {"op":"add","path":"/components/removeAppx/-","value":"Microsoft.BingNews"},
             {"op":"move","from":"/unattend/localAccounts/0","path":"/unattend/localAccounts/1"}]
            """);

        Assert.Equal("Romance Standard Time", result.Preset.Unattend.TimeZone);
        Assert.Equal(["atelier", "camille"], result.Preset.Unattend.LocalAccounts.Select(a => a.Name));
        Assert.Equal("Mot2passe", result.Preset.Unattend.LocalAccounts[1].Password!.Data);
        Assert.Equal("UTC", preset.Unattend.TimeZone);
        Assert.Contains(result.Changes, c => c.Path == "unattend.timeZone");
        Assert.Empty(result.SecretsAtRisk);
    }

    [Theory]
    [InlineData("""[{"op":"copy","from":"/unattend/administratorPassword/data","path":"/description"}]""", "ne se copie pas")]
    [InlineData("""[{"op":"copy","from":"/unattend","path":"/unattend"}]""", "ne se copie pas")]
    [InlineData("""[{"op":"move","from":"/registry/operations/0/data","path":"/registry/operations/0/comment"}]""", "ne se copie pas")]
    [InlineData("""[{"op":"test","path":"/unattend/administratorPassword/data","value":"Mot2passe"}]""", "ne se compare pas")]
    [InlineData("""[{"op":"test","path":"/registry/operations/0","value":{}}]""", "ne se compare pas")]
    [InlineData("""[{"op":"replace","path":"/registry/operations/0/sensitive","value":false}]""", "lisible")]
    [InlineData("""[{"op":"replace","path":"/postSetup/scripts/0/containsSecret","value":false}]""", "lisible")]
    [InlineData("""[{"op":"replace","path":"/unattend/administratorPassword","value":{"storage":"plain","data":"abc"}}]""", "n'écrit pas de mot de passe")]
    [InlineData("""[{"op":"replace","path":"/unattend/administratorPassword/storage","value":"protected"},{"op":"replace","path":"/unattend/administratorPassword/data","value":"abc"}]""", "n'écrit pas de mot de passe")]
    [InlineData("""[{"op":"replace","path":"/registry/operations/0/data","value":"********"}]""", "par son masque")]
    [InlineData("""[{"op":"add","path":"/unattend/rien","value":1}]""", "n'existe pas")]
    [InlineData("""[{"op":"replace","path":"/unattend/enabled","value":"peut-être"}]""", "Valeur refusée")]
    [InlineData("""[{"op":"remove","path":"/unattend/localAccounts/4"}]""", "Rien à")]
    [InlineData("""[{"op":"replace","path":"","value":{}}]""", "entier")]
    [InlineData("""[{"op":"efface","path":"/name"}]""", "n'existe pas")]
    public void Patch_RefusesWhatWouldShowOrWriteASecret(string operations, string reason)
    {
        var preset = new Preset
        {
            Unattend = { AdministratorPassword = SecretValue.FromPlain("Mot2passe") },
            Registry = { Operations = [new() { Key = @"HKLM\SOFTWARE\A", Name = "Licence", Type = RegistryValueType.String, Data = "Marque-1!", Sensitive = true }] },
            PostSetup = { Scripts = [new() { Name = "A", Content = "inscrire Marque-4!", ContainsSecret = true }] },
        };

        var error = Assert.Throws<PresetPatchException>(() => Apply(preset, operations));
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Mot2passe", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Marque", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Changer l'adresse d'un serveur enverrait le jeton ailleurs.</summary>
    [Theory]
    [InlineData("""[{"op":"replace","path":"/deployment/fog/serverUrl","value":"https://ailleurs.test/fog"}]""", "deployment.fog.serverUrl")]
    [InlineData("""[{"op":"replace","path":"/deployment/fog/apiToken","value":{"storage":"environment","data":"AUTRE"}}]""", "deployment.fog.apiToken")]
    [InlineData("""[{"op":"replace","path":"/postSetup/software/0/source","value":"D:\\autre.exe"}]""", "postSetup.software[0].source")]
    [InlineData("""[{"op":"replace","path":"/deployment/fog/menu/timeoutSeconds","value":7}]""", null)]
    [InlineData("""[{"op":"replace","path":"/unattend/timeZone","value":"UTC"}]""", null)]
    [InlineData("""[{"op":"replace","path":"/domain/password","value":{"storage":"prompt"}}]""", null)]
    public void Patch_SaysWhichSecretWouldGoElsewhere(string operations, string? path)
    {
        var preset = new Preset
        {
            Deployment = { Fog = { ServerUrl = "https://fog.exemple.test/fog", ApiToken = SecretValue.FromPlain("jeton-1234") } },
            PostSetup = { Software = [new() { Name = "Agent", Source = @"D:\agent.exe", Arguments = "/cle={secret}", SecretArguments = SecretValue.FromPlain("cle-1234") }] },
        };

        var result = Apply(preset, operations);
        Assert.NotEmpty(result.Changes);
        if (path is null)
        {
            Assert.Empty(result.SecretsAtRisk);
        }
        else
        {
            Assert.Contains(result.SecretsAtRisk, p => PresetParts.IsWithin(p, path));
        }
    }

    [Fact]
    public void PointersAndPaths_NameTheSameSetting()
    {
        Assert.Equal(PresetPatch.Segments("/unattend/localAccounts/0/name"), PresetPatch.Segments("unattend.localAccounts[0].name"));
        Assert.Equal("unattend.localAccounts[0].name", PresetPatch.Join(PresetPatch.Segments("/unattend/localAccounts/0/name")));
        Assert.Equal(["a/b", "c~d"], PresetPatch.Segments("/a~1b/c~0d"));
    }

    private static PresetPatchResult Apply(Preset preset, string operations) => PresetPatch.Apply(preset, JsonNode.Parse(operations)!.AsArray(), PresetView.Of(preset, showNames: true));
}
