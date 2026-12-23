using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Cli.Commands.Catalog;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Catalog;
using Ntlike.Core.Components;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Serialization;
using Ntlike.Core.Validation;

namespace Ntlike.Cli.Tests.Commands;

public sealed class CatalogCommandTests : IDisposable
{
    private readonly CliTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Theory]
    [InlineData("tweaks", "privacy.disable-telemetry")]
    [InlineData("services", "DiagTrack")]
    [InlineData("appx", "Microsoft.BingWeather")]
    [InlineData("capabilities", "OpenSSH.Server")]
    [InlineData("features", "SMB1Protocol")]
    [InlineData("packages", "package-windows-media-player")]
    [InlineData("software", "7zip.7zip")]
    [InlineData("linux-settings", "ssh.no-root")]
    [InlineData("linux-services", "cups.socket")]
    [InlineData("linux-remove", "libreoffice")]
    [InlineData("linux-install", "ssh-server")]
    [InlineData("linux-repositories", "packages.mozilla.org")]
    [InlineData("linux-software", "firefox-l10n-fr")]
    public void List_ShowsEveryEntryOfACatalog(string kind, string expected)
    {
        var result = _host.Run("catalog", "list", kind);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(expected, result.Output);
        Assert.Contains("Identifiant", result.Output);
        Assert.Contains($"{CatalogItem.List(CatalogItem.ParseKind(kind)).Count} entrées.", result.Output);
        Assert.DoesNotContain("…\u0020│", result.Output);
        Assert.Equal(string.Empty, result.Errors);
    }

    [Theory]
    [InlineData("Réglages", "tweaks")]
    [InlineData("service", "services")]
    [InlineData("APPLICATIONS", "appx")]
    [InlineData("logiciels", "software")]
    public void List_AcceptsCommonAliases(string alias, string kind)
    {
        Assert.Equal(_host.Run("catalog", "list", kind).Output, _host.Run("catalog", "list", alias).Output);
    }

    [Fact]
    public void List_SearchIgnoresCaseAndAccents()
    {
        var result = _host.Run("catalog", "list", "services", "--search", "TELEMETRIE");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("DiagTrack", result.Output);
        Assert.DoesNotContain("télécopie", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"sur {ServiceCatalog.Default.Entries.Count}.", result.Output);
    }

    [Fact]
    public void List_JsonGivesTheValueToWriteInAPreset()
    {
        var result = _host.Run("catalog", "list", "tweaks", "--category", "confidentialite", "--recommended", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        using var json = JsonDocument.Parse(result.Output);
        var telemetry = json.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetString() == "privacy.disable-telemetry");
        Assert.Equal("tweaks", telemetry.GetProperty("kind").GetString());
        Assert.Equal("Confidentialité", telemetry.GetProperty("category").GetString());
        Assert.Equal("safe", telemetry.GetProperty("risk").GetString());
        Assert.True(telemetry.GetProperty("recommended").GetBoolean());
        Assert.Equal("registry.tweaks", telemetry.GetProperty("presetPath").GetString());
        Assert.Equal("privacy.disable-telemetry", telemetry.GetProperty("presetValues")[0].GetString());
        Assert.False(telemetry.TryGetProperty("entry", out _));
    }

    [Fact]
    public void List_FiltersByWindowsBuild()
    {
        // Le bandeau de recherche Bing n'existe qu'à partir de la build 26100.
        var windows10 = _host.Run("catalog", "list", "appx", "--build", "19045", "--json");
        var windows11 = _host.Run("catalog", "list", "appx", "--build", "26100", "--json");

        Assert.DoesNotContain("\"appx-bing-search\"", windows10.Output);
        Assert.Contains("\"appx-bing-search\"", windows11.Output);
    }

    [Fact]
    public void List_WithoutMatch_SucceedsAndListsTheCategories()
    {
        var text = _host.Run("catalog", "list", "tweaks", "--category", "inexistante");
        var json = _host.Run("catalog", "list", "tweaks", "--category", "inexistante", "--json");

        Assert.Equal(ExitCodes.Success, text.ExitCode);
        Assert.Equal(string.Empty, text.Output);
        Assert.Contains("Confidentialité", text.Errors);
        Assert.Equal("[]", json.Output.Trim());
        Assert.Equal(string.Empty, json.Errors);
    }

    [Fact]
    public void List_RefusesUnknownCatalogAndMisplacedOption()
    {
        var unknown = _host.Run("catalog", "list", "pilotes");
        var misplaced = _host.Run("catalog", "list", "services", "--recommended");

        Assert.Equal(ExitCodes.InvalidArguments, unknown.ExitCode);
        Assert.Contains("« pilotes »", unknown.Errors);
        Assert.Contains("capabilities", unknown.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, misplaced.ExitCode);
        Assert.Contains("--recommended", misplaced.Errors);
    }

    [Fact]
    public void Show_DescribesATweakAndItsVariants()
    {
        var result = _host.Run("catalog", "show", "tweaks", "privacy.disable-telemetry");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains(@"HKLM\SOFTWARE\Policies\Microsoft\Windows\DataCollection\AllowTelemetry = 1", result.Output);
        Assert.Contains("Variante (Enterprise, Education, Server)", result.Output);
        Assert.Contains("registry.tweaks", result.Output);
        Assert.Contains("\"privacy.disable-telemetry\"", result.Output);
    }

    [Fact]
    public void Show_FindsAServiceByItsNameAndSuggestsAStartMode()
    {
        var result = _host.Run("catalog", "show", "services", "diagtrack");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("""{"name":"DiagTrack","startMode":"disabled"}""", result.Output);
        Assert.Contains("automatique", result.Output);
    }

    [Fact]
    public void Show_ExplainsProtectedComponents()
    {
        var result = _host.Run("catalog", "show", "appx", "Microsoft.SecHealthUI");
        var json = _host.Run("catalog", "show", "appx", "Microsoft.SecHealthUI", "--json");

        Assert.Contains("Windows en dépend", result.Output);
        Assert.DoesNotContain("À ajouter à la liste", result.Output);
        Assert.Contains("\"protected\": true", json.Output);
        Assert.DoesNotContain("presetValues", json.Output);
    }

    [Fact]
    public void Show_TellsHowToAddACapabilityOrAFeature()
    {
        Assert.Contains("features.addCapabilities = \"OpenSSH.Server~~~~0.0.1.0\"", _host.Run("catalog", "show", "capabilities", "OpenSSH.Server").Output);
        Assert.Contains("features.enableFeatures = \"NetFx3\"", _host.Run("catalog", "show", "features", "NetFx3").Output);
    }

    [Fact]
    public void Show_UnknownEntrySuggestsCloseOnes()
    {
        var close = _host.Run("catalog", "show", "software", "7zip");
        var unknown = _host.Run("catalog", "show", "software", "zzz-inconnu");

        Assert.Equal(ExitCodes.InvalidArguments, close.ExitCode);
        Assert.Contains("7-zip", close.Errors);
        Assert.Equal(ExitCodes.InvalidArguments, unknown.ExitCode);
        Assert.Contains("ntlike catalog list software", unknown.Errors);
    }

    [Fact]
    public void Show_JsonContainsTheWholeEntry()
    {
        var result = _host.Run("catalog", "show", "tweaks", "privacy.disable-telemetry", "--json");

        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("entry").GetProperty("variants").ValueKind);
    }

    /// <summary>Tout ce que la commande propose d'écrire dans un preset doit être accepté par la validation.</summary>
    [Fact]
    public void SuggestedPresetValuesAreValid()
    {
        var preset = new Preset { Name = "Toutes les valeurs proposées" };
        preset.Registry.Tweaks.AddRange(Values<string>(CatalogKind.Tweaks));
        preset.Services.Changes.AddRange(Values<ServiceChange>(CatalogKind.Services));
        preset.Components.RemoveAppx.AddRange(Values<string>(CatalogKind.Appx));
        preset.Components.RemoveCapabilities.AddRange(Values<string>(CatalogKind.Capabilities));
        preset.Components.DisableFeatures.AddRange(Values<string>(CatalogKind.Features));
        preset.Components.RemovePackages.AddRange(Values<string>(CatalogKind.Packages));

        var errors = PresetValidator.Validate(preset, Core.Planning.PresetValidationContexts.FromCatalogs())
            .Where(i => i.Severity == IssueSeverity.Error)

            // Tous les réglages à la fois : les incompatibilités entre réglages sont attendues.
            .Where(i => !i.Message.Contains("incompatible", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Empty(errors);

        static IEnumerable<T> Values<T>(CatalogKind kind) => CatalogItem.List(kind).SelectMany(i => i.PresetValues).Cast<T>();
    }

    /// <summary>Les valeurs proposées pour chaque distribution s'écrivent dans un preset et y sont acceptées.</summary>
    [Theory]
    [InlineData("ubuntu 24.04")]
    [InlineData("debian")]
    [InlineData("fedora")]
    [InlineData("rhel 10")]
    [InlineData("opensuse")]
    [InlineData("arch")]
    public void Linux_SuggestedPresetValuesAreValid(string distribution)
    {
        var system = LinuxCatalogs.ParseDistribution(distribution)!;
        var preset = new JsonObject { ["schemaVersion"] = 1, ["name"] = distribution, ["system"] = "linux" };
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in Enum.GetValues<CatalogKind>().Where(LinuxCatalogs.IsLinux))
        {
            var items = CatalogItem.List(kind, system);
            Assert.NotEmpty(items);
            foreach (var write in items.SelectMany(i => i.Also.Prepend(new CatalogWrite(i.PresetPath, i.PresetValues))))
            {
                JsonNode node = preset;
                var names = write.Path.Split('.');
                foreach (var name in names[..^1])
                {
                    node = node[name] ??= new JsonObject();
                }

                var list = (node[names[^1]] ??= new JsonArray()).AsArray();
                foreach (var value in write.Values.Select(v => NtlikeJson.Serialize(v, indented: false)).Where(v => known.Add(write.Path + v)))
                {
                    list.Add(JsonNode.Parse(value));
                }
            }
        }

        var loaded = PresetSerializer.Load(preset.ToJsonString());

        Assert.Empty(loaded.Issues);
        Assert.Empty(PresetValidator.Validate(loaded.Preset, new PresetValidationContext { LinuxImage = system }).Where(i => i.Severity == IssueSeverity.Error));
    }

    [Fact]
    public void Linux_EntriesFollowTheDistribution()
    {
        Assert.Contains("firefox-esr", _host.Run("catalog", "show", "linux-software", "firefox", "--distribution", "debian").Output);
        var fedora = _host.Run("catalog", "list", "linux-remove", "--distribution", "fedora");
        Assert.DoesNotContain("landscape", fedora.Output);
        Assert.Contains("sur", _host.Run("catalog", "list", "linux-settings", "--recommended").Output);

        var both = JsonDocument.Parse(_host.Run("catalog", "show", "linux-software", "microsoft-edge", "--json").Output).RootElement;
        Assert.Equal("linux.packages.install", both.GetProperty("presetPath").GetString());
        Assert.Equal("linux.repositories.add", both.GetProperty("presetAlso")[0].GetProperty("path").GetString());

        foreach (var refused in new[]
        {
            _host.Run("catalog", "list", "linux-settings", "--build", "26100"), _host.Run("catalog", "list", "appx", "--distribution", "debian"),
            _host.Run("catalog", "list", "linux-software", "--distribution", "hurd"),
        })
        {
            Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
        }
    }

    [Fact]
    public void Linux_AServiceIsFoundByAnyOfItsUnits()
    {
        var result = _host.Run("catalog", "show", "linux-services", "cups.socket");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("cups.service", result.Output);
        Assert.Contains("linux.services.", result.Output);
    }

    [Theory]
    [InlineData("Télémétrie  et\tdiagnostic", "telemetrie et diagnostic")]
    [InlineData("L\u2019été", "l'ete")]
    [InlineData(null, "")]
    public void SearchTextIsNormalized(string? text, string expected) => Assert.Equal(expected, TextSearch.Normalize(text));
}
