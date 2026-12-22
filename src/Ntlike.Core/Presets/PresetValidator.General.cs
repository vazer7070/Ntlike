using System.Text.RegularExpressions;
using Ntlike.Core.Security;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    /// <summary>Jetons développés dans les chemins (<c>PlanContext.ExpandTokens</c>).</summary>
    internal static readonly string[] KnownTokens = ["media", "workspace", "mount", "temp", "output", "preset"];

    [GeneratedRegex(@"\{([^{}\\/]*)\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvironmentVariableName();

    private sealed partial class Checker
    {
        private void CheckGeneral()
        {
            if (!Has(P.Name))
            {
                Warning("NTL-PRESET-020", "name", "Le preset n'a pas de nom : il sera difficile à reconnaître dans les listes et les journaux.");
            }

            if (P.SchemaVersion != Preset.CurrentSchemaVersion)
            {
                Warning(
                    "NTL-PRESET-021",
                    "schemaVersion",
                    $"Version de schéma {Number(P.SchemaVersion)} en mémoire : le preset sera enregistré en version {Number(Preset.CurrentSchemaVersion)}.");
            }

            CheckModel();
            CheckSecrets();
            CheckHostPaths();
        }

        /// <summary>Valeurs d'énumération non définies et sections ou éléments null (preset construit par programme).</summary>
        private void CheckModel()
        {
            PresetContract.Visit(P, visit =>
            {
                if (visit.Value is null)
                {
                    var acceptsNull = visit.IsElement
                        ? PresetContract.ElementsAcceptNull(visit.Property, PresetContract.TypeInfo(visit.Property.PropertyType).ElementType ?? typeof(object))
                        : PresetContract.AcceptsNull(visit.Property);
                    if (!acceptsNull)
                    {
                        Error(
                            "NTL-PRESET-023",
                            visit.Path,
                            visit.IsElement
                                ? $"Élément null dans la liste « {PresetPath.Parent(visit.Path)} »."
                                : $"Valeur obligatoire absente (null) : « {visit.Path} ».");
                    }

                    return;
                }

                if (visit.Value is Enum value && !IsDefined(value))
                {
                    var type = value.GetType();
                    var names = FormatList(Enum.GetNames(type).Select(CamelCase));
                    Error(
                        "NTL-PRESET-022",
                        visit.Path,
                        $"Valeur {Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture)} non définie pour « {visit.Path} » (valeurs possibles : {names}).");
                }
            });
        }

        private static bool IsDefined(Enum value)
        {
            var type = value.GetType();
            if (!type.IsDefined(typeof(FlagsAttribute), inherit: false))
            {
                return Enum.IsDefined(type, value);
            }

            var all = Enum.GetValues(type).Cast<Enum>().Aggregate(0L, (mask, v) => mask | Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture));
            return (Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture) & ~all) == 0;
        }

        private void CheckSecrets()
        {
            foreach (var reference in PresetSecrets.Find(P))
            {
                var secret = reference.Secret;
                switch (secret.Storage)
                {
                    case SecretStorage.Plain when !secret.IsEmpty:
                        Warning(
                            "NTL-PRESET-024",
                            reference.Path,
                            $"{reference.Purpose} : secret stocké en clair dans le preset. Préférez la saisie à la construction (« prompt »), "
                            + "une variable d'environnement (« environment ») ou le chiffrement DPAPI (« protected »).");
                        break;

                    case SecretStorage.Environment when !Has(secret.Data):
                        Error("NTL-PRESET-025", reference.Path, $"{reference.Purpose} : aucun nom de variable d'environnement n'est indiqué (« data »).");
                        break;

                    case SecretStorage.Environment when secret.Data!.Trim().Any(c => c == '=' || char.IsControl(c)):
                        Error(
                            "NTL-PRESET-025",
                            reference.Path,
                            $"{reference.Purpose} : {Show(secret.Data)} n'est pas un nom de variable d'environnement valide (« = » et caractères de contrôle interdits).");
                        break;

                    case SecretStorage.Environment when !EnvironmentVariableName().IsMatch(secret.Data!.Trim()):
                        Warning(
                            "NTL-PRESET-029",
                            reference.Path,
                            $"{reference.Purpose} : nom de variable d'environnement inhabituel {Show(secret.Data)}. Seuls les lettres non accentuées, "
                            + "les chiffres et « _ » (sans chiffre initial) sont utilisables partout (cmd, PowerShell, systèmes d'intégration continue).");
                        break;

                    case SecretStorage.Protected when !Has(secret.Protector) || !Has(secret.Data):
                        Error(
                            "NTL-PRESET-025",
                            reference.Path,
                            $"{reference.Purpose} : secret chiffré incomplet (« protector » et « data » sont requis). Saisissez-le de nouveau.");
                        break;

                    case SecretStorage.Protected:
                        Info(
                            "NTL-PRESET-030",
                            reference.Path,
                            $"{reference.Purpose} : secret chiffré par le protecteur {Show(secret.Protector!.Trim())}, non portable : avec DPAPI, il ne "
                            + "peut être déchiffré que sur l'ordinateur qui l'a chiffré (et, pour « dpapi-user », avec le même compte). Pour partager "
                            + "le preset, préférez la saisie à la construction ou une variable d'environnement.");
                        break;
                }
            }
        }

        /// <summary>Chemins de fichiers lus sur l'ordinateur de construction : vides, jetons inconnus, chemins relatifs.</summary>
        private void CheckHostPaths()
        {
            foreach (var (path, value, required) in HostPaths())
            {
                if (value is null)
                {
                    continue;
                }

                if (!Has(value))
                {
                    if (required)
                    {
                        Error("NTL-PRESET-026", path, $"Chemin vide : « {path} » doit désigner un fichier ou un dossier.");
                    }

                    continue;
                }

                foreach (Match token in TokenPattern().Matches(value))
                {
                    var name = token.Groups[1].Value;
                    if (!KnownTokens.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        Warning(
                            "NTL-PRESET-027",
                            path,
                            $"Jeton inconnu « {{{name}}} » dans {Show(value)} : jetons possibles {FormatList(KnownTokens.Select(t => "{" + t + "}"))}.");
                    }
                }

                var trimmed = value.Trim();
                if (!WinPath.IsRooted(trimmed) && !trimmed.StartsWith('{') && !trimmed.StartsWith('%') && !trimmed.Contains("://", StringComparison.Ordinal))
                {
                    Warning(
                        "NTL-PRESET-028",
                        path,
                        $"Chemin relatif {Show(value)} : il dépendrait du dossier courant. Utilisez un chemin absolu ou « {{preset}}\\… » "
                        + "(dossier du fichier preset).");
                }
            }
        }

        /// <summary>Chemins de l'ordinateur de construction (fichiers lus, ISO écrite) ; les éléments désactivés sont ignorés.</summary>
        private IEnumerable<(string Path, string? Value, bool Required)> HostPaths()
        {
            if (P.Features is { } features)
            {
                yield return ("features.featureSource", features.FeatureSource, false);
                yield return ("features.capabilitySource", features.CapabilitySource, false);
                foreach (var (i, appx) in Items(features.AddAppx))
                {
                    if (!appx.Enabled)
                    {
                        continue;
                    }

                    var path = Index("features.addAppx", i);
                    yield return (path + ".packagePath", appx.PackagePath, true);
                    foreach (var (j, dependency) in Items(appx.DependencyPackagePaths))
                    {
                        yield return (Index(path + ".dependencyPackagePaths", j), dependency, true);
                    }

                    yield return (path + ".licensePath", appx.LicensePath, false);
                }
            }

            foreach (var (i, package) in Items(P.Updates?.Packages).Where(p => p.Item.Enabled))
            {
                yield return (Index("updates.packages", i) + ".path", package.Path, true);
            }

            if (P.Updates?.Online is { Enabled: true } online)
            {
                yield return ("updates.online.folder", online.Folder, false);
            }

            foreach (var (i, source) in Items(P.Drivers?.Sources).Where(s => s.Item.Enabled))
            {
                yield return (Index("drivers.sources", i) + ".path", source.Path, true);
            }

            foreach (var (i, file) in Items(P.Registry?.RegFiles))
            {
                yield return (Index("registry.regFiles", i), file, true);
            }

            if (P.Settings is { } settings)
            {
                yield return ("settings.defaultAppAssociations", settings.DefaultAppAssociations, false);
                yield return ("settings.startLayout", settings.StartLayout, false);
                yield return ("settings.oemFolder", settings.OemFolder, false);
                yield return ("settings.oem.logoPath", settings.Oem?.LogoPath, false);
                foreach (var (i, file) in Items(settings.Files).Where(f => f.Item.Enabled))
                {
                    yield return (Index("settings.files", i) + ".source", file.Source, true);
                }
            }

            if (U is not null)
            {
                yield return ("unattend.customAnswerFile", U.CustomAnswerFile, false);
            }

            yield return ("domain.offlineBlobFile", P.Domain?.OfflineBlobFile, false);
            foreach (var (i, software) in Items(P.PostSetup?.Software).Where(s => s.Item.Enabled))
            {
                yield return (Index("postSetup.software", i) + ".source", software.Source, false);
            }

            foreach (var (i, script) in Items(P.PostSetup?.Scripts).Where(s => s.Item.Enabled))
            {
                yield return (Index("postSetup.scripts", i) + ".path", script.Path, false);
            }

            if (P.Output is { CreateIso: true } output)
            {
                yield return ("output.isoPath", output.IsoPath, false);
            }

            yield return ("deployment.fog.clientMsiPath", Fog?.ClientMsiPath, false);
        }

        /// <summary>
        /// Chemin relatif à la racine de l'image : ni lecteur, ni UNC, ni « .. » (sinon l'opération porterait sur l'ordinateur de
        /// construction). Retourne un message d'erreur ou null.
        /// </summary>
        private static string? ImageRelativePathProblem(string value)
        {
            var normalized = value.Trim().Replace('/', '\\');
            if (normalized.Length >= 2 && normalized[1] == ':')
            {
                return "il ne doit pas commencer par une lettre de lecteur (chemin relatif à la racine de l'image attendu, ex. « Windows\\Web »)";
            }

            if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return "un chemin réseau (UNC) n'est pas un emplacement de l'image";
            }

            if (normalized.Split('\\').Any(segment => segment.Trim() == ".."))
            {
                return "« .. » ferait sortir de l'image";
            }

            return null;
        }
    }
}
