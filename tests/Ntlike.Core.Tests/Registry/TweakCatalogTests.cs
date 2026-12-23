using Ntlike.Core.Catalog;
using Ntlike.Core.Registry;
using Ntlike.Core.Serialization;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Registry;

public class TweakCatalogTests
{
    private static TweakCatalog Catalog => TweakCatalog.Default;

    [Fact]
    public void Default_catalog_loads_and_is_valid()
    {
        Assert.True(Catalog.Entries.Count >= TweakCatalog.CanonicalIds.Count);
        Assert.Empty(TweakCatalog.Validate(Catalog.Entries.ToList()));
        Assert.True(EmbeddedCatalog.Exists(TweakCatalog.FileName));
    }

    [Fact]
    public void All_canonical_ids_are_present()
    {
        var missing = TweakCatalog.CanonicalIds.Where(id => !Catalog.Contains(id)).ToList();
        Assert.True(missing.Count == 0, "Identifiants canoniques absents : " + string.Join(", ", missing));
        Assert.Equal(35, TweakCatalog.CanonicalIds.Count);
        Assert.Equal(TweakCatalog.CanonicalIds.Count, TweakCatalog.CanonicalIds.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Ids_are_unique_and_lower_case()
    {
        var ids = Catalog.Entries.Select(e => e.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ids, id => Assert.Equal(id.ToLowerInvariant(), id));
        Assert.All(ids, id => Assert.Matches("^[a-z0-9]+(-[a-z0-9]+)*(\\.[a-z0-9]+(-[a-z0-9]+)*)+$", id));
    }

    [Fact]
    public void Entries_have_french_texts_and_a_source()
    {
        Assert.All(Catalog.Entries, e =>
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Name), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Description), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Category), e.Id);
            Assert.False(string.IsNullOrWhiteSpace(e.Source), e.Id);
        });
    }

    [Fact]
    public void Every_operation_key_translates_to_the_offline_image()
    {
        foreach (var entry in Catalog.Entries)
        {
            foreach (var operation in entry.AllOperations())
            {
                var translation = OfflineRegistryTranslator.TranslateKey(operation.Key);
                Assert.True(translation.IsSupported, $"{entry.Id} : {operation.Key} — {translation.Issue?.Message}");
                Assert.Null(translation.Issue);
                Assert.Null(RegistryValueEncoder.Validate(operation));
                if (translation.Destination == RegistryKeyDestination.OfflineHive)
                {
                    Assert.StartsWith(@"HKLM\NTLIKE_", translation.OfflineKey!, StringComparison.Ordinal);
                }
            }

            var full = OfflineRegistryTranslator.Translate(entry.AllOperations().ToList());
            Assert.False(full.HasErrors, entry.Id + " : " + string.Join(" | ", full.Issues.Select(i => i.Message)));
        }
    }

    [Fact]
    public void Operations_never_delete_essential_keys_nor_use_explicit_control_sets()
    {
        foreach (var operation in Catalog.Entries.SelectMany(e => e.AllOperations()))
        {
            Assert.DoesNotContain("ControlSet00", operation.Key, StringComparison.OrdinalIgnoreCase);
            if (operation.Kind == RegistryOperationKind.DeleteKey)
            {
                Assert.False(OfflineRegistryTranslator.IsEssentialKey(OfflineRegistryTranslator.TranslateKey(operation.Key)), operation.Key);
            }
        }
    }

    [Fact]
    public void Conflicts_are_known_and_symmetric()
    {
        foreach (var entry in Catalog.Entries)
        {
            foreach (var conflict in entry.Conflicts)
            {
                var other = Catalog.Find(conflict);
                Assert.NotNull(other);
                Assert.Contains(entry.Id, other!.Conflicts, StringComparer.OrdinalIgnoreCase);
            }
        }

        Assert.Contains("shell.taskbar-search-icon", Catalog.Find("shell.hide-taskbar-search")!.Conflicts);
    }

    [Fact]
    public void Recommended_selection_is_safe()
    {
        var recommended = Catalog.Recommended.ToList();
        Assert.NotEmpty(recommended);
        Assert.All(recommended, e => Assert.Equal(RiskLevel.Safe, e.Risk));
        Assert.All(recommended, e => Assert.DoesNotContain(e.Conflicts, c => recommended.Any(r => r.Id == c)));
    }

    [Fact]
    public void Catalog_covers_the_usual_areas_without_repeating_itself()
    {
        Assert.True(Catalog.Entries.Count >= 200, $"{Catalog.Entries.Count} réglages");
        foreach (var category in new[] { "Explorateur", "Barre des tâches et menu Démarrer", "Sécurité", "Réseau", "Énergie et performances", "Ouverture de session", "Accès à distance", "Windows Server", "Microsoft Edge", "Microsoft Store" })
        {
            Assert.Contains(category, Catalog.Categories);
        }

        var contents = Catalog.Entries.ToDictionary(e => e.Id, e => e.Operations.Select(o => o.ToString().ToUpperInvariant()).ToHashSet());
        foreach (var (id, operations) in contents)
        {
            Assert.DoesNotContain(contents, other => other.Key != id && other.Value.IsSupersetOf(operations));
        }
    }

    [Fact]
    public void Tweaks_that_write_different_values_are_in_conflict()
    {
        var entries = Catalog.Entries.Where(e => e.Variants.Count == 0).ToList();
        foreach (var entry in entries)
        {
            foreach (var other in entries.Where(o => string.CompareOrdinal(entry.Id, o.Id) < 0 && !entry.Conflicts.Contains(o.Id)))
            {
                foreach (var operation in entry.Operations.Where(o => o.Kind == RegistryOperationKind.SetValue))
                {
                    var same = other.Operations.FirstOrDefault(o => o.Key.Equals(operation.Key, StringComparison.OrdinalIgnoreCase) && string.Equals(o.Name, operation.Name, StringComparison.OrdinalIgnoreCase));
                    Assert.True(same is null || same.Data == operation.Data, $"{entry.Id} / {other.Id} : {operation}");
                }
            }
        }
    }

    [Fact]
    public void Texts_are_short()
    {
        Assert.All(Catalog.Entries, e => Assert.True(e.Name.Length <= 80, e.Id));
        Assert.All(Catalog.Entries, e => Assert.DoesNotContain('\n', e.Description!));
    }

    [Fact]
    public void Every_tweak_can_be_reverted_unless_it_says_otherwise()
    {
        Assert.Equal(
            ["consumer.disable-oobe-app-auto-install", "security.disable-smart-app-control"],
            Catalog.Entries.Where(e => e.Irreversible).Select(e => e.Id).Order(StringComparer.Ordinal));
        foreach (var entry in Catalog.Entries.Where(e => !e.Irreversible))
        {
            var revert = entry.GetRevertOperations();
            Assert.NotEmpty(revert);
            Assert.False(OfflineRegistryTranslator.Translate(revert.ToList()).HasErrors, entry.Id);
            // Un service sans valeur Start ne démarre plus : elle est rétablie, jamais supprimée.
            Assert.DoesNotContain(revert, o => o.Kind == RegistryOperationKind.DeleteValue && o.Name == "Start");
        }
    }

    [Fact]
    public void Revert_restores_known_defaults_and_deletes_the_rest()
    {
        var policy = Assert.Single(Catalog.Find("security.disable-llmnr")!.GetRevertOperations());
        Assert.Equal((RegistryOperationKind.DeleteValue, "EnableMulticast"), (policy.Kind, policy.Name));

        var rdp = Assert.Single(Catalog.Find("remote.enable-rdp")!.GetRevertOperations());
        Assert.Equal((RegistryOperationKind.SetValue, "fDenyTSConnections", "1"), (rdp.Kind, rdp.Name, rdp.Data));

        var menu = Assert.Single(Catalog.Find("shell.classic-context-menu")!.GetRevertOperations());
        Assert.Equal((RegistryOperationKind.DeleteKey, @"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"), (menu.Kind, menu.Key));

        Assert.Equal(RegistryOperationKind.DeleteKey, Assert.Single(Catalog.Find("network.no-location-prompt")!.GetRevertOperations()).Kind);
        Assert.Empty(Catalog.Find("security.disable-smart-app-control")!.GetRevertOperations());
    }

    /// <summary>Valeurs du profil par défaut d'une image Windows 11 25H2 d'origine (26200.6584) : les supprimer ne rétablit pas Windows.</summary>
    [Theory]
    [InlineData("privacy.disable-tailored-experiences", "TailoredExperiencesWithDiagnosticDataEnabled=2")]
    [InlineData("privacy.disable-inking-typing-personalization", "RestrictImplicitInkCollection=0;RestrictImplicitTextCollection=0;HarvestContacts=1;AcceptedPrivacyPolicy=1")]
    [InlineData("consumer.disable-content-delivery", "FeatureManagementEnabled=0;OEMPreInstalledAppsEnabled=1;PreInstalledAppsEnabled=1;SilentInstalledAppsEnabled=1;SoftLandingEnabled=1;SystemPaneSuggestionsEnabled=1")]
    [InlineData("consumer.disable-lockscreen-tips", "RotatingLockScreenOverlayEnabled=1")]
    [InlineData("shell.disable-transparency", "EnableTransparency=1")]
    public void Revert_restores_the_values_of_the_default_profile(string id, string expected)
    {
        var entry = Catalog.Find(id)!;
        var revert = entry.GetRevertOperations();

        var restored = revert.Where(o => o.Kind == RegistryOperationKind.SetValue).ToList();
        Assert.Equal(expected.Split(';'), restored.Select(o => $"{o.Name}={o.Data}"));
        Assert.All(restored, r => Assert.Contains(entry.Operations, o => o.Key == r.Key && o.Name == r.Name && o.Type == r.Type));
        Assert.Equal(entry.Operations.Count, revert.Count);
        Assert.All(revert.Except(restored), o => Assert.Equal(RegistryOperationKind.DeleteValue, o.Kind));
    }

    [Fact]
    public void Dangerous_tweaks_are_marked()
    {
        Assert.Equal(RiskLevel.Dangerous, Catalog.Find("security.disable-uac")!.Risk);
        Assert.Equal(RiskLevel.Dangerous, Catalog.Find("security.disable-smartscreen")!.Risk);
        Assert.False(string.IsNullOrWhiteSpace(Catalog.Find("security.disable-uac")!.ApplyWarning));
        Assert.False(string.IsNullOrWhiteSpace(Catalog.Find("oobe.bypass-nro")!.ApplyWarning));
    }

    [Fact]
    public void Find_is_case_insensitive_and_trims()
    {
        Assert.Same(Catalog.Find("privacy.disable-telemetry"), Catalog.Find("  PRIVACY.Disable-Telemetry "));
        Assert.Null(Catalog.Find("privacy.does-not-exist"));
        Assert.Null(Catalog.Find(null));
        Assert.False(Catalog.Contains(""));
    }

    [Fact]
    public void Categories_are_listed_in_file_order()
    {
        Assert.Equal(Catalog.Categories.Count, Catalog.Categories.Distinct().Count());
        Assert.Equal(Catalog.Entries[0].Category, Catalog.Categories[0]);
        Assert.Contains("Confidentialité", Catalog.Categories);
    }

    [Fact]
    public void Telemetry_uses_the_edition_variant()
    {
        var entry = Catalog.Find("privacy.disable-telemetry")!;

        var pro = entry.Resolve(26200, RegistryTestSupport.Edition("Professional"));
        Assert.True(pro.IsApplicable);
        Assert.Null(pro.Variant);
        Assert.False(pro.EditionUnknown);
        Assert.Equal("1", Assert.Single(pro.Operations).Data);

        var enterprise = entry.Resolve(26200, RegistryTestSupport.Edition("Enterprise"));
        Assert.NotNull(enterprise.Variant);
        Assert.Equal("0", Assert.Single(enterprise.Operations).Data);

        var server = entry.Resolve(26100, RegistryTestSupport.Edition("ServerDatacenter", "Server"));
        Assert.Equal("0", Assert.Single(server.Operations).Data);

        var unknown = entry.Resolve(26200, null);
        Assert.True(unknown.EditionUnknown);
        Assert.Null(unknown.Variant);
        Assert.Equal("1", Assert.Single(unknown.Operations).Data);
    }

    [Fact]
    public void Edition_restricted_tweak_is_skipped_on_other_editions()
    {
        var entry = Catalog.Find("consumer.disable-consumer-features")!;
        Assert.Equal(TweakApplicability.EditionNotSupported, entry.Resolve(26200, RegistryTestSupport.Edition("Professional")).Applicability);
        Assert.Equal(TweakApplicability.EditionNotSupported, entry.Resolve(26200, RegistryTestSupport.Edition("Core")).Applicability);
        Assert.True(entry.Resolve(26200, RegistryTestSupport.Edition("EnterpriseS")).IsApplicable);
        Assert.True(entry.Resolve(26200, RegistryTestSupport.Edition("Education")).IsApplicable);

        var unknown = entry.Resolve(26200, null);
        Assert.True(unknown.IsApplicable);
        Assert.True(unknown.EditionUnknown);

        var rdp = Catalog.Find("remote.enable-rdp")!;
        Assert.Equal(TweakApplicability.EditionNotSupported, rdp.Resolve(26200, RegistryTestSupport.Edition("Core")).Applicability);
        Assert.True(rdp.Resolve(26200, RegistryTestSupport.Edition("ProfessionalWorkstation")).IsApplicable);
    }

    [Fact]
    public void Build_range_is_honoured()
    {
        var recall = Catalog.Find("ai.disable-recall")!;
        Assert.Equal(TweakApplicability.BuildNotSupported, recall.Resolve(22631, null).Applicability);
        Assert.True(recall.Resolve(26100, null).IsApplicable);
        Assert.True(recall.Resolve(null, null).IsApplicable);

        var chat = Catalog.Find("shell.disable-chat-icon")!;
        Assert.True(chat.Resolve(22631, null).IsApplicable);
        Assert.False(chat.Resolve(26100, null).IsApplicable);

        Assert.False(Catalog.Find("shell.hide-meet-now")!.Resolve(22000, null).IsApplicable);
    }

    [Fact]
    public void User_classes_and_ucpd_flags_are_derived_from_data()
    {
        Assert.True(Catalog.Find("shell.classic-context-menu")!.UserClasses);
        Assert.False(Catalog.Find("shell.show-file-extensions")!.UserClasses);
        Assert.True(Catalog.Find("shell.hide-widgets-button")!.UcpdProtected);
        Assert.True(Catalog.Find("remote.enable-rdp")!.HasOnlinePart);
        Assert.False(Catalog.Find("privacy.disable-telemetry")!.HasOnlinePart);

        var menu = Assert.Single(Catalog.Find("shell.classic-context-menu")!.Operations);
        Assert.Equal(RegistryValueType.String, menu.Type);
        Assert.Null(menu.Name);
        Assert.Equal(string.Empty, menu.Data);
    }

    [Fact]
    public void Services_tweaks_use_conditional_writes()
    {
        var fabric = Catalog.Find("ai.disable-ai-fabric-autostart")!;
        Assert.All(fabric.Operations.Where(o => o.Key.Contains(@"\Services\", StringComparison.OrdinalIgnoreCase)), o => Assert.True(o.OnlyIfKeyExists));
    }

    [Fact]
    public void Setup_complete_scripts_are_windows_powershell_5_1()
    {
        var scripts = Catalog.Entries.Where(e => e.HasOnlinePart).ToList();
        Assert.Contains(scripts, e => e.Id == "remote.enable-rdp");
        Assert.Contains(scripts, e => e.Id == "system.disable-hibernation");
        Assert.Contains(scripts, e => e.Id == "edge.disable-desktop-shortcut");
        foreach (var entry in scripts)
        {
            Assert.DoesNotMatch(@"(?i)\bexit\b", entry.SetupCompleteScript!);
            ScriptChecks.AssertPowerShell51(entry.SetupCompleteScript!);
        }

        Assert.Contains("@FirewallAPI.dll,-28752", Catalog.Find("remote.enable-rdp")!.SetupCompleteScript);
    }

    [Fact]
    public void Reserved_storage_is_written_in_the_registry_only()
    {
        var entry = Catalog.Find("system.disable-reserved-storage")!;
        var operation = Assert.Single(entry.Operations);
        Assert.Equal(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\ReserveManager", operation.Key);
        Assert.Equal("ShippedWithReserves", operation.Name);
        Assert.Equal("0", operation.Data);
        Assert.False(entry.HasOnlinePart);
    }

    [Fact]
    public void FromJson_round_trips_the_entries()
    {
        var json = NtlikeJson.Serialize(new { schemaVersion = 1, tweaks = Catalog.Entries });
        var copy = TweakCatalog.FromJson(json);
        Assert.Equal(Catalog.Entries.Select(e => e.Id), copy.Entries.Select(e => e.Id));
        Assert.Equal(
            Catalog.Entries.SelectMany(e => e.AllOperations()).Select(o => o.ToString()),
            copy.Entries.SelectMany(e => e.AllOperations()).Select(o => o.ToString()));
        Assert.Equal(Catalog.Find("privacy.disable-telemetry")!.Variants[0].Editions, copy.Find("privacy.disable-telemetry")!.Variants[0].Editions);
    }

    [Fact]
    public void FromJson_reports_every_problem()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "tweaks": [
                { "id": "a.one", "name": "Un", "category": "Test", "operations": [ { "key": "HKLM\\SAM\\Domains", "name": "X", "data": "1" } ] },
                { "id": "a.one", "name": "Deux", "category": "Test", "operations": [ { "key": "HKLM\\SOFTWARE\\X", "name": "Y", "data": "abc" } ], "conflicts": ["a.missing"] },
                { "id": "Bad Id", "name": "", "category": "", "operations": [], "editions": ["Pro fessional"],
                  "variants": [ { "editions": [], "operations": [] } ] },
                { "id": "a.three", "name": "Trois", "category": "Test", "minBuild": 26100, "maxBuild": 22000,
                  "operations": [ { "key": "HKLM\\SYSTEM\\ControlSet001\\Services\\X", "name": "Start", "data": "4" } ] }
              ]
            }
            """;

        var error = Assert.Throws<InvalidDataException>(() => TweakCatalog.FromJson(json));
        Assert.Contains("a.one : opérations n° 1", error.Message);
        Assert.Contains("a.one : identifiant en double", error.Message);
        Assert.Contains("a.missing", error.Message);
        Assert.Contains("Bad Id : identifiant invalide", error.Message);
        Assert.Contains("nom manquant", error.Message);
        Assert.Contains("aucune opération", error.Message);
        Assert.Contains("Pro fessional", error.Message);
        Assert.Contains("variante 1 sans édition", error.Message);
        Assert.Contains("MinBuild (26100) supérieure à MaxBuild (22000)", error.Message);
        Assert.Contains("ControlSet00N", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{ \"schemaVersion\": 1 }")]
    [InlineData("{ not json")]
    public void FromJson_rejects_unusable_documents(string json)
    {
        Assert.Throws<InvalidDataException>(() => TweakCatalog.FromJson(json));
    }
}
