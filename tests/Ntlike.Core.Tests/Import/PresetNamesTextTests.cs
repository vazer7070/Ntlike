using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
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
        Assert.Equal(@"+ Commande 1 de Windows PE : cmd /c mkdir C:\Atelier", Set(p => p.Unattend.WinPECommands.Add(new() { Order = 4, CommandLine = @"cmd /c mkdir C:\Atelier" })));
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
        Assert.Equal("2 réglages", Of(Nothing, p => (p.Unattend.TimeZone, p.Output.CreateIso) = ("UTC", !p.Output.CreateIso)));
        Assert.All(PresetComparison.Compare(new Preset(), PresetFiller.Full()), d => Assert.InRange(PresetChangeText.Of([d]).Length, 1, PresetChangeText.MaxLength));
    }
}
