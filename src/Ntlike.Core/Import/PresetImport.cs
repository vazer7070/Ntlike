using Ntlike.Core.Execution;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Import;

/// <summary>Nature de ce qui est importé, reconnue au contenu.</summary>
public enum PresetImportKind
{
    /// <summary>Preset de NTLike.</summary>
    Preset,

    /// <summary>Fichier de réponses de Windows, quel que soit son générateur.</summary>
    AnswerFile,

    /// <summary>Preset de NTLite.</summary>
    NtlitePreset,

    /// <summary><c>CustomSettings.ini</c> ou <c>BootStrap.ini</c> de Microsoft Deployment Toolkit.</summary>
    DeploymentToolkit,

    /// <summary>Fichier <c>.reg</c>.</summary>
    RegistryFile,

    /// <summary>Liste de <c>winget export</c>.</summary>
    WingetExport,

    /// <summary>Liste <c>packages.config</c> de Chocolatey.</summary>
    ChocolateyPackages,

    /// <summary>Dossier de mises à jour téléchargées, WSUS Offline Update par exemple.</summary>
    UpdateFolder,

    /// <summary>Ordinateur sur lequel NTLike tourne.</summary>
    ThisComputer,

    /// <summary>Image Windows montée.</summary>
    MountedImage,
}

/// <summary>Élément d'un fichier qui n'a pas été repris.</summary>
/// <param name="Path">Emplacement dans le fichier.</param>
/// <param name="Value">Valeur ; un secret est masqué ; null si l'élément n'en a pas.</param>
/// <param name="Reason">Pourquoi, en une phrase.</param>
public sealed record NotImportedItem(string Path, string? Value, string Reason)
{
    /// <summary>Un nom qui finit ainsi porte un secret, comme ceux de <see cref="SecretMasker.IsSensitiveName"/>.</summary>
    private static readonly string[] SecretEndings = ["PIN", "Key"];

    public override string ToString() => $"{Path}{(string.IsNullOrEmpty(Value) ? string.Empty : $" = {Value}")} : {Reason}";

    /// <summary>Même élément, sans les secrets que sa valeur contient ou que son nom annonce.</summary>
    internal NotImportedItem Masked() => string.IsNullOrEmpty(Value) ? this : this with
    {
        Value = Path.Split(['/', '[', ']', ' ']).Any(n => SecretMasker.IsSensitiveName(n) || SecretEndings.Any(e => n.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            ? PresetComparison.Hidden
            : SecretMasker.Default.Apply(Value),
    };
}

/// <summary>
/// Ce qu'un fichier apporte, avant d'être repris : un preset qui ne contient que lui, et la liste de ce qui n'a pas d'équivalent.
/// Rien n'est appliqué tant que <see cref="PresetMerger"/> n'est pas appelé.
/// </summary>
public sealed class PresetImport
{
    internal PresetImport(PresetImportKind kind, string source, Preset preset)
    {
        Kind = kind;
        Source = source;
        Preset = preset;
    }

    public PresetImportKind Kind { get; }

    /// <summary>Fichier ou dossier lu.</summary>
    public string Source { get; }

    /// <summary>Réglages lus, sur un preset vide.</summary>
    public Preset Preset { get; }

    /// <summary>
    /// Réglages que la source donne elle-même : ils comptent, même égaux à ceux d'un preset neuf. Les autres valeurs égales à celles
    /// d'un preset neuf ne disent rien.
    /// </summary>
    public IReadOnlyCollection<string> Given { get; internal init; } = [];

    /// <summary>Parties du preset que le fichier remplit.</summary>
    public IReadOnlyList<PresetPart> Parts => field ??= PresetParts.Filled(Preset, Given);

    /// <summary>Ce qui n'a pas d'équivalent ; aucun secret n'y est lisible.</summary>
    public IReadOnlyList<NotImportedItem> NotImported
    {
        get;
        internal init => field = value.Select(i => i.Masked()).ToList();
    } = [];

    /// <summary>Remarques, à montrer avant de reprendre quoi que ce soit.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; internal init; } = [];

    /// <summary>Fichier de réponses lu, avec ses différences ; null pour les autres natures.</summary>
    public AnswerFileImport? AnswerFile { get; internal init; }

    /// <summary>
    /// Mode proposé pour une partie : un fichier de réponses est un tout, ses parties remplacent ; ailleurs, l'import complète.
    /// </summary>
    public PresetMergeMode DefaultMode(string part) =>
        Kind == PresetImportKind.AnswerFile && PresetParts.Of(part).Id is "unattend" or "domain" ? PresetMergeMode.Replace : PresetMergeMode.Complete;

    /// <summary>Même import, avec d'autres éléments non repris.</summary>
    public PresetImport With(IReadOnlyList<NotImportedItem> notImported) =>
        new(Kind, Source, Preset) { Given = Given, NotImported = [.. NotImported, .. notImported], Issues = Issues, AnswerFile = AnswerFile };

    /// <summary>Même import, dont les fichiers restent ceux du preset lu quand il est repris dans un autre dossier.</summary>
    /// <param name="folder">Dossier du preset d'arrivée ; null s'il n'est pas encore connu.</param>
    public PresetImport Into(string? folder)
    {
        if (Kind != PresetImportKind.Preset || Path.GetDirectoryName(Source) is not { Length: > 0 } from || PresetFolder.Keep(Preset, from, folder) is var preset && ReferenceEquals(preset, Preset))
        {
            return this;
        }

        return new(Kind, Source, preset) { Given = Given, NotImported = NotImported, Issues = Issues, AnswerFile = AnswerFile };
    }

    /// <summary>Nom affiché d'une nature.</summary>
    public static string Label(PresetImportKind kind) => kind switch
    {
        PresetImportKind.Preset => "Preset NTLike",
        PresetImportKind.AnswerFile => "Fichier de réponses",
        PresetImportKind.NtlitePreset => "Preset NTLite",
        PresetImportKind.DeploymentToolkit => "Règles MDT",
        PresetImportKind.RegistryFile => "Fichier du registre",
        PresetImportKind.WingetExport => "Liste winget",
        PresetImportKind.ChocolateyPackages => "Liste Chocolatey",
        PresetImportKind.UpdateFolder => "Dossier de mises à jour",
        PresetImportKind.ThisComputer => "Cet ordinateur",
        _ => "Image montée",
    };
}

/// <summary>Réglages d'un import.</summary>
public sealed class PresetImportOptions
{
    /// <summary>Forme donnée aux mots de passe lus ; en clair par défaut, à chiffrer quand l'ordinateur le permet.</summary>
    public Func<string, SecretValue> Secret { get; init; } = SecretValue.FromPlain;
}
