using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;

namespace Ntlike.Core.Import;

/// <summary>Réglage changé dans un export anonyme.</summary>
/// <param name="Path">Réglage.</param>
/// <param name="Before">Valeur d'origine ; un secret est masqué.</param>
/// <param name="After">Valeur de remplacement ; null = vidé.</param>
public sealed record AnonymizedSetting(PresetPart Part, string Path, string? Before, string? After)
{
    /// <summary>Nom du réglage, comme sur sa page.</summary>
    public string Name { get; init; } = PresetNames.Of(Path);

    /// <summary><see cref="Before"/> comme la page l'écrit.</summary>
    public string? BeforeText { get; init; } = Before;

    /// <summary><see cref="After"/> comme la page l'écrit.</summary>
    public string? AfterText { get; init; } = After;

    public override string ToString() => $"{Name} : {PresetNamesText.OrEmpty(BeforeText)} → {PresetNamesText.OrEmpty(AfterText)}";
}

/// <summary>Copie d'un preset sans données privées.</summary>
/// <param name="Preset">Copie ; le preset d'origine n'est pas modifié.</param>
/// <param name="Changes">Tout ce qui a été remplacé ou vidé.</param>
/// <param name="ToReview">Textes libres gardés (scripts, commandes) : seul leur auteur sait s'ils révèlent autre chose.</param>
public sealed record AnonymousPreset(Preset Preset, IReadOnlyList<AnonymizedSetting> Changes, IReadOnlyList<string> ToReview)
{
    /// <summary>Partie et nom de chaque réglage de <see cref="ToReview"/>, dans le même ordre.</summary>
    public IReadOnlyList<string> ToReviewNames { get; init; } = ToReview.Select(PresetNames.Of).ToList();
}

/// <summary>
/// Retire d'un preset ce qui désigne une personne, une organisation ou un réseau. Le même nom est toujours remplacé par le même,
/// partout, y compris dans les scripts : la copie garde le sens de l'original et reste valide.
/// </summary>
public static class PresetAnonymizer
{
    public static AnonymousPreset Anonymize(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var changes = new List<AnonymizedSetting>();
        var original = PresetTree.ToJson(preset);
        var document = PresetTree.ToJson(WithoutMarkedSecrets(preset, original, changes));
        var names = new AnonymousNames();

        // Les noms d'abord, pour les reconnaître ensuite dans les textes libres.
        Walk(document, PresetParts.Defaults, PresetContract.PresetTypeInfo, string.Empty, (path, property, value) =>
        {
            names.Replace(PrivacyMap.Of(path), value, path);
            return value;
        });

        var review = new List<string>();
        Walk(document, PresetParts.Defaults, PresetContract.PresetTypeInfo, string.Empty, (path, property, value) =>
        {
            var kind = PrivacyMap.Of(path);
            var replaced = kind switch
            {
                PrivacyKind.Public => KnownNames.Contains(value) ? value : names.ScrubOrganizations(value),
                PrivacyKind.Free => names.Scrub(value),
                _ => names.Replace(kind, value, path),
            };
            if (replaced != value)
            {
                changes.Add(new AnonymizedSetting(PresetParts.Of(path), path, PresetComparison.Show(property, value), replaced)
                {
                    Name = PresetNamesText.Name(original, path),
                    BeforeText = PresetNamesText.Value(path, property, value),
                    AfterText = replaced is null ? null : PresetNamesText.Value(path, property, replaced),
                });
            }

            if (kind is PrivacyKind.Free or PrivacyKind.Disk && !string.IsNullOrWhiteSpace(replaced))
            {
                review.Add(path);
            }

            return replaced;
        }, (path, secret) => changes.Add(new AnonymizedSetting(PresetParts.Of(path), path, PresetComparison.Hidden, "demandé à la construction")
        {
            Name = PresetNamesText.Name(original, path),
            // Une question déjà posée à la construction perd son texte.
            BeforeText = (string?)secret["storage"] == "prompt" ? (string?)secret["data"] : PresetNamesText.Secret(secret),
            AfterText = "Demandé à la construction",
        }));

        var result = PresetTree.FromJson(document);
        (result.CreatedAt, result.ModifiedAt) = (null, null);
        return new AnonymousPreset(result, changes, review) { ToReviewNames = review.Select(p => $"{PresetParts.Of(p).Title} : {PresetNames.Lower(PresetNamesText.Name(original, p))}").ToList() };
    }

    /// <summary>Copie sans les valeurs que le preset dit secrètes, ou que leur nom annonce.</summary>
    internal static Preset WithoutMarkedSecrets(Preset preset, JsonObject original, List<AnonymizedSetting> changes)
    {
        var copy = PresetTree.FromJson(PresetTree.ToJson(preset));
        foreach (var (i, operation) in copy.Registry.Operations.Index())
        {
            // « DisablePasswordReveal = 1 » n'est pas un mot de passe.
            var isNumber = operation.Type is RegistryValueType.DWord or RegistryValueType.QWord;
            if (operation.Sensitive || (operation.HidesData && !isNumber))
            {
                operation.Data = Hide($"registry.operations[{i}].data", operation.Data, isNumber ? "0" : operation.Type is RegistryValueType.Binary or RegistryValueType.None ? string.Empty : SecretMasker.Mask);
            }
        }

        foreach (var (i, variable) in copy.Additions.EnvironmentVariables.Index().Where(v => SecretMasker.IsSensitiveValue(v.Item.Name, v.Item.Value)))
        {
            variable.Value = Hide($"additions.environmentVariables[{i}].value", variable.Value, SecretMasker.Mask) ?? string.Empty;
        }

        foreach (var (i, variable) in copy.Linux.Settings.Environment.Index().Where(v => SecretMasker.IsSensitiveValue(v.Item.Name, v.Item.Value)))
        {
            variable.Value = Hide($"linux.settings.environment[{i}].value", variable.Value, SecretMasker.Mask) ?? string.Empty;
        }

        foreach (var (i, value) in copy.Linux.Settings.Values.Index().Where(v => SecretMasker.IsSensitiveValue(v.Item.Key, v.Item.Value)))
        {
            value.Value = Hide($"linux.settings.values[{i}].value", value.Value, SecretMasker.Mask);
        }

        foreach (var (i, value) in copy.Linux.Desktop.Dconf.Index().Where(v => SecretMasker.IsSensitiveValue(v.Item.Key, v.Item.Value)))
        {
            // Un texte GVariant garde ses apostrophes : la clé reste valide.
            value.Value = Hide($"linux.desktop.dconf[{i}].value", value.Value, $"'{SecretMasker.Mask}'") ?? string.Empty;
        }

        foreach (var (i, script) in copy.PostSetup.Scripts.Index().Where(s => s.Item.ContainsSecret))
        {
            script.Content = Hide($"postSetup.scripts[{i}].content", script.Content, script.Kind switch { ScriptKind.Cmd => "rem ", ScriptKind.Registry => "; ", _ => "# " } + SecretMasker.Mask);
            script.Arguments = Hide($"postSetup.scripts[{i}].arguments", script.Arguments, SecretMasker.Mask);
        }

        return copy;

        string? Hide(string path, string? value, string replacement)
        {
            if (string.IsNullOrWhiteSpace(value) || value == replacement)
            {
                return value;
            }

            changes.Add(new AnonymizedSetting(PresetParts.Of(path), path, PresetComparison.Hidden, replacement) { Name = PresetNamesText.Name(original, path) });
            return replacement;
        }
    }

    /// <summary>Remplace chaque texte différent de sa valeur de départ ; null le vide, et le retire d'une liste.</summary>
    internal static void Walk(JsonObject node, JsonObject? defaults, JsonTypeInfo type, string path, Func<string, JsonPropertyInfo, string, string?> replace, Action<string, JsonObject>? hideSecret = null)
    {
        foreach (var property in PresetTree.Properties(type))
        {
            if (node[property.Name] is not { } value || PresetTree.Same(value, defaults?[property.Name]))
            {
                continue;
            }

            var child = PresetPath.Property(path, property.Name);
            var info = PresetContract.TypeInfo(property.PropertyType);
            if (property.PropertyType == typeof(SecretValue))
            {
                if (hideSecret is not null && value is JsonObject secret)
                {
                    // Un mot de passe attendu reste attendu : il sera demandé.
                    if (secret["storage"]?.GetValue<string>() != "prompt" || secret["data"] is not null)
                    {
                        node[property.Name] = new JsonObject { ["storage"] = "prompt" };
                        hideSecret(child, secret);
                    }
                }
            }
            else if (info.Kind == JsonTypeInfoKind.Object && value is JsonObject inner)
            {
                Walk(inner, defaults?[property.Name] as JsonObject ?? PresetTree.DefaultsOf(property.PropertyType), info, child, replace, hideSecret);
            }
            else if (info.ElementType is { } element && value is JsonArray array)
            {
                var elementInfo = PresetContract.TypeInfo(element);
                var itemDefaults = elementInfo.Kind == JsonTypeInfoKind.Object && element != typeof(SecretValue) ? PresetTree.DefaultsOf(element) : null;
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonObject item && elementInfo.Kind == JsonTypeInfoKind.Object)
                    {
                        Walk(item, itemDefaults, elementInfo, PresetPath.Index(child, i), replace, hideSecret);
                    }
                    else if (element == typeof(string) && array[i] is JsonValue text)
                    {
                        array[i] = replace(PresetPath.Index(child, i), property, text.GetValue<string>());
                    }
                }

                for (var i = array.Count - 1; i >= 0 && element == typeof(string); i--)
                {
                    if (array[i] is null)
                    {
                        array.RemoveAt(i);
                    }
                }
            }
            else if (property.PropertyType == typeof(string) && value is JsonValue single)
            {
                var replaced = replace(child, property, single.GetValue<string>());
                node[property.Name] = replaced ?? (PresetContract.AcceptsNull(property) ? null : string.Empty);
                if (node[property.Name] is null)
                {
                    node.Remove(property.Name);
                }
            }
        }
    }
}

/// <summary>Table des noms d'un export anonyme : même nom, même remplacement.</summary>
internal sealed partial class AnonymousNames
{
    /// <summary>Comptes, groupes et mots que tout Windows ou tout Linux connaît.</summary>
    private static readonly HashSet<string> WellKnown = new(
        """
        administrator administrateur administrators administrateurs admin guest invité system système service networkservice localservice users utilisateurs user utilisateur
        root nobody daemon www-data sudo wheel adm audio video plugdev lpadmin docker sambashare users staff everyone tous builtin workgroup groupe localsubnet localsubnet4 localsubnet6
        internet intranet dhcp dns wins defaultgateway ply2renterprise any localhost local localdomain windows microsoft program programs programdata public default setup scripts
        network server serveur client poste desktop laptop office entreprise enterprise company société groupe ecole école lycée collège mairie informatique support service services
        software system32 drivers images image logiciels fichiers domaine domain fog fogproject ntlike ubuntu debian fedora linux
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);

    /// <summary>Sites publics d'éditeurs, de constructeurs et de distributions : leurs adresses ne disent rien de l'utilisateur.</summary>
    private static readonly string[] PublicHosts =
    [
        "microsoft.com", "aka.ms", "windowsupdate.com", "windows.com", "windows.net", "visualstudio.com", "office.com", "office.net", "chocolatey.org", "winget.run",
        "github.com", "githubusercontent.com", "gitlab.com", "sourceforge.net", "fogproject.org", "debian.org", "ubuntu.com", "launchpadcontent.net", "canonical.com",
        "linuxmint.com", "fedoraproject.org", "opensuse.org", "suse.com", "archlinux.org", "almalinux.org", "rockylinux.org", "centos.org", "redhat.com", "oracle.com",
        "flathub.org", "snapcraft.io", "dell.com", "hp.com", "lenovo.com", "google.com", "mozilla.org", "mozilla.net", "videolan.org", "7-zip.org", "adobe.com",
        "libreoffice.org", "docker.com", "nvidia.com", "amd.com", "intel.com", "ntp.org", "w3.org", "schemas.microsoft.com",
    ];

    private static readonly HashSet<string> PublicAddresses = new(StringComparer.OrdinalIgnoreCase) { "1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9" };

    private readonly Dictionary<(string Family, string Value), string> _names = [];
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    /// <summary>Noms à reconnaître dans les textes libres, avec leur remplacement.</summary>
    private readonly Dictionary<string, string> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _organizations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _produced = new(StringComparer.OrdinalIgnoreCase);
    private Regex? _knownPattern;
    private Regex? _organizationPattern;

    /// <summary>Remplacement d'une valeur d'une nature donnée ; null = vider.</summary>
    public string? Replace(PrivacyKind kind, string value, string path)
    {
        var text = value.Trim();
        if (text.Length == 0)
        {
            return value;
        }

        var isLinux = PresetParts.IsWithin(path, "linux");
        return kind switch
        {
            PrivacyKind.Public or PrivacyKind.Free => value,
            PrivacyKind.Drop => null,
            PrivacyKind.Path => LocalPath(text, isLinux),
            PrivacyKind.Location => text.Contains("://", StringComparison.Ordinal) ? Addresses(text) : LocalPath(text, isLinux),
            PrivacyKind.Address => Addresses(text),
            PrivacyKind.Computer => Computer(text, isLinux),
            PrivacyKind.Account => Account(text),
            PrivacyKind.Email => Email(text),
            PrivacyKind.Domain => Domain(text),
            PrivacyKind.Unit => Unit(text),
            PrivacyKind.Organization => Remember(Name("Organisation", " ", text), text, isOrganization: true, withWords: true),
            PrivacyKind.Person => Remember(Name("Personne", " ", text), text),
            PrivacyKind.Group => WellKnown.Contains(text) ? text : Remember(Name("groupe", string.Empty, text), text),
            PrivacyKind.Name => Remember(Name(path.StartsWith("name", StringComparison.Ordinal) ? "Preset" : "nom", path.StartsWith("name", StringComparison.Ordinal) ? " " : string.Empty, text), text),
            PrivacyKind.Ssid => Remember(Name("Reseau", string.Empty, text), text),
            PrivacyKind.Mac => Mac(text),
            PrivacyKind.Serial => Remember(Name("SERIE", string.Empty, text), text),
            PrivacyKind.Disk => Disk(text),
            _ => Remember(Name("valeur", string.Empty, text), text),
        };
    }

    /// <summary>Mot courant : le masquer partout rendrait un texte illisible sans rien cacher.</summary>
    internal static bool IsWellKnown(string name) => WellKnown.Contains(name);

    /// <summary>Texte libre sans les noms rencontrés ailleurs, ni adresses, ni mots de passe reconnaissables.</summary>
    public string Scrub(string text)
    {
        if (text.Length == 0)
        {
            return text;
        }

        text = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('<') ? RewriteXml(text) : text;
        text = WithoutCommandSecrets(SecretMasker.Default.Apply(text));
        text = ProductKey().Replace(text, "00000-00000-00000-00000-00000");
        text = EmailPattern().Replace(text, m => Email(m.Value));
        text = Url().Replace(text, m => Addresses(m.Value));
        text = Share().Replace(text, m => m.Groups["start"].Value + $@"\\{Host(m.Groups["host"].Value)}\{Remember(Name("partage", string.Empty, m.Groups["share"].Value), null)}");
        text = Profile().Replace(text, m => m.Groups["start"].Value + Account(m.Groups["name"].Value));
        text = MacPattern().Replace(text, m => Mac(m.Value));
        text = Ip().Replace(text, m => IpAddress(m.Value) ?? m.Value);
        return Known(ref _knownPattern, _known.Keys, text);
    }

    /// <summary>Identifiant public : seul le nom d'une organisation ou d'un domaine y serait déplacé.</summary>
    public string ScrubOrganizations(string text) => Known(ref _organizationPattern, _organizations, text);

    private string Known(ref Regex? pattern, IEnumerable<string> names, string text)
    {
        pattern ??= new Regex(
            names.Any() ? $@"(?<![\p{{L}}\p{{Nd}}])(?:{string.Join('|', names.OrderByDescending(n => n.Length).Select(Regex.Escape))})(?![\p{{L}}\p{{Nd}}])" : "(?!)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return pattern.Replace(text, m => _known[m.Value]);
    }

    private string Remember(string replacement, string? original, bool isOrganization = false, bool withWords = false)
    {
        _produced.Add(replacement);
        if (original is null || _knownPattern is not null)
        {
            return replacement;
        }

        Add(original, replacement);
        if (withWords)
        {
            // « Contoso » dans un chemin, quand le nom complet est « Contoso France SAS ».
            var compact = replacement.Replace(" ", string.Empty, StringComparison.Ordinal);
            Add(original.Replace(" ", string.Empty, StringComparison.Ordinal), compact);
            foreach (var word in original.Split([' ', '-', '_', '.', ',', '\''], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 5))
            {
                Add(word, compact);
            }
        }

        return replacement;

        void Add(string name, string by)
        {
            if (name.Length >= 3 && !WellKnown.Contains(name) && !_produced.Contains(name) && !name.All(char.IsDigit))
            {
                _known.TryAdd(name, by);
                if (isOrganization)
                {
                    _organizations.Add(name);
                }
            }
        }
    }

    private string Name(string family, string separator, string value)
    {
        if (_produced.Contains(value))
        {
            return value;
        }

        if (!_names.TryGetValue((family, value.ToUpperInvariant()), out var name))
        {
            _names[(family, value.ToUpperInvariant())] = name = family + separator + (_counts[family] = _counts.GetValueOrDefault(family) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }

    /// <summary>Le modèle garde ses parties variables : <c>CONTOSO-%SERIAL%</c> donne <c>PC-%SERIAL%</c>.</summary>
    private string Computer(string text, bool isLinux)
    {
        if (_produced.Contains(text) || text == "*")
        {
            return text;
        }

        var variables = Variable().Matches(text);
        if (variables.Count == 0)
        {
            return Remember(Name(isLinux ? "poste" : "PC-", string.Empty, text), text);
        }

        var first = variables[0].Index;
        if (first >= 2)
        {
            Remember("PC-", text[..first].TrimEnd('-', '_'));
        }

        return (first == 0 ? string.Empty : "PC-") + string.Join('-', variables.Select(v => v.Value));
    }

    private string Account(string text)
    {
        if (text.Contains('\\', StringComparison.Ordinal))
        {
            var parts = text.Split('\\', 2);
            return (parts[0] is "." or "" || parts[0].StartsWith('%') ? parts[0] : Domain(parts[0])) + "\\" + Account(parts[1]);
        }

        if (text.Contains('@', StringComparison.Ordinal))
        {
            var parts = text.Split('@', 2);
            return Account(parts[0]) + "@" + (parts[1].Contains('.', StringComparison.Ordinal) ? Domain(parts[1]) : Host(parts[1]));
        }

        // « %groupe » désigne un groupe dans une règle de Linux.
        if (text.StartsWith('%') || text.StartsWith('@'))
        {
            return text[..1] + Account(text[1..]);
        }

        return WellKnown.Contains(text) || text is "*" or "" || text.StartsWith("S-1-", StringComparison.Ordinal) ? text : Remember(Name("compte", string.Empty, text), text);
    }

    private string Email(string text)
    {
        var parts = text.Split('@', 2);
        return Account(parts[0]) + "@" + (parts.Length == 2 ? Domain(parts[1]) : "exemple.test");
    }

    private string Domain(string text)
    {
        if (WellKnown.Contains(text) || _produced.Contains(text))
        {
            return text;
        }

        var label = text.Split('.')[0];
        var number = Name("domaine", string.Empty, label.TrimStart('~', '*'));
        var isFull = text.Contains('.', StringComparison.Ordinal);
        var replacement = isFull ? number + ".test" : number.ToUpperInvariant();
        if (isFull && text == text.ToUpperInvariant())
        {
            replacement = replacement.ToUpperInvariant();
        }

        _produced.Add(number);
        Remember(replacement, text, isOrganization: true);
        if (isFull && label.Length >= 4)
        {
            Remember(number, label, isOrganization: true);
        }

        return replacement;
    }

    /// <summary><c>OU=Compta,DC=contoso,DC=local</c> : même forme, autres noms.</summary>
    private string Unit(string text)
    {
        var domain = DomainComponents().Matches(text).Select(m => m.Groups[1].Value).ToList();
        var replaced = domain.Count > 0 ? Domain(string.Join('.', domain)) : null;
        var others = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("DC=", StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Split('=', 2) is [var type, var name] ? type + "=" + (WellKnown.Contains(name) ? name : Remember(Name("unite", string.Empty, name), name)) : Remember(Name("unite", string.Empty, p), p));
        return string.Join(',', others.Concat(replaced is null ? [] : replaced.Split('.').Select(l => "DC=" + l)));
    }

    /// <summary>Fichier ou dossier : la forme (lecteur, partage, Linux, relatif) et l'extension restent.</summary>
    private string LocalPath(string text, bool isLinux)
    {
        if (text.Contains("://", StringComparison.Ordinal))
        {
            return Addresses(text);
        }

        if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase) || _produced.Contains(text))
        {
            return text;
        }

        // « {output}\Contoso.iso » : le jeton est la racine.
        if (FolderToken().Match(text) is { Success: true } token)
        {
            return token.Length == text.Length ? text : token.Value + LocalPath(text[token.Length..], isLinux);
        }

        var separator = text.Contains('\\', StringComparison.Ordinal) ? '\\' : text.Contains('/', StringComparison.Ordinal) ? '/' : isLinux ? '/' : '\\';
        var trimmed = text.TrimEnd('\\', '/');
        var file = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];

        // Une mise à jour de Windows se reconnaît à son nom de fichier.
        var extension = Extension().Match(file) is { Success: true } match ? match.Value.ToLowerInvariant() : string.Empty;
        var isShare = text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal);
        var name = UpdateFile().IsMatch(file) ? file : Name(extension.Length > 0 ? "fichier" : "dossier", string.Empty, text) + extension;
        string result;
        if (isShare)
        {
            var parts = trimmed.Split(separator, StringSplitOptions.RemoveEmptyEntries);
            result = $"{separator}{separator}{Host(parts[0])}";
            if (parts.Length > 1)
            {
                result += separator + Remember(Name("partage", string.Empty, parts[1]), null);
            }

            if (parts.Length > 2)
            {
                result += separator + name;
            }
        }
        else if (trimmed.Length <= 2 && trimmed.EndsWith(':'))
        {
            result = text;
        }
        else
        {
            var root = trimmed.Length > 2 && trimmed[1] == ':' ? $"{trimmed[0]}:{separator}Fichiers{separator}" : trimmed[0] is '/' ? "/fichiers/" : trimmed.Contains(separator, StringComparison.Ordinal) ? $"fichiers{separator}" : string.Empty;
            result = root + name;
        }

        _produced.Add(result);
        return result;
    }

    /// <summary>Un ou plusieurs serveurs, adresses, réseaux ou URL ; les séparateurs restent.</summary>
    private string Addresses(string text) => string.Concat(Separators().Split(text).Select((part, i) => i % 2 == 1 || part.Length == 0 ? part : Address(part)));

    private string Address(string text)
    {
        if (_produced.Contains(text) || text.StartsWith('<') || WellKnown.Contains(text) || text is "*")
        {
            return text;
        }

        var scheme = text.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0)
        {
            var rest = text[(scheme + 3)..];
            var end = rest.IndexOfAny(['/', '?', '#']);
            var authority = end < 0 ? rest : rest[..end];
            var path = end < 0 ? string.Empty : rest[end..];
            var at = authority.LastIndexOf('@');
            authority = authority[(at + 1)..];
            var host = HostAndPort(authority);
            return text[..(scheme + 3)] + host + (host == authority || path is "" or "/" ? path : path.TrimEnd('/') is "/fog" ? path : UrlPath(path));
        }

        // Partage NFS : « serveur:/dossier ».
        var share = text.IndexOf(":/", StringComparison.Ordinal);
        return share > 1 ? Host(text[..share]) + ":" + UrlPath(text[(share + 1)..]) : HostAndPort(text);
    }

    private string UrlPath(string path)
    {
        var file = path.TrimEnd('/')[(path.TrimEnd('/').LastIndexOf('/') + 1)..];
        var extension = Extension().Match(file) is { Success: true } match ? match.Value.ToLowerInvariant() : string.Empty;
        return "/" + (extension.Length > 0 ? Name("fichier", string.Empty, path) + extension : Name("dossier", string.Empty, path)) + (path.EndsWith('/') ? "/" : string.Empty);
    }

    private string HostAndPort(string text)
    {
        if (IpAddress(text) is { } address)
        {
            return address;
        }

        var match = HostPort().Match(text);
        return match.Success ? (IpAddress(match.Groups[1].Value) ?? Host(match.Groups[1].Value)) + match.Groups[2].Value : Host(text);
    }

    private string Host(string text)
    {
        if (IpAddress(text) is { } address)
        {
            return address;
        }

        if (_produced.Contains(text) || WellKnown.Contains(text) || PublicHosts.Any(h => text.Equals(h, StringComparison.OrdinalIgnoreCase) || text.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)))
        {
            return text;
        }

        if (text.StartsWith("*.", StringComparison.Ordinal) || text.StartsWith('.'))
        {
            var dot = text.IndexOf('.', StringComparison.Ordinal);
            return text[..(dot + 1)] + Domain(text[(dot + 1)..]);
        }

        var first = text.IndexOf('.', StringComparison.Ordinal);
        var isFull = first > 0 && first < text.Length - 1;
        var name = Name("serveur", string.Empty, isFull ? text[..first] : text);
        _produced.Add(name);
        var replacement = isFull ? name + "." + Domain(text[(first + 1)..]) : name;
        if (isFull)
        {
            Remember(name, text[..first]);
        }

        return Remember(replacement, text);
    }

    /// <summary>Adresse (avec masque ou plage) d'un réseau de documentation, qui garde ses deux derniers nombres ; null si ce n'en est pas une.</summary>
    private string? IpAddress(string text)
    {
        var range = text.IndexOf('-', StringComparison.Ordinal);
        if (range > 0 && IpAddress(text[..range]) is { } start && IpAddress(text[(range + 1)..]) is { } end)
        {
            return start + "-" + end;
        }

        var slash = text.IndexOf('/', StringComparison.Ordinal);
        var (plain, suffix) = slash < 0 ? (text, string.Empty) : (text[..slash], text[slash..]);
        plain = plain.Trim('[', ']');
        if (!IPAddress.TryParse(plain, out var address) || (address.AddressFamily == AddressFamily.InterNetwork && plain.Count(c => c == '.') != 3))
        {
            return null;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.Equals(IPAddress.IPv6Any) || plain.StartsWith("2001:db8:", StringComparison.OrdinalIgnoreCase)
                ? text
                : text.Replace(plain, Name("2001:db8::", string.Empty, plain), StringComparison.Ordinal);
        }

        if (bytes[0] is 0 or 127 or 255 || (bytes[0] == 169 && bytes[1] == 254) || bytes[0] >= 224 || PublicAddresses.Contains(plain) || (bytes[0] == 10 && bytes[1] >= 200))
        {
            return text;
        }

        var network = Name("réseau", string.Empty, $"{bytes[0]}.{bytes[1]}")["réseau".Length..];
        return $"10.{200 + (int.Parse(network, System.Globalization.CultureInfo.InvariantCulture) % 50)}.{bytes[2]}.{bytes[3]}{suffix}";
    }

    /// <summary>Disque ou partition de Linux : le nom du noyau, la règle de choix et le modèle restent, le numéro de série et l'UUID changent.</summary>
    private string Disk(string text)
    {
        text = DiskUuid().Replace(text, m => _produced.Contains(m.Value)
            ? m.Value
            : Remember("00000000-0000-0000-0000-" + Name("uuid", string.Empty, m.Value)["uuid".Length..].PadLeft(12, '0'), m.Value));
        var pattern = text.Contains("/by-id/", StringComparison.Ordinal) ? DiskIdentifier() : DiskSerial();
        return pattern.Replace(text, m => m.Value.StartsWith("0000", StringComparison.Ordinal) ? m.Value : Remember(Name("SERIE", string.Empty, m.Value), m.Value));
    }

    private string Mac(string text)
    {
        var digits = text.Where(char.IsAsciiHexDigit).Count();
        var separator = text.FirstOrDefault(c => c is ':' or '-' or '.');
        if (text.StartsWith("02", StringComparison.Ordinal) && _produced.Contains(text))
        {
            return text;
        }

        var number = int.Parse(Name("mac", string.Empty, new string(text.Where(char.IsAsciiHexDigit).ToArray()))[3..], System.Globalization.CultureInfo.InvariantCulture);
        var hex = digits <= 6 ? $"02{number:X4}" : $"02000000{number:X4}";
        var group = separator == '.' ? 4 : 2;
        var result = separator == default ? hex : string.Join(separator, hex.Chunk(group).Select(c => new string(c)));
        result = text.Any(char.IsAsciiLetterLower) ? result.ToLowerInvariant() : result;
        _produced.Add(result);
        return result;
    }

    [GeneratedRegex(@"\b[A-Z0-9]{5}(?:-[A-Z0-9]{5}){4}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProductKey();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b[a-zA-Z][a-zA-Z0-9+.-]*://[^\s""'<>|)]+", RegexOptions.CultureInvariant)]
    private static partial Regex Url();

    [GeneratedRegex(@"(?<start>^|[\s""'=(,;>])\\\\(?<host>[\w.-]+)\\(?<share>[\w$.-]+)", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Share();

    [GeneratedRegex(@"(?<start>\\Users\\|/home/)(?<name>[^\\/\s""'<>|%]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Profile();

    [GeneratedRegex(@"(?<![0-9A-Fa-f:-])[0-9A-Fa-f]{2}(?:([:-])[0-9A-Fa-f]{2})(?:\1[0-9A-Fa-f]{2}){4}(?![0-9A-Fa-f:-])", RegexOptions.CultureInvariant)]
    private static partial Regex MacPattern();

    [GeneratedRegex(@"(?<![\w.])(?:\d{1,3}\.){3}\d{1,3}(?:/\d{1,2})?(?![\w.])", RegexOptions.CultureInvariant)]
    private static partial Regex Ip();

    [GeneratedRegex(@"%[^%]+%|\{[^}]+\}|\*+|#+", RegexOptions.CultureInvariant)]
    private static partial Regex Variable();

    [GeneratedRegex(@"\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DiskUuid();

    /// <summary><c>/dev/disk/by-id/ata-Samsung_SSD_870_EVO_1TB_S64DNL0T123456-part1</c> : le numéro de série vient en dernier.</summary>
    [GeneratedRegex(@"[A-Za-z0-9]{6,}(?=\*?(?:-part\d+)?$)", RegexOptions.CultureInvariant)]
    private static partial Regex DiskIdentifier();

    /// <summary>Mot d'au moins dix signes dont quatre chiffres : un modèle en a rarement autant.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?=(?:[A-Za-z]*\d){4})[A-Za-z0-9]{10,}(?![A-Za-z0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex DiskSerial();

    [GeneratedRegex(@"^\{\w+\}[\\/]*", RegexOptions.CultureInvariant)]
    private static partial Regex FolderToken();

    [GeneratedRegex(@"DC=([^,]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DomainComponents();

    [GeneratedRegex(@"([,;\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    [GeneratedRegex(@"^(\[[0-9A-Fa-f:]+\]|[^:/]+)(:\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPort();

    [GeneratedRegex(@"(?:\.tar)?\.[A-Za-z0-9]{1,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex Extension();

    [GeneratedRegex(@"^[\w.-]*kb\d{6,7}[\w.-]*\.(?:msu|cab|exe|psf|wim)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UpdateFile();
}
