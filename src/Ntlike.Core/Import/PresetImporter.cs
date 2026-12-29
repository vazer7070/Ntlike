using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Import;

/// <summary>Reconnaît un fichier à son contenu, jamais à son nom, et lit ce qu'il apporte.</summary>
public static class PresetImporter
{
    /// <summary>Taille maximale d'un fichier importé (32 Mio).</summary>
    public const int MaximumSize = 32 * 1024 * 1024;

    /// <summary>Lit un fichier ou un dossier de mises à jour.</summary>
    /// <exception cref="ImportException">Contenu non reconnu ou illisible ; le message est montré tel quel.</exception>
    /// <exception cref="IOException">Lecture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    public static PresetImport Read(string path, PresetImportOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Directory.Exists(path))
        {
            return UpdateFolderReader.Read(path);
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException($"Fichier introuvable : {path}", path);
        }

        if (info.Length > MaximumSize)
        {
            throw new ImportException($"Fichier trop gros pour être un réglage : {info.Length / 1024 / 1024} Mio, au plus {MaximumSize / 1024 / 1024}.");
        }

        return Read(File.ReadAllBytes(path), path, options);
    }

    /// <summary>Lit un contenu.</summary>
    /// <param name="content">Octets du fichier.</param>
    /// <param name="source">Nom du fichier, pour l'affichage et les fichiers voisins.</param>
    /// <param name="options">Réglages.</param>
    /// <exception cref="ImportException">Contenu non reconnu ou illisible.</exception>
    public static PresetImport Read(byte[] content, string source, PresetImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(source);
        options ??= new PresetImportOptions();
        var text = ImportText.Decode(content);
        var kind = Recognize(text) ?? throw new ImportException($"Contenu non reconnu : {Path.GetFileName(source)}.");
        try
        {
            return kind switch
            {
                PresetImportKind.Preset => ReadPreset(text, source),
                PresetImportKind.AnswerFile => ReadAnswerFile(text, source, options),
                PresetImportKind.NtlitePreset => NtlitePresetReader.Read(text, source, options),
                PresetImportKind.DeploymentToolkit => DeploymentToolkitReader.Read(text, source, options),
                PresetImportKind.RegistryFile => ReadRegistryFile(text, source),
                PresetImportKind.WingetExport => SoftwareListReader.ReadWinget(text, source),
                _ => SoftwareListReader.ReadChocolatey(text, source),
            };
        }
        catch (Exception ex) when (ex is XmlException or JsonException or PresetFormatException or InvalidOperationException or ArgumentException)
        {
            throw new ImportException($"{PresetImport.Label(kind)} illisible : {ex.Message}", ex);
        }
    }

    /// <summary>Nature d'un fichier ; null s'il ne se lit pas ou si aucun import ne le lit.</summary>
    public static PresetImportKind? RecognizeFile(string path)
    {
        try
        {
            return new FileInfo(path) is { Exists: true, Length: <= MaximumSize } ? Recognize(ImportText.Decode(File.ReadAllBytes(path))) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ImportException)
        {
            return null;
        }
    }

    /// <summary>Nature d'un texte ; null si aucun import ne le lit.</summary>
    public static PresetImportKind? Recognize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (start.StartsWith('<'))
        {
            return RecognizeXml(start);
        }

        if (start.StartsWith('{') || start.StartsWith("//", StringComparison.Ordinal) || start.StartsWith("/*", StringComparison.Ordinal))
        {
            return RecognizeJson(start);
        }

        if (start.StartsWith("Windows Registry Editor", StringComparison.OrdinalIgnoreCase) || start.StartsWith("REGEDIT4", StringComparison.OrdinalIgnoreCase))
        {
            return PresetImportKind.RegistryFile;
        }

        return DeploymentToolkitReader.IsRules(text) ? PresetImportKind.DeploymentToolkit : null;
    }

    private static PresetImportKind? RecognizeXml(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), ImportXml.Settings);
            if (reader.MoveToContent() != XmlNodeType.Element)
            {
                return null;
            }

            return reader.NamespaceURI == Unattend.UnattendXml.Ns.NamespaceName ? PresetImportKind.AnswerFile
                : reader.NamespaceURI.StartsWith(NtlitePresetReader.Namespace, StringComparison.OrdinalIgnoreCase) ? PresetImportKind.NtlitePreset
                : reader.LocalName == "packages" && reader.NamespaceURI.Length == 0 ? PresetImportKind.ChocolateyPackages
                : null;
        }
        catch (XmlException)
        {
            // Le début suffit à dire ce que le fichier voulait être : l'erreur de syntaxe sera donnée à la lecture.
            return text.Contains(Unattend.UnattendXml.Ns.NamespaceName, StringComparison.Ordinal) ? PresetImportKind.AnswerFile
                : text.Contains(NtlitePresetReader.Namespace, StringComparison.OrdinalIgnoreCase) ? PresetImportKind.NtlitePreset
                : null;
        }
    }

    private static PresetImportKind? RecognizeJson(string text)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;

            // Un nom écrit deux fois ne se voit qu'à la première lecture des propriétés.
            _ = root?.Count;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return text.Contains("\"schemaVersion\"", StringComparison.Ordinal) ? PresetImportKind.Preset
                : text.Contains("\"Sources\"", StringComparison.OrdinalIgnoreCase) ? PresetImportKind.WingetExport
                : null;
        }

        if (root is null)
        {
            return null;
        }

        return root.Any(p => p.Key.Equals("Sources", StringComparison.OrdinalIgnoreCase) && p.Value is JsonArray) ? PresetImportKind.WingetExport
            : root.Any(p => PresetContract.FindProperty(PresetContract.PresetTypeInfo, p.Key) is not null) ? PresetImportKind.Preset
            : null;
    }

    private static PresetImport ReadPreset(string text, string source)
    {
        var loaded = PresetSerializer.Load(text);
        return new PresetImport(PresetImportKind.Preset, source, loaded.Preset)
        {
            Issues = loaded.Issues.Where(i => i.Severity >= Validation.IssueSeverity.Warning).ToList(),
        };
    }

    private static PresetImport ReadAnswerFile(string text, string source, PresetImportOptions options)
    {
        var read = AnswerFileReader.Read(text, new AnswerFileImportOptions { Secret = options.Secret });
        var preset = new Preset();
        read.ApplyTo(preset);
        return new PresetImport(PresetImportKind.AnswerFile, source, preset) { AnswerFile = read, Given = read.Given, Issues = read.Issues };
    }

    /// <summary>Un fichier <c>.reg</c> devient des opérations, modifiables une à une ; il n'est plus nécessaire ensuite.</summary>
    /// <summary>Ruche du profil par défaut, chargée sous ce nom par les outils qui préparent une image ; le vrai profil de SYSTEM est <c>.DEFAULT</c>.</summary>
    private const string LoadedDefaultProfile = @"HKEY_USERS\Default\";

    private static PresetImport ReadRegistryFile(string text, string source)
    {
        var parsed = RegFileParser.Parse(text);
        var preset = new Preset();
        var left = parsed.Diagnostics.Select(d => new NotImportedItem($"ligne {d.Line}", null, d.Message)).ToList();
        foreach (var operation in parsed.Operations)
        {
            if (operation.Key.StartsWith(LoadedDefaultProfile, StringComparison.OrdinalIgnoreCase))
            {
                operation.Key = @"HKEY_CURRENT_USER\" + operation.Key[LoadedDefaultProfile.Length..];
            }

            // Profil d'un compte, matériel… : une image ne les a pas.
            if (OfflineRegistryTranslator.TranslateKey(operation.Key) is { IsSupported: false } translation)
            {
                left.Add(new NotImportedItem(operation.Key, operation.Name, translation.Issue?.Message ?? "Clé absente d'une image."));
            }
            else
            {
                preset.Registry.Operations.Add(operation);
            }
        }

        return new PresetImport(PresetImportKind.RegistryFile, source, preset) { NotImported = left };
    }
}

/// <summary>Lecture d'un XML venu d'ailleurs : ni DTD, ni fichier externe.</summary>
internal static class ImportXml
{
    public static XmlReaderSettings Settings => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <exception cref="XmlException">XML mal formé.</exception>
    /// <exception cref="ImportException">Éléments trop emboîtés.</exception>
    public static XDocument Load(string text, XmlReaderSettings? settings = null)
    {
        settings ??= Settings;
        text = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!XmlDepth.IsAccepted(text, settings))
        {
            throw new ImportException($"XML trop emboîté : plus de {XmlDepth.Maximum} niveaux.");
        }

        using var reader = XmlReader.Create(new StringReader(text), settings);
        return XDocument.Load(reader);
    }
}
