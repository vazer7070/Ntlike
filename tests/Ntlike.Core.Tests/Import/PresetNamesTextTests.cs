using System.Text.Json.Serialization.Metadata;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Import;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

/// <summary>Réglages écrits comme les pages : nom, valeur, élément de liste, et ce qui doit rester caché.</summary>
public sealed class PresetNamesTextTests
{
    private const string Secret = "Secret1!";

    private static string Compare(Action<Preset> before, Action<Preset> after)
    {
        var (left, right) = (new Preset(), new Preset());
        before(left);
        after(right);
        return string.Join('\n', PresetComparison.Compare(left, right));
    }

    private static string Set(Action<Preset> after) => Compare(_ => { }, after);

    [Fact]
    public void Values_AreThoseOfThePages()
    {
        Assert.Equal("Choix du nom : Aléatoire → Modèle", Set(p => p.Unattend.ComputerNameMode = ComputerNameMode.Pattern));
        Assert.Equal("Masqué : licence : Oui → Non", Set(p => p.Unattend.HideEulaPage = false));
        Assert.Equal("Découper en .swm : Non → Oui\nTaille d'un fichier : 3800 Mo → 2000 Mo", Set(p => (p.Output.SplitImage, p.Output.SplitSizeMb) = (true, 2000)));
        Assert.Equal("+ État du pare-feu : Arrêté", Set(p => p.Linux.Security.Firewall.Enabled = false));
        Assert.Equal("+ Capture : édition : 3", Set(p => p.Deployment.Fog.Capture.EditionIndex = 3));
        Assert.Equal("Disque : Par numéro → Le plus petit", Set(p => p.Unattend.TargetDisk.Choice = TargetDiskChoice.Smallest));
        Assert.Equal("Disque : Choisi par FOG → Le plus petit", Set(p => p.Deployment.Fog.Publish.TargetDisk.Choice = TargetDiskChoice.Smallest));
        Assert.Equal("Images des retraits : Installation → Installation, WinRE", Compare(p => p.Drivers.RemoveDriverTargets = ImageTargets.Install, p => p.Drivers.RemoveDriverTargets = ImageTargets.Install | ImageTargets.WinRE));
    }

    [Fact]
    public void Numbers_AndWords_ReadLikeTheChoicesOfThePages()
    {
        Assert.Equal("+ Image : système : Windows 11\n+ Image : type : Un disque, redimensionnable", Set(p => (p.Deployment.Fog.OsId, p.Deployment.Fog.ImageTypeId) = (10, 1)));
        Assert.Equal("+ Paquets du réseau : Aucun", Set(p => p.Linux.Install.Offline = true));
        Assert.Equal("+ Écran gardé : Réseau", Set(p => p.Linux.Install.Questions.Add("network")));
        Assert.Equal("Disque : Le plus grand disque → Le plus petit disque", Set(p => p.Linux.Install.Disk = "smallest"));
        Assert.Equal("Fuseau horaire : Romance Standard Time → vide", Set(p => p.Unattend.TimeZone = string.Empty));
        Assert.Equal("Taille d'un fichier : 3800 Mo → 2000 Mo", Set(p => p.Output.SplitSizeMb = 2000));
    }

    [Fact]
    public void Elements_ShowTheirKeyThenWhatDiffers()
    {
        Assert.Equal(@"+ Commande de Windows PE : cmd /c mkdir C:\Atelier", Set(p => p.Unattend.WinPECommands.Add(new() { Order = 4, CommandLine = @"cmd /c mkdir C:\Atelier" })));
        Assert.Equal("+ Fragment XML : Setup, passe windowsPE", Set(p => p.Unattend.Fragments.Add(new() { Name = "Setup", Pass = UnattendPass.WindowsPE })));
        Assert.Equal("Fragment XML Setup, passe windowsPE : XML : ligne 2 : <B>1</B> → ligne 2 : <B>2</B>", Compare(
            p => p.Unattend.Fragments.Add(new() { Name = "Setup", Pass = UnattendPass.WindowsPE, Xml = "<A>\n<B>1</B>\n</A>" }),
            p => p.Unattend.Fragments.Add(new() { Name = "Setup", Pass = UnattendPass.WindowsPE, Xml = "<A>\n<B>2</B>\n</A>" })));
        Assert.Equal("+ Compte : Atelier, nom complet : Poste d'atelier, administrateur : non", Set(p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier", DisplayName = "Poste d'atelier", IsAdministrator = false })));
        Assert.Equal("+ Application retirée : Microsoft.BingNews", Set(p => p.Components.RemoveAppx.Add("Microsoft.BingNews")));
        Assert.Equal("- Application retirée : Microsoft.BingNews", Compare(p => p.Components.RemoveAppx.Add("Microsoft.BingNews"), _ => { }));
        Assert.Equal("Compte Atelier : administrateur : Oui → Non", Compare(p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier" }), p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier", IsAdministrator = false })));
    }

    [Fact]
    public void Identifiers_AreShownByTheirTitle()
    {
        var tweak = Ntlike.Core.Registry.TweakCatalog.Default.Entries[0];
        Assert.Equal($"+ Réglage : {tweak.Name}", Set(p => p.Registry.Tweaks.Add(tweak.Id)));
        Assert.Equal("+ Réglage : inconnu", Set(p => p.Registry.Tweaks.Add("inconnu")));
        Assert.Equal("+ Langue ajoutée : Allemand (Allemagne)\n+ Langue retirée : *", Set(p =>
        {
            p.Languages.Add.Add("de-DE");
            p.Languages.Remove.Add("*");
        }));
        var bundle = Ntlike.Core.Components.Bundles.BundleCatalog.Default.Entries[0];
        Assert.Equal($"+ Ensemble : {bundle.Name}", Set(p => p.Components.RemoveBundles.Add(bundle.Id)));
        var setting = Ntlike.Core.Linux.Settings.LinuxSettingCatalog.Default.Settings.First(s => s.Input?.Choices.Count > 0);
        var choice = setting.Input!.Choices[0];
        Assert.Equal($"+ Réglage : {setting.Name} : {choice.Label}", Set(p => p.Linux.Settings.Apply.Add($"{setting.Id}={choice.Value}")));
    }

    [Fact]
    public void LongText_ShowsItsFirstDifferentLine()
    {
        static Action<Preset> Script(string text) => p => p.PostSetup.Scripts.Add(new() { Name = "Profil", Content = text });
        Assert.Equal("Script Profil : texte : ligne 2 : b → ligne 2 : c", Compare(Script("a\nb\nd"), Script("a\nc\nd")));
        Assert.Contains("Profil, texte : 3 lignes", Set(Script("a\nb\nd")), StringComparison.Ordinal);
    }

    [Fact]
    public void LongList_ShowsItsLength()
    {
        Assert.EndsWith("dépend de : a, b", Set(p => p.Additions.Services.Add(new() { Name = "S", DependsOn = ["a", "b"] })), StringComparison.Ordinal);
        Assert.EndsWith("dépend de : 4 éléments", Set(p => p.Additions.Services.Add(new() { Name = "S", DependsOn = ["a", "b", "c", "d"] })), StringComparison.Ordinal);
    }

    [Fact]
    public void Secrets_StayHidden()
    {
        var text = Compare(
            p => p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = "1", Sensitive = true }),
            p =>
            {
                p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = Secret, Sensitive = true });
                p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "B", Data = Secret, Sensitive = true });
                p.PostSetup.Scripts.Add(new() { Name = "S", Content = $"a\nnet user x {Secret}", ContainsSecret = true, SecretArguments = SecretValue.FromPlain(Secret) });
                p.Unattend.AdministratorPassword = SecretValue.FromPlain(Secret);
                p.Unattend.LocalAccounts.Add(new() { Name = "Atelier", Password = SecretValue.FromPlain(Secret) });
                p.Unattend.Fragments.Add(new() { Name = "X", Xml = $"<Password>\n<Value>{Secret}</Value></Password>" });
                p.Domain.Password = SecretValue.FromEnvironment("MOT_DE_PASSE");
            });
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.Contains(@"Opération HKLM\SOFTWARE\Exemple, A : donnée : ••• → •••", text, StringComparison.Ordinal);
        Assert.Contains("+ Mot de passe : Variable MOT_DE_PASSE", text, StringComparison.Ordinal);
    }

    /// <summary>La forme lue par les scripts (<c>--json</c>) masque aussi ce que le preset déclare secret.</summary>
    [Fact]
    public void RawValues_HideWhatThePresetDeclaresSecret()
    {
        var after = new Preset { Registry = { Operations = [new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = Secret, Sensitive = true }] } };
        var before = new Preset { Registry = { Operations = [new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = "1", Sensitive = true }] } };
        Assert.DoesNotContain(PresetComparison.Compare(new Preset(), after).Concat(PresetComparison.Compare(before, after)), d => $"{d.Before} {d.After}".Contains(Secret, StringComparison.Ordinal));
    }

    [Fact]
    public void AnonymousCopy_SaysWhereASecretCameFrom()
    {
        var copy = PresetAnonymizer.Anonymize(new Preset
        {
            Domain = { Password = SecretValue.FromEnvironment("MOT_DE_PASSE") },
            Unattend = { AdministratorPassword = SecretValue.FromPlain(Secret), TimeZone = "UTC", LocalAccounts = [new() { Name = "Lea", Password = SecretValue.PromptAtBuild("Mot de passe de Léa") }] },
        });
        Assert.Equal(
            ["Administrateur : mot de passe : ••• → Demandé à la construction", "Compte Lea : mot de passe : Mot de passe de Léa → Demandé à la construction", "Mot de passe : Variable MOT_DE_PASSE → Demandé à la construction"],
            copy.Changes.Where(c => c.AfterText == "Demandé à la construction").Select(c => c.ToString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Conflict_ShowsTheElementOnceAndWhatDiffers()
    {
        static Preset With(string description) => new() { Unattend = { LocalAccounts = [new() { Name = "Atelier", DisplayName = "Poste", Description = description }] } };
        var conflict = Assert.Single(PresetMerger.Merge(With("un"), With("deux")).Conflicts);
        Assert.Equal(("Compte", "Atelier, description : un", "Atelier, description : deux"), (conflict.Name, conflict.CurrentText, conflict.OtherText));
    }

    /// <summary>Une valeur absente retire la clé : ce n'est pas une valeur oubliée.</summary>
    [Fact]
    public void ConfigurationValue_SaysWhenItsKeyIsRemoved()
    {
        static Action<Preset> Dns(string? value) => p => p.Linux.Settings.Values.Add(new() { File = "/etc/ssh/sshd_config", Key = "UseDNS", Value = value });
        Assert.Equal("Valeur /etc/ssh/sshd_config, UseDNS : valeur : no → yes", Compare(Dns("no"), Dns("yes")));
        Assert.Equal("+ Valeur : /etc/ssh/sshd_config, UseDNS, valeur : yes", Set(Dns("yes")));
        Assert.Equal("+ Valeur : /etc/ssh/sshd_config, UseDNS, retirée", Set(Dns(null)));
        Assert.Equal("Valeur /etc/ssh/sshd_config, UseDNS : valeur : no → retirée", Compare(Dns("no"), Dns(null)));
        Assert.Equal("Valeur /etc/ssh/sshd_config, UseDNS : valeur : retirée → no", Compare(Dns(null), Dns("no")));

        var conflict = Assert.Single(PresetMerger.Merge(New(Dns(null)), New(Dns("no"))).Conflicts);
        Assert.Equal("Valeur : /etc/ssh/sshd_config, UseDNS, retirée / /etc/ssh/sshd_config, UseDNS, valeur : no", conflict.ToString());
    }

    [Fact]
    public void LinuxSecrets_StayHiddenLikeThoseOfWindows()
    {
        static Action<Preset> With(string secret) => p =>
        {
            p.Additions.EnvironmentVariables.Add(new() { Name = "API_TOKEN", Value = secret });
            p.Linux.Settings.Environment.Add(new() { Name = "API_TOKEN", Value = secret });
            p.Linux.Settings.Values.Add(new() { File = "/etc/app.conf", Key = "password", Value = secret });
            p.Linux.Desktop.Dconf.Add(new() { Key = "/system/proxy/http/authentication-password", Value = $"'{secret}'" });
        };
        var text = Everything(new Preset(), New(With(Secret))) + Everything(New(With("Autre2?")), New(With(Secret)));
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Autre2?", text, StringComparison.Ordinal);
        Assert.Contains("+ Variable : API_TOKEN, valeur : •••", text, StringComparison.Ordinal);
        Assert.Contains("Valeur /etc/app.conf, password : valeur : ••• → •••", text, StringComparison.Ordinal);
    }

    /// <summary>« oui », « non » et un nombre du Registre ne sont pas des mots de passe, quel que soit le nom qui les porte.</summary>
    [Fact]
    public void PlainWords_AreShownUnderASensitiveName()
    {
        static Action<Preset> With(string number, string word) => p =>
        {
            p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "DisablePasswordReveal", Type = RegistryValueType.DWord, Data = number });
            p.Linux.Settings.Values.Add(new() { File = "/etc/ssh/sshd_config", Key = "PasswordAuthentication", Value = word });
        };
        Assert.Equal("""
            Opération HKLM\SOFTWARE\A, DisablePasswordReveal : donnée : 1 → 0
            Valeur /etc/ssh/sshd_config, PasswordAuthentication : valeur : yes → no
            """.ReplaceLineEndings("\n"), Compare(With("1", "yes"), With("0", "no")));
        Assert.Contains("donnée : ••• → •••", Compare(
            p => p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "Code", Type = RegistryValueType.DWord, Data = "1", Sensitive = true }),
            p => p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "Code", Type = RegistryValueType.DWord, Data = "1234", Sensitive = true })), StringComparison.Ordinal);
    }

    /// <summary>Un seul des deux presets marque la valeur sensible : les deux côtés du conflit la cachent.</summary>
    [Fact]
    public void Secret_MarkedOnOneSideOnly_IsHiddenOnBoth()
    {
        static Preset With(string data, bool sensitive) => New(p => p.Registry.Operations.Add(new() { Key = @"HKLM\SOFTWARE\A", Name = "Code", Data = data, Sensitive = sensitive }));
        Assert.DoesNotContain(Secret, Everything(With(Secret, false), With("autre", true)) + Everything(With("autre", true), With(Secret, false)), StringComparison.Ordinal);
    }

    [Fact]
    public void PasswordsInsideTexts_AreMasked()
    {
        static Action<Preset> With(string secret) => p =>
        {
            p.PostSetup.Software.Add(new() { Name = "Agent", Source = "agent.exe", Arguments = $"/S /PASSWORD={secret}" });
            p.Unattend.FirstLogonCommands.Add(new() { CommandLine = $"agent.exe /password:{secret}" });
            p.Deployment.Fog.Publish.GroupKernelArguments = $"password={secret}";
            p.PostSetup.Scripts.Add(new() { Name = "join", Content = $"echo 1\ncurl --token {secret}" });
            p.PostSetup.Scripts.Add(new() { Name = "compte", Content = $"net user lea {secret} /add" });
            p.Additions.Proxy.Server = $"http://user:{secret}@proxy:3128";
            p.Linux.Network.Proxy.Url = $"user:{secret}@proxy:3128";
        };
        var text = Everything(new Preset(), New(With(Secret))) + Everything(New(With("Autre2?")), New(With(Secret))) + Everything(New(With(Secret)), new Preset());
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        Assert.DoesNotContain("Autre2?", text, StringComparison.Ordinal);
        Assert.Contains("+ Proxy : adresse : http://•••@proxy:3128", text, StringComparison.Ordinal);
        foreach (var plain in new[] { "http://serveur/dossier?mail=a@b.fr", @"C:\Users\a@b.fr\x.ps1", "root@serveur:/srv", "ssh-ed25519 AAAA lea@poste" })
        {
            Assert.Equal(plain, PresetComparison.Masked(plain));
        }

        Assert.Contains("Script join : texte : ligne 2 : curl --token ******** → ligne 2 : curl --token ********", text, StringComparison.Ordinal);
    }

    /// <summary>Le premier champ usuel rempli d'un réseau sans nom est sa clé Wi-Fi.</summary>
    [Fact]
    public void WifiKey_NeverNamesItsNetwork()
    {
        var difference = Assert.Single(PresetComparison.Compare(new Preset(), New(p => p.Linux.Network.Wifi.Add(new() { Key = SecretValue.FromPlain(Secret) }))));
        Assert.Equal("(sans nom)", difference.Item);
        Assert.DoesNotContain(Secret, $"{difference} {difference.Before} {difference.After}", StringComparison.Ordinal);
    }

    [Fact]
    public void Durations_AndSizes_SayWhatZeroMeans()
    {
        Assert.Equal("+ Écran, sur secteur : Jamais\n+ Écran, sur batterie : 15 min\n+ Veille, sur secteur : 2 h", Set(p => (p.Additions.Power.DisplayTimeoutAc, p.Additions.Power.DisplayTimeoutDc, p.Additions.Power.SleepTimeoutAc) = (0, 15, 120)));
        static Action<Preset> Delay(int minutes) => p => p.PostSetup.Software.Add(new() { Name = "Agent", TimeoutMinutes = minutes });
        Assert.Equal("Logiciel Agent : délai : 30 min → Illimité", Compare(Delay(30), Delay(0)));
        Assert.EndsWith(" : 2000 Mo → Jamais", Compare(p => p.Linux.Output.Content.SplitMegabytes = 2000, _ => { }), StringComparison.Ordinal);
        Assert.Equal("WDS : montrer un menu : 10 s → Sans fin", Set(p => p.Deployment.Pxe.Wds.MenuSeconds = 0));
        Assert.Equal("+ Linux : montrer les entrées : Sans fin", Set(p => p.Deployment.Pxe.Linux.MenuSeconds = 0));
        Assert.Equal("+ Partition /boot : Aucune\n+ Espace d'échange : Aucun", Set(p => (p.Linux.Install.SwapMegabytes, p.Linux.Install.BootMegabytes) = (0, 0)));
    }

    /// <summary>Une commande porte le nom de la page, sa description ou sa ligne, et non son rang dans le fichier.</summary>
    [Fact]
    public void InstallationCommands_AreNamedByWhatTheyDo()
    {
        Assert.Equal("+ Commande de Windows PE : second\n+ Commande de Windows PE : Premier, commande : cmd /c a", Set(p => p.Unattend.WinPECommands.AddRange([new() { Order = 2, CommandLine = "second" }, new() { Order = 1, CommandLine = "cmd /c a", Description = "Premier" }])));
        Assert.Equal("- Commande de la première session : a\nCommande de la première session b : ordre : 2 → 1", Compare(
            p => p.Unattend.FirstLogonCommands.AddRange([new() { Order = 1, CommandLine = "a" }, new() { Order = 2, CommandLine = "b" }]),
            p => p.Unattend.FirstLogonCommands.Add(new() { Order = 1, CommandLine = "b" })));
    }

    /// <summary>L'élément retiré avant lui décale celui dont un champ est vidé.</summary>
    [Fact]
    public void ClearedField_NamesItsOwnElement()
    {
        Assert.Equal(
            "- Compte : Alice\n- Compte Bob : nom complet : Bob B\n- Compte Bob : mot de passe : Variable PW_BOB",
            Compare(
                p => p.Unattend.LocalAccounts.AddRange([new() { Name = "Alice" }, new() { Name = "Bob", DisplayName = "Bob B", Password = SecretValue.FromEnvironment("PW_BOB") }]),
                p => p.Unattend.LocalAccounts.Add(new() { Name = "Bob" })));
        static NetworkAdapterAddition Card(string match, params string[] addresses) => new() { Match = match, Addresses = [.. addresses] };
        Assert.Contains("- Carte Wi-Fi : adresse fixe : 192.168.1.9/24", Compare(
            p => p.Additions.NetworkAdapters.AddRange([Card("Ethernet", "10.0.0.1/24"), Card("Wi-Fi", "192.168.1.9/24")]),
            p => p.Additions.NetworkAdapters.AddRange([Card("Wi-Fi"), Card("Ethernet", "10.0.0.1/24")])), StringComparison.Ordinal);
    }

    /// <summary>Deux valeurs à choisir ne sont jamais écrites pareil, sauf un secret.</summary>
    [Fact]
    public void TwoSidesOfAConflict_AreNeverWrittenAlike()
    {
        static Preset Script(string text) => New(p => p.PostSetup.Scripts.Add(new() { Name = "Setup", Content = text }));
        Assert.Equal(("Setup, texte : ligne 2 : echo b", "Setup, texte : ligne 2 : format D: /y"), Sides(Script("echo a\necho b\necho c"), Script("echo a\nformat D: /y\necho c")));

        static Preset Card(string last) => New(p => p.Additions.NetworkAdapters.Add(new() { Match = "Ethernet", Addresses = ["10.0.0.1/24", "10.0.0.2/24", "10.0.0.3/24", last] }));
        Assert.Equal(("Ethernet, adresses fixes : 4 éléments, dont 10.0.0.4/24", "Ethernet, adresses fixes : 4 éléments, dont 10.0.0.9/24"), Sides(Card("10.0.0.4/24"), Card("10.0.0.9/24")));

        static Preset Long(string end) => New(p => p.PostSetup.Software.Add(new() { Name = "VLC", Arguments = "/S " + new string('x', 400) + end }));
        var (left, right) = Sides(Long(" /A"), Long(" /B"));
        Assert.StartsWith("VLC, arguments : /S xxx", left, StringComparison.Ordinal);
        Assert.EndsWith("x /A", left, StringComparison.Ordinal);
        Assert.EndsWith("x /B", right, StringComparison.Ordinal);
        Assert.InRange(left!.Length, 1, 300);

        static Preset Partitions(int megabytes) => New(p => p.Linux.Install.Profiles.Add(new() { Name = "Atelier", Partitions = [new() { Mount = "/boot" }, new() { Mount = "/", Megabytes = megabytes }] }));
        (left, right) = Sides(Partitions(1000), Partitions(2000));
        Assert.Equal(("Atelier, partitions : /, taille : 1000 Mo", "Atelier, partitions : /, taille : 2000 Mo"), (left, right));

        static Preset Detection(SoftwareDetection? rule) => New(p => p.PostSetup.Software.Add(new() { Name = "VLC", Arguments = rule is null ? "/S" : "/Q", Detection = rule }));
        (left, right) = Sides(Detection(null), Detection(new() { Kind = DetectionKind.Msi, ProductCode = "{1}" }));
        Assert.NotEqual(left, right);

        static (string?, string?) Sides(Preset current, Preset other)
        {
            var conflict = Assert.Single(PresetMerger.Merge(current, other).Conflicts);
            var item = Assert.Single(PresetMergeSelection.Items(current, other, conflict.Part.Id, PresetMergeMode.Complete), i => i.IsConflict);
            Assert.Equal((conflict.CurrentText, conflict.OtherText), (item.CurrentText, item.OtherText));
            return (conflict.CurrentText, conflict.OtherText);
        }
    }

    /// <summary>Un seul réglage changé, à toute profondeur d'une liste, laisse deux textes différents ; un secret reste caché.</summary>
    [Fact]
    public void AnySettingChangedAlone_ShowsADifference()
    {
        var full = PresetTree.ToJson(PresetFiller.Full(0, p => $"texte de {p}"));
        var same = new List<string>();
        foreach (var path in PresetFiller.Paths)
        {
            var changed = PresetFiller.Changed(full, path, 1, p => $"texte changé de {p}");
            var bracket = path.IndexOf('[', StringComparison.Ordinal);
            var setting = bracket < 0 ? path : path[..bracket];
            var property = PropertyOf(setting);
            var shown = bracket < 0 ? path : path[..bracket] + "[0]";
            var (before, after) = (PresetContract.FindNode(full, shown), PresetContract.FindNode(changed, shown));
            if (PresetTree.Same(before, after))
            {
                continue;
            }

            var (left, right) = PresetNamesText.Pair(shown, property, before, after);
            if (left == right && left?.Contains("•••", StringComparison.Ordinal) != true)
            {
                same.Add($"{path} : {left}");
            }
        }

        Assert.True(same.Count == 0, string.Join('\n', same));

        static JsonPropertyInfo PropertyOf(string path)
        {
            var (type, property) = (PresetContract.PresetTypeInfo, (JsonPropertyInfo?)null);
            foreach (var name in path.Split('.'))
            {
                property = PresetContract.FindProperty(type, name)!;
                type = PresetContract.TypeInfo(property.PropertyType);
            }

            return property!;
        }
    }

    /// <summary>La même valeur du fichier a un texte par annuaire sur la page.</summary>
    [Fact]
    public void JoinWithAFile_IsSaidWithTheWordsOfItsDirectory()
    {
        static string Join(LinuxDirectory directory) => Compare(p => p.Linux.Domain.Directory = directory, p => (p.Linux.Domain.Directory, p.Linux.Domain.Method) = (directory, LinuxDomainMethod.Keytab));
        Assert.Equal("Jonction : Avec un compte du domaine → Hors ligne, avec un fichier", Join(LinuxDirectory.ActiveDirectory));
        Assert.Equal("Jonction : Avec un compte du domaine → Avec les clés de l'ordinateur", Join(LinuxDirectory.FreeIpa));
    }

    [Fact]
    public void OtherSystem_IsToldWithTheTitlesOfTheParts()
    {
        var issue = Assert.Single(PresetMerger.Check(New(p => (p.System, p.Linux.Identity.HostName) = (PresetSystem.Linux, "poste")), New(p =>
        {
            p.Components.RemoveAppx.Add("A");
            p.Unattend.TimeZone = "UTC";
            p.Deployment.Wds.Enabled = true;
        })));
        Assert.Equal("Parties : Composants, fichiers et tâches retirés ; Fichier de réponses ; WDS. Repris dans un preset vide, ils en feraient un preset Windows.", issue.Detail);
    }

    private static Preset New(Action<Preset> fill)
    {
        var preset = new Preset();
        fill(preset);
        return preset;
    }

    /// <summary>Tout ce que les fenêtres, les commandes et leur sortie JSON écrivent de deux presets.</summary>
    private static string Everything(Preset current, Preset other)
    {
        var merged = PresetMerger.Merge(current, other);
        var items = PresetParts.All.SelectMany(p => PresetMergeSelection.Items(current, other, p.Id, PresetMergeMode.Complete).Concat(PresetMergeSelection.Items(current, other, p.Id, PresetMergeMode.Replace)));
        return string.Join('\n', PresetComparison.Compare(current, other).Concat(merged.Changes).Select(d => $"{d} {d.Item} {d.Before} {d.After}")
            .Concat(merged.Conflicts.Select(c => $"{c} {c.Item} {c.Current} {c.Other}"))
            .Concat(items.Select(i => $"{i.Name} {i.Item} {i.Current} {i.Other} {i.CurrentText} {i.OtherText}"))) + '\n';
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void EverySettingOfAFullPreset_IsNamedWithoutAnyJsonWord(int variant)
    {
        var differences = PresetComparison.Compare(new Preset(), PresetFiller.Full(variant, p => "texte"), includeHeader: true);
        Assert.True(differences.Count > 600, $"{differences.Count}");
        Assert.All(differences, d =>
        {
            Assert.DoesNotContain(" = ", $"{d.Name}{d.BeforeText}{d.AfterText}", StringComparison.Ordinal);
            Assert.DoesNotContain(d.Path, d.Name, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"\[\d|\b(?!iPXE|autounattend|initramfs|proxyDHCP)[a-z]+[A-Z]", d.Name);
            Assert.DoesNotMatch(@"^(oui|non|true|false)$", d.AfterText ?? string.Empty);
            Assert.DoesNotContain('\n', d.AfterText ?? string.Empty);
        });
    }

    [Fact]
    public void ChangeText_SaysWhatChangedInAFewWords()
    {
        static string Of(Action<Preset> before, Action<Preset> after)
        {
            var (left, right) = (new Preset(), new Preset());
            before(left);
            after(right);
            return PresetChangeText.Of(PresetComparison.Compare(left, right));
        }

        static void Nothing(Preset preset)
        {
        }

        static void Twelve(Preset p) => p.Components.RemoveAppx.AddRange(Enumerable.Range(1, 12).Select(i => $"App{i}"));
        Assert.Equal(string.Empty, Of(Nothing, Nothing));
        Assert.Equal("Fuseau horaire", Of(Nothing, p => p.Unattend.TimeZone = "UTC"));
        Assert.Equal("Retrait : Microsoft.BingNews", Of(Nothing, p => p.Components.RemoveAppx.Add("Microsoft.BingNews")));
        Assert.Equal("Retrait annulé : Microsoft.BingNews", Of(p => p.Components.RemoveAppx.Add("Microsoft.BingNews"), Nothing));
        Assert.Equal("12 retraits", Of(Nothing, Twelve));
        Assert.Equal("12 retraits annulés", Of(Twelve, Nothing));
        Assert.StartsWith("Ensemble : ", Of(Nothing, p => p.Components.RemoveBundles.Add("edge")), StringComparison.Ordinal);
        Assert.Equal("Compte : Atelier", Of(Nothing, p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier" })));
        Assert.Equal("Suppression : Atelier", Of(p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier" }), Nothing));
        Assert.Equal("Compte Atelier : description", Of(p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier" }), p => p.Unattend.LocalAccounts.Add(new() { Name = "Atelier", Description = "x" })));
        Assert.Equal("2 comptes", Of(Nothing, p => p.Unattend.LocalAccounts.AddRange([new() { Name = "A" }, new() { Name = "B" }])));
        Assert.Equal("Fichier de réponses : 2 réglages", Of(Nothing, p => (p.Unattend.TimeZone, p.Unattend.HideEulaPage) = ("UTC", false)));
        Assert.Equal("Fichier de réponses : 2 réglages", Of(p => p.Unattend.LocalAccounts.Add(new() { Name = "A" }), p => (p.Unattend.TimeZone, p.Unattend.LocalAccounts) = ("UTC", [new() { Name = "A" }, new() { Name = "B" }])));

        static Action<Preset> Cards(params string[] addresses) => p => p.Additions.NetworkAdapters.Add(new() { Match = "Ethernet", Addresses = [.. addresses] });
        Assert.Equal("Carte Ethernet : adresse fixe : 10.0.0.1/24", Of(Cards(), Cards("10.0.0.1/24")));
        Assert.Equal("2 adresses fixes", Of(Cards(), Cards("10.0.0.1/24", "10.0.0.2/24")));
        Assert.Equal("Suppression : 2 adresses fixes", Of(Cards("10.0.0.1/24", "10.0.0.2/24"), Cards()));
        static Action<Preset> Accounts(string? text, params string[] names) => p => p.Unattend.LocalAccounts.AddRange(names.Select(n => new LocalAccount { Name = n, DisplayName = text, Description = text }));
        Assert.Equal("Compte Alice : 2 changements", Of(Accounts("x", "Alice"), Accounts(null, "Alice")));
        Assert.Equal("Comptes : 4 changements", Of(Accounts("x", "Alice", "Bob"), Accounts(null, "Alice", "Bob")));
        Assert.Equal("2 réglages", Of(Nothing, p => (p.Unattend.TimeZone, p.Output.CreateIso) = ("UTC", !p.Output.CreateIso)));
        Assert.All(PresetComparison.Compare(new Preset(), PresetFiller.Full()), d => Assert.InRange(PresetChangeText.Of([d]).Length, 1, PresetChangeText.MaxLength));
    }
}
