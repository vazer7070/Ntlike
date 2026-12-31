using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ntlike.Core.PostSetup;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Import;

/// <summary>Listes de logiciels d'un gestionnaire de paquets ; un logiciel du catalogue de NTLike y est reconnu.</summary>
internal static class SoftwareListReader
{
    /// <summary>Attributs d'un <c>&lt;package&gt;</c> de Chocolatey et option de <c>choco install</c> correspondante.</summary>
    private static readonly (string Attribute, string Option)[] ChocolateyOptions =
    [
        ("source", "--source"),
        ("installArguments", "--install-arguments"),
        ("packageParameters", "--package-parameters"),
        ("executionTimeout", "--execution-timeout"),
    ];

    private static readonly (string Attribute, string Option)[] ChocolateySwitches =
    [
        ("overrideArguments", "--override-arguments"),
        ("notSilent", "--not-silent"),
        ("forceX86", "--x86"),
        ("allowMultipleVersions", "--allow-multiple-versions"),
        ("ignoreDependencies", "--ignore-dependencies"),
        ("forceDependencies", "--force-dependencies"),
        ("skipAutomationScripts", "--skip-automation-scripts"),
        ("ignoreChecksums", "--ignore-checksums"),
        ("allowEmptyChecksums", "--allow-empty-checksums"),
        ("allowEmptyChecksumsSecure", "--allow-empty-checksums-secure"),
        ("applyInstallArgumentsToDependencies", "--apply-install-arguments-to-dependencies"),
        ("applyPackageParametersToDependencies", "--apply-package-parameters-to-dependencies"),
        ("force", "--force"),
        ("prerelease", "--prerelease"),
        ("pre", "--prerelease"),
    ];

    /// <summary>Résultat de <c>winget export</c>.</summary>
    public static PresetImport ReadWinget(string text, string source)
    {
        var root = JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        var seen = new HashSet<(string Id, string? Version, PostSetupPhase Phase)>();
        foreach (var from in (root["Sources"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var details = from["SourceDetails"] as JsonObject;
            var name = Text(details?["Name"]) ?? "winget";
            foreach (var package in (from["Packages"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(package["PackageIdentifier"]) is not { Length: > 0 } id)
                {
                    missing.Add(new NotImportedItem("Packages", package.ToJsonString(), "Paquet sans identifiant."));
                    continue;
                }

                if (!name.Equals("winget", StringComparison.OrdinalIgnoreCase))
                {
                    missing.Add(new NotImportedItem($"Sources/{name}", id, "NTLike installe depuis la source publique winget seulement."));
                    continue;
                }

                var item = Create(id, SoftwareInstallMethod.Winget, e => e.WingetId);
                item.Version = Text(package["Version"]);
                if (Text(package["Scope"]) is { } scope && scope.Equals("user", StringComparison.OrdinalIgnoreCase))
                {
                    item.Phase = PostSetupPhase.EveryUserFirstLogon;
                }

                // winget nomme parfois deux fois le même paquet.
                if (seen.Add((id.ToUpperInvariant(), item.Version, item.Phase)))
                {
                    preset.PostSetup.Software.Add(item);
                }
            }
        }

        return new PresetImport(PresetImportKind.WingetExport, source, preset) { NotImported = missing };
    }

    /// <summary>Fichier <c>packages.config</c> de Chocolatey, avec ses options supplémentaires.</summary>
    public static PresetImport ReadChocolatey(string text, string source)
    {
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        foreach (var package in ImportXml.Load(text).Root!.Elements().Where(e => e.Name.LocalName == "package"))
        {
            var attributes = package.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value.Trim(), StringComparer.OrdinalIgnoreCase);
            if (!attributes.Remove("id", out var id) || id.Length == 0)
            {
                missing.Add(new NotImportedItem("package", package.ToString(), "Paquet sans identifiant."));
                continue;
            }

            var item = Create(id, SoftwareInstallMethod.Chocolatey, e => e.ChocolateyId);
            item.Version = attributes.Remove("version", out var version) && version.Length > 0 ? version : null;
            item.Enabled = !(attributes.Remove("disabled", out var disabled) && IsTrue(disabled));
            var options = new List<string>();
            foreach (var (attribute, option) in ChocolateyOptions)
            {
                if (attributes.Remove(attribute, out var value) && value.Length > 0)
                {
                    options.Add($"{option}=\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"");
                    if (attribute == "executionTimeout" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > item.TimeoutMinutes * 60)
                    {
                        item.TimeoutMinutes = (seconds + 59) / 60;
                    }
                }
            }

            foreach (var (attribute, option) in ChocolateySwitches)
            {
                if (attributes.Remove(attribute, out var value) && IsTrue(value))
                {
                    options.Add(option);
                }
            }

            item.Arguments = options.Count == 0 ? null : string.Join(' ', options);
            missing.AddRange(attributes.Where(a => !a.Key.Equals("xmlns", StringComparison.OrdinalIgnoreCase) && !IsFalse(a.Value)).Select(a => new NotImportedItem($"{id}/{a.Key}", a.Value, "Option de Chocolatey inconnue de NTLike.")));
            preset.PostSetup.Software.Add(item);
        }

        return new PresetImport(PresetImportKind.ChocolateyPackages, source, preset) { NotImported = missing };
    }

    /// <summary>Logiciel du catalogue de même identifiant, sinon l'identifiant seul.</summary>
    internal static SoftwareItem Create(string id, SoftwareInstallMethod method, Func<SoftwareCatalogEntry, string?> identifier) =>
        SoftwareCatalog.Entries.FirstOrDefault(e => id.Equals(identifier(e)?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } entry
            ? SoftwareCatalog.CreateItem(entry, method)
            : new SoftwareItem { Name = id, PackageId = id, Kind = method == SoftwareInstallMethod.Winget ? SoftwareKind.Winget : SoftwareKind.Chocolatey };

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static bool IsTrue(string value) => value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1";

    private static bool IsFalse(string value) => value.Length == 0 || value.Equals("false", StringComparison.OrdinalIgnoreCase) || value == "0";
}
