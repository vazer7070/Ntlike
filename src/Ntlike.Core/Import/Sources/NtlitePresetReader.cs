using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ntlike.Core.Components;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Updates;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Import;

/// <summary>
/// Preset de NTLite. Son format n'est pas documenté : n'est repris que ce qui porte un nom fixé par Windows (paquet, application,
/// capacité, fonctionnalité, réglage de fichier de réponses) ou désigne un fichier reconnaissable ; le reste est listé, jamais deviné.
/// Pour lire un élément de plus, ajouter une ligne à <see cref="Elements"/>.
/// </summary>
internal static partial class NtlitePresetReader
{
    /// <summary>Début de l'espace de noms de la racine.</summary>
    public const string Namespace = "urn:schemas-nliteos-com";

    private const string OwnName = "Nom propre à NTLite.";

    /// <summary>Lecture d'un élément : vrai s'il est repris.</summary>
    private delegate bool ElementReader(Preset preset, XElement element, Context context);

    /// <summary>Réglages de l'import, et remarques à montrer.</summary>
    private sealed record Context(PresetImportOptions Options)
    {
        public List<ValidationIssue> Issues { get; } = [];

        public List<string> Given { get; } = [];
    }

    /// <summary>Éléments lus : dernier nom du chemin (et, s'il compte, un parent), puis lecture. Le premier qui réussit l'emporte.</summary>
    private static readonly (string? Parent, string? Name, ElementReader Read)[] Elements =
    [
        (null, "unattend", AnswerFile),
        ("Packages", "File", File),
        ("Features", "Feature", Feature),
        (null, "c", RemovedComponent),
        (null, null, File),
    ];

    /// <summary>Description du fichier : rien à reprendre, rien à signaler.</summary>
    private static readonly string[] Information = ["AppInfo", "Date", "ImageInfo"];

    public static PresetImport Read(string text, string source, PresetImportOptions options)
    {
        var preset = new Preset();
        var missing = new List<NotImportedItem>();
        var context = new Context(options);
        Visit(ImportXml.Load(text).Root!);
        return new PresetImport(PresetImportKind.NtlitePreset, source, preset) { Given = context.Given, NotImported = missing, Issues = context.Issues };

        void Visit(XElement element)
        {
            foreach (var child in element.Elements().Where(e => !Information.Contains(e.Name.LocalName, StringComparer.Ordinal)))
            {
                if (TryRead(child))
                {
                    continue;
                }

                if (child.HasElements)
                {
                    Visit(child);
                }
                else if (child.Value.Trim().Length > 0 || child.HasAttributes)
                {
                    missing.Add(new NotImportedItem(PathOf(child), child.Value.Trim().Length > 0 ? child.Value.Trim() : null, OwnName));
                }
            }
        }

        bool TryRead(XElement element) => Elements.Any(e =>
            (e.Name is null || element.Name.LocalName == e.Name)
            && (e.Parent is null || element.Ancestors().Any(a => a.Name.LocalName == e.Parent))
            && e.Read(preset, element, context));
    }

    /// <summary>Réglages de fichier de réponses, dans l'espace de noms de Windows.</summary>
    private static bool AnswerFile(Preset preset, XElement element, Context context)
    {
        if (element.Name.Namespace != UnattendXml.Ns)
        {
            return false;
        }

        var read = AnswerFileReader.Read(element.ToString(), new AnswerFileImportOptions { Secret = context.Options.Secret });
        read.ApplyTo(preset);
        context.Issues.AddRange(read.Issues);
        context.Given.AddRange(read.Given);
        return true;
    }

    /// <summary>Fichier nommé par son chemin complet, rangé d'après son extension ; un programme demande des choix que le fichier ne dit pas.</summary>
    private static bool File(Preset preset, XElement element, Context context)
    {
        var path = element.Value.Trim();
        if (element.HasElements || path.Length < 4 || path.AsSpan().ContainsAny('\n', '"') || !(path[1] == ':' || path.StartsWith(@"\\", StringComparison.Ordinal)))
        {
            return false;
        }

        switch (Path.GetExtension(path[(path.LastIndexOf('\\') + 1)..]).ToLowerInvariant())
        {
            case ".msu" or ".cab":
                preset.Updates.Packages.Add(new UpdatePackage { Path = path });
                return true;
            case ".appx" or ".appxbundle" or ".msix" or ".msixbundle":
                preset.Features.AddAppx.Add(new AppxProvisioning { PackagePath = path });
                return true;
            case ".inf":
                preset.Drivers.Sources.Add(new DriverSource { Path = path });
                return true;
            case ".reg":
                preset.Registry.RegFiles.Add(path);
                return true;
            case ".exe" when UpdateClassifier.IsUpdateFile(path):
                preset.Updates.Packages.Add(new UpdatePackage { Path = path });
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Fonctionnalité de Windows, nommée comme par DISM, avec un état oui ou non. Le catalogue ne les a pas toutes : tout nom de cette
    /// forme est repris.
    /// </summary>
    private static bool Feature(Preset preset, XElement element, Context context)
    {
        var name = ((string?)element.Attribute("name"))?.Trim();
        if (name is null || !FeatureName().IsMatch(name) || !bool.TryParse(element.Value.Trim(), out var enabled))
        {
            return false;
        }

        (enabled ? preset.Features.EnableFeatures : preset.Components.DisableFeatures).Add(name);
        return true;
    }

    /// <summary>
    /// <c>&lt;c&gt;nom 'description'&lt;/c&gt;</c> : repris si le nom est celui d'une application du catalogue ou l'identité complète d'une
    /// capacité.
    /// </summary>
    private static bool RemovedComponent(Preset preset, XElement element, Context context)
    {
        var name = element.Value.Trim().Split(' ', '\'')[0];
        if (CapabilityIdentity().IsMatch(name))
        {
            preset.Components.RemoveCapabilities.Add(name);
            return true;
        }

        if (AppxCatalog.Default.FindByName(name) is not null && name.Contains('.', StringComparison.Ordinal))
        {
            preset.Components.RemoveAppx.Add(name);
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][\w.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FeatureName();

    /// <summary><c>nom~~~langue~version</c> : l'éditeur et l'architecture d'une capacité sont toujours vides, ceux d'un paquet jamais.</summary>
    [GeneratedRegex(@"^[\w.-]+~~~[\w-]*~\d+(?:\.\d+){3}$", RegexOptions.CultureInvariant)]
    private static partial Regex CapabilityIdentity();

    private static string PathOf(XElement element) => string.Join('/', element.AncestorsAndSelf().Reverse().Select(e =>
        e.Name.LocalName + ((string?)e.Attribute("name") is { Length: > 0 } name ? $"[{name}]" : string.Empty)));
}
