using System.ComponentModel;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

/// <summary>
/// Options communes aux commandes qui construisent un plan (aperçu, exécution, export de script) : preset, source,
/// éditions et espace de travail.
/// </summary>
public class BuildSettings : CommandSettings
{
    [CommandArgument(0, "<preset>")]
    [Description("Fichier preset (*.ntlike.json).")]
    public string PresetPath { get; set; } = string.Empty;

    [CommandOption("-s|--source <CHEMIN>")]
    [Description("Source à personnaliser : fichier .iso, dossier de support Windows extrait, ou fichier .wim/.esd/.swm.")]
    public string? Source { get; set; }

    [CommandOption("-i|--index <INDEX>")]
    [Description("Édition (index) à traiter ; option répétable. Par défaut : toutes les éditions connues de la source, sinon l'index 1.")]
    public int[] Indexes { get; set; } = [];

    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail (Media, Mount, Scratch, Temp, Logs, Output). Par défaut : C:\\NTLike.")]
    public string Workspace { get; set; } = @"C:\NTLike";

    [CommandOption("--in-place")]
    [Description("Pour un dossier de support : le modifier sur place au lieu de le copier dans l'espace de travail.")]
    public bool InPlace { get; set; }

    [CommandOption("--iso <CHEMIN>")]
    [Description("Chemin de l'ISO à créer (prioritaire sur le preset). Le jeton {output} désigne le dossier Output de l'espace de travail.")]
    public string? IsoOutput { get; set; }

    [CommandOption("--mounted <DOSSIER>")]
    [Description("Édition déjà montée dans ce dossier : le plan ne la monte ni ne la démonte (un seul index).")]
    public string? MountedDirectory { get; set; }

    [CommandOption("--preset-dir <DOSSIER>")]
    [Description("Dossier du preset sur l'ordinateur de construction (jeton {preset}), s'il diffère de celui du fichier : utile pour préparer un plan ou un script sur un autre ordinateur.")]
    public string? PresetDirectory { get; set; }

    /// <summary>Vrai si la commande exige <c>--source</c>.</summary>
    protected virtual bool SourceRequired => true;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(PresetPath))
        {
            return ValidationResult.Error("Indiquez le fichier preset.");
        }

        if (SourceRequired && string.IsNullOrWhiteSpace(Source))
        {
            return ValidationResult.Error("L'option --source est obligatoire (ISO, dossier de support ou fichier WIM/ESD/SWM).");
        }

        if (Indexes.Any(i => i < 1))
        {
            return ValidationResult.Error("Les index d'édition commencent à 1.");
        }

        if (MountedDirectory is not null && Indexes.Length > 1)
        {
            return ValidationResult.Error("--mounted ne permet de traiter qu'une seule édition.");
        }

        return string.IsNullOrWhiteSpace(Workspace)
            ? ValidationResult.Error("L'espace de travail (--workspace) ne peut pas être vide.")
            : ValidationResult.Success();
    }

    /// <summary>Demande de construction correspondant aux options.</summary>
    /// <param name="knownImages">Éditions lues dans la source (architecture, build), si disponibles.</param>
    /// <param name="presetDirectory">Dossier du preset (jeton <c>{preset}</c>) ; par défaut <see cref="PresetDirectory"/>, sinon celui de <see cref="PresetPath"/>.</param>
    public BuildRequest ToRequest(IReadOnlyList<WimImageInfo>? knownImages = null, string? presetDirectory = null) => new()
    {
        SourcePath = Source is null ? string.Empty : HostPaths.ToAbsolute(Source),
        Indexes = Indexes.Distinct().Order().ToList(),
        WorkspaceRoot = HostPaths.ToAbsolute(Workspace),
        CopySourceToWorkspace = !InPlace,
        ExistingMountDirectory = MountedDirectory is null ? null : HostPaths.ToAbsolute(MountedDirectory),
        KnownImages = knownImages?.ToList() ?? [],
        IsoOutputPath = IsoOutput is null ? null : HostPaths.ToAbsoluteOrToken(IsoOutput),
        PresetDirectory = presetDirectory ?? PresetDirectory ?? Path.GetDirectoryName(Path.GetFullPath(PresetPath)),
    };
}
