using System.Collections.Concurrent;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Tests.Import;

public sealed class PresetMergerTests
{
    private static string Text(Preset preset) => PresetSerializer.Save(preset);

    [Fact]
    public void EveryProperty_IsComparedAndMerged()
    {
        var empty = new Preset();
        var problems = new ConcurrentBag<string>();
        Assert.True(PresetFiller.Paths.Count > 1000, $"{PresetFiller.Paths.Count} réglages");
        Parallel.ForEach(PresetFiller.Paths, path =>
        {
            var changed = PresetFiller.With(path);
            var root = path.Replace("[]", "[0]", StringComparison.Ordinal);
            var differences = PresetComparison.Compare(empty, changed);

            // Un élément de liste ou un objet facultatif apparaît entier ; un réglage simple, sous son propre chemin.
            if (path is not ("createdAt" or "modifiedAt") && (differences.Count == 0 || differences.Any(d => !root.StartsWith(d.Path.Split('[')[0], StringComparison.Ordinal))))
            {
                problems.Add($"{path} : {differences.Count} différence(s) {string.Join(" | ", differences)}");
            }

            if (PresetParts.IsHeader(path))
            {
                return;
            }

            foreach (var mode in Enum.GetValues<PresetMergeMode>())
            {
                var merged = PresetMerger.Merge(empty, changed, new PresetMergeOptions { Mode = _ => mode });
                if (Text(merged.Preset) != Text(changed) || merged.Conflicts.Count > 0 || merged.Changes.Count == 0)
                {
                    problems.Add($"{path} : perdu ({mode})");
                }
            }

            // Repris par sa partie seule, puis retiré en remplaçant par un preset vide.
            var part = PresetParts.Of(path).Id;
            if (Text(PresetMerger.Merge(empty, changed, new PresetMergeOptions { Parts = [part] }).Preset) != Text(changed))
            {
                problems.Add($"{path} : absent de la partie {part}");
            }

            if (Text(PresetMerger.Merge(changed, empty, new PresetMergeOptions { Parts = [part], Mode = _ => PresetMergeMode.Replace }).Preset) != Text(empty))
            {
                problems.Add($"{path} : reste après remplacement de {part}");
            }
        });

        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Take(40)));
    }

    [Fact]
    public void EveryDisagreement_IsAConflictAndCanBeSettledEitherWay()
    {
        var problems = new ConcurrentBag<string>();
        Parallel.ForEach(PresetFiller.Paths.Where(p => !PresetParts.IsHeader(p)), path =>
        {
            var (left, right) = (PresetFiller.With(path, 0), PresetFiller.With(path, 1));
            if (Text(left) == Text(right))
            {
                return; // oui ou non : pas de troisième valeur.
            }

            var kept = PresetMerger.Merge(left, right);
            if (kept.Conflicts.Count == 0)
            {
                // Les listes s'additionnent.
                if (!Text(kept.Preset).Contains("[", StringComparison.Ordinal) || PresetComparison.Compare(left, kept.Preset).Any(d => d.Kind != PresetDifferenceKind.Added))
                {
                    problems.Add($"{path} : écrasé sans conflit");
                }

                return;
            }

            if (Text(kept.Preset) != Text(left) || kept.Changes.Count > 0)
            {
                problems.Add($"{path} : changé sans accord");
            }

            var taken = PresetMerger.Merge(left, right, new PresetMergeOptions { TakeOther = _ => true });
            if (Text(taken.Preset) != Text(right))
            {
                problems.Add($"{path} : choix non suivi");
            }
        });

        Assert.True(problems.IsEmpty, string.Join(Environment.NewLine, problems.Take(40)));
    }

    [Fact]
    public void FullPreset_MergedWithItself_StaysTheSame()
    {
        var full = PresetFiller.Full();
        var merged = PresetMerger.Merge(full, full);
        Assert.Equal(Text(full), Text(merged.Preset));
        Assert.Empty(merged.Changes);
        Assert.Empty(merged.Conflicts);
        Assert.Equal(PresetParts.All.Count, PresetParts.Filled(full).Count);
        Assert.Empty(PresetParts.Filled(new Preset()));
    }

    [Fact]
    public void Lists_AreCompletedWithoutDuplicatesAndKeepTheirOrder()
    {
        var current = new Preset
        {
            Components = { RemoveAppx = ["Microsoft.BingNews", "Clipchamp.Clipchamp"] },
            Services = { Changes = [new() { Name = "DiagTrack" }, new() { Name = "Spooler", StartMode = ServiceStartMode.Manual }] },
            Unattend = { FirstLogonCommands = [new() { Order = 1, CommandLine = "a" }, new() { Order = 2, CommandLine = "b" }] },
        };
        var other = new Preset
        {
            Components = { RemoveAppx = ["microsoft.bingnews", "Microsoft.Todos"] },
            Services = { Changes = [new() { Name = "spooler" }, new() { Name = "Fax" }] },
            Unattend = { FirstLogonCommands = [new() { Order = 1, CommandLine = "c" }, new() { Order = 1, CommandLine = "a" }] },
        };

        var result = PresetMerger.Merge(current, other);
        Assert.Equal(["Microsoft.BingNews", "Clipchamp.Clipchamp", "Microsoft.Todos"], result.Preset.Components.RemoveAppx);
        Assert.Equal(["DiagTrack", "Spooler", "Fax"], result.Preset.Services.Changes.Select(c => c.Name));
        Assert.Equal([("a", 1), ("b", 2), ("c", 3)], result.Preset.Unattend.FirstLogonCommands.Select(c => (c.CommandLine, c.Order)));
        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(("services.changes[1]", "Spooler"), (conflict.Path, conflict.Item));
    }

    /// <summary>« Désactivé » est un choix comme un autre, même si c'est le mode de départ d'un service.</summary>
    [Fact]
    public void ChoiceEqualToADefault_IsAConflict()
    {
        static Preset Service(ServiceStartMode mode) => new() { Services = { Changes = [new() { Name = "Spooler", StartMode = mode }] } };
        static Preset Software(bool enabled) => new() { PostSetup = { Software = [new() { Name = "Outil", PackageId = "Exemple.Outil", Enabled = enabled }] } };
        foreach (var (left, right) in new[] { (ServiceStartMode.Manual, ServiceStartMode.Disabled), (ServiceStartMode.Disabled, ServiceStartMode.Manual) })
        {
            var kept = PresetMerger.Merge(Service(left), Service(right));
            Assert.Equal(left, Assert.Single(kept.Preset.Services.Changes).StartMode);
            var conflict = Assert.Single(kept.Conflicts);
            Assert.Contains("startMode", conflict.Current, StringComparison.Ordinal);
            Assert.Contains("startMode", conflict.Other, StringComparison.Ordinal);
            Assert.Contains("démarrage : ", conflict.CurrentText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("démarrage : ", conflict.OtherText, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(right, Assert.Single(PresetMerger.Merge(Service(left), Service(right), new PresetMergeOptions { TakeOther = _ => true }).Preset.Services.Changes).StartMode);
        }

        var software = PresetMerger.Merge(Software(false), Software(true));
        Assert.False(Assert.Single(software.Preset.PostSetup.Software).Enabled);
        Assert.Contains("enabled = oui", Assert.Single(software.Conflicts).Other, StringComparison.Ordinal);
        Assert.Contains("startMode = disabled", Assert.Single(PresetComparison.Compare(new Preset(), Service(ServiceStartMode.Disabled))).After, StringComparison.Ordinal);
        Assert.Matches("(?i)démarrage : \\w", Assert.Single(PresetComparison.Compare(new Preset(), Service(ServiceStartMode.Disabled))).AfterText!);

        // Un champ vide n'est pas un choix : l'élément le plus complet l'emporte.
        var complete = Software(true);
        complete.PostSetup.Software[0].Version = "1.2";
        var merged = PresetMerger.Merge(Software(true), complete);
        Assert.Empty(merged.Conflicts);
        Assert.Equal("1.2", Assert.Single(merged.Preset.PostSetup.Software).Version);
    }

    /// <summary>Un fichier .reg écrit les racines en entier, NTLike en abrégé : c'est la même valeur.</summary>
    [Fact]
    public void RegistryRoots_AreTheSameShortOrLong()
    {
        var current = new Preset { Registry = { Operations = [RegistryOperation.SetDword(@"HKLM\SOFTWARE\Exemple", "A", 1), RegistryOperation.SetDword(@"HKCU\Software\Exemple", "B", 1)] } };
        var other = new Preset { Registry = { Operations = [RegistryOperation.SetDword(@"HKEY_LOCAL_MACHINE\SOFTWARE\Exemple", "A", 2), RegistryOperation.SetDword(@"HKEY_CURRENT_USER\Software\Exemple", "B", 1)] } };
        var kept = PresetMerger.Merge(current, other);
        Assert.Equal(2, kept.Preset.Registry.Operations.Count);
        Assert.Equal(@"HKLM\SOFTWARE\Exemple, A", Assert.Single(kept.Conflicts).Item);
        Assert.Equal(["2", "1"], PresetMerger.Merge(current, other, new PresetMergeOptions { TakeOther = _ => true }).Preset.Registry.Operations.Select(o => o.Data));
        Assert.Equal(["registry.operations[0].data"], PresetComparison.Compare(current, other).Select(d => d.Path));
        other.Registry.Operations[0].Data = "1";
        Assert.Empty(PresetComparison.Compare(current, other));
    }

    /// <summary>Une valeur marquée ou nommée secrète, un script qui contient un secret : la différence se voit, pas le secret.</summary>
    [Fact]
    public void MarkedSecrets_AreNeverShown()
    {
        var current = Secrets("Mot2passe-un");
        var other = Secrets("Mot2passe-deux");
        var different = PresetComparison.Compare(current, other);
        Assert.Equal(
            ["registry.operations[0].data", "registry.operations[1].data", "additions.environmentVariables[0].value", "postSetup.scripts[0].content", "postSetup.scripts[0].arguments"],
            different.Select(d => d.Path));
        Assert.All(different, d => Assert.Equal((PresetComparison.Hidden, PresetComparison.Hidden), (d.Before, d.After)));
        var texts = different.Concat(PresetComparison.Compare(new Preset(), other)).SelectMany(d => new[] { d.Before, d.After, d.BeforeText, d.AfterText, d.Name })
            .Concat(PresetMerger.Merge(current, other).Conflicts.SelectMany(c => new[] { c.Current, c.Other, c.CurrentText, c.OtherText, c.Name }))
            .Concat(new[] { "registry", "additions", "postSetup" }.SelectMany(p => PresetMergeSelection.Items(current, other, p, PresetMergeMode.Replace)).SelectMany(i => new[] { i.Current, i.Other, i.CurrentText, i.OtherText, i.Name }))
            .ToList();
        Assert.True(texts.Count(t => t?.Contains(PresetComparison.Hidden, StringComparison.Ordinal) == true) > 30);
        Assert.All(different, d => Assert.Equal((PresetComparison.Hidden, PresetComparison.Hidden), (d.BeforeText, d.AfterText)));
        Assert.All(texts, t => Assert.DoesNotContain("Mot2passe", t ?? string.Empty, StringComparison.Ordinal));

        static Preset Secrets(string secret) => new()
        {
            Registry =
            {
                Operations =
                [
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "Licence", Type = RegistryValueType.String, Data = secret, Sensitive = true },
                    new() { Key = @"HKLM\SOFTWARE\A", Name = "DefaultPassword", Type = RegistryValueType.String, Data = secret },
                ],
            },
            Additions = { EnvironmentVariables = [new() { Name = "API_TOKEN", Value = secret }] },
            PostSetup = { Scripts = [new() { Name = "Agent", Content = "inscrire " + secret, Arguments = "-x " + secret, ContainsSecret = true }] },
        };
    }

    /// <summary>Une clé vidée puis remplie par l'import garde aussi les valeurs que le preset avait déjà.</summary>
    [Fact]
    public void KeyResetByAnImport_KeepsItsValues()
    {
        const string key = @"HKLM\SOFTWARE\Exemple";
        var current = new Preset { Registry = { Operations = [RegistryOperation.SetDword(key, "a", 1), RegistryOperation.SetDword(@"HKLM\SOFTWARE\Autre", "x", 1), RegistryOperation.SetDword(key + @"\Sous", "c", 1)] } };
        var import = PresetImporter.Read(System.Text.Encoding.UTF8.GetBytes(
            "Windows Registry Editor Version 5.00\r\n\r\n[-HKEY_LOCAL_MACHINE\\SOFTWARE\\Exemple]\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Exemple]\r\n\"a\"=dword:1\r\n\"b\"=dword:2\r\n\r\n[HKEY_LOCAL_MACHINE\\SOFTWARE\\Exemple\\Sous]\r\n\"c\"=dword:1\r\n"), "a.reg");
        string[] expected = ["x", "-", "a", "b", "c"];
        static IEnumerable<string> Names(Preset preset) => preset.Registry.Operations.Select(o => o.Kind == RegistryOperationKind.DeleteKey ? "-" : o.Name!);
        Assert.Equal(expected, Names(PresetMerger.Merge(current, import.Preset).Preset));

        // Dans la fenêtre, les valeurs déjà présentes ne sont pas proposées, mais elles suivent la clé.
        var items = PresetMergeSelection.Items(current, import.Preset, "registry", PresetMergeMode.Complete);
        Assert.Equal(2, items.Count);
        Assert.Equal(expected, Names(PresetMergeSelection.Merge(current, import.Preset, _ => PresetMergeMode.Complete, items).Preset));

        // Une seconde fois, plus rien ne change.
        var again = PresetMerger.Merge(PresetMerger.Merge(current, import.Preset).Preset, import.Preset);
        Assert.Empty(again.Changes);
    }

    [Fact]
    public void PasswordOfAnotherAccount_IsNeverMixedIn()
    {
        var current = new Preset { Domain = { Mode = DomainJoinMode.PostSetup, Domain = "un.exemple", Username = "jonction" } };
        var other = new Preset { Domain = { Mode = DomainJoinMode.PostSetup, Domain = "deux.exemple", Username = "autre", Password = SecretValue.FromPlain("Secret1!") } };
        var result = PresetMerger.Merge(current, other);
        Assert.Null(result.Preset.Domain.Password);
        Assert.Equal(["domain.domain", "domain.username", "domain.password"], result.Conflicts.Select(c => c.Path));
        Assert.DoesNotContain("Secret1!", string.Join('\n', result.Conflicts), StringComparison.Ordinal);

        // Sans désaccord sur le compte, le mot de passe complète.
        other.Domain.Domain = "un.exemple";
        other.Domain.Username = "jonction";
        Assert.Equal("Secret1!", PresetMerger.Merge(current, other).Preset.Domain.Password?.Data);
    }

    [Fact]
    public void Differences_AreReadable()
    {
        var before = new Preset { Registry = { Operations = [new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = "1" }], Tweaks = ["a", "b"] } };
        var after = new Preset
        {
            Registry = { Operations = [new() { Key = @"HKLM\SOFTWARE\Exemple", Name = "A", Data = "2" }], Tweaks = ["b", "a"] },
            Unattend = { ProductKey = "VK7JG-NPHTM-C97JM-9MPGT-3V66T", AdministratorPassword = SecretValue.FromPlain("Secret1!"), HideEulaPage = false, Fragments = [new() { Name = "X", Xml = "<Password><Value>Secret1!</Value></Password>" }] },
        };
        var text = PresetComparison.Compare(before, after).Select(d => d.ToString()).ToList();
        Assert.Contains("Réglages : ordre changé", text);
        Assert.Contains(@"Opération HKLM\SOFTWARE\Exemple, A : donnée : 1 → 2", text);
        Assert.Contains("Masqué : licence : Oui → Non", text);
        Assert.Contains("+ Clé de produit : •••", text);
        Assert.DoesNotContain(text, t => t.Contains("Secret1!", StringComparison.Ordinal) || t.Contains("VK7JG", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_AcceptsPartsGroupsAndSingleSettings()
    {
        var found = PresetParts.Resolve(["Unattend,registry.tweaks", "deployment", "deployment.fog", "nimporte", "name"], out var unknown);
        Assert.Equal(["unattend", "registry.tweaks", "deployment"], found);
        Assert.Equal(["nimporte", "name"], unknown);
    }

    [Fact]
    public void EveryPart_HasItsTitle() =>
        Assert.All(PresetParts.All, p => Assert.NotEqual(p.Id, p.Title));

    /// <summary>Une valeur de configuration sans texte retire sa clé : c'est un choix, pas un champ resté vide.</summary>
    [Fact]
    public void KeyRemovedOnOneSide_IsAConflict()
    {
        static Preset With(string? value) => new() { System = PresetSystem.Linux, Linux = { Settings = { Values = [new() { File = "/etc/app.conf", Key = "Couleur", Value = value }] } } };
        var kept = PresetMerger.Merge(With(null), With("bleu"));
        var conflict = Assert.Single(kept.Conflicts);
        Assert.Null(Assert.Single(kept.Preset.Linux.Settings.Values).Value);
        Assert.EndsWith("retirée", conflict.CurrentText, StringComparison.Ordinal);
        Assert.EndsWith("bleu", conflict.OtherText, StringComparison.Ordinal);
        Assert.Equal("bleu", Assert.Single(PresetMerger.Merge(With(null), With("bleu"), new PresetMergeOptions { TakeOther = _ => true }).Preset.Linux.Settings.Values).Value);
    }
}
