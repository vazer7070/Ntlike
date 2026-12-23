using System.ComponentModel;
using System.Globalization;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

/// <summary>
/// Options communes aux commandes qui planifient à partir d'un preset : preset, source, éditions, espace de travail et
/// dossier du preset sur l'ordinateur de construction.
/// </summary>
public abstract class PresetSourceSettings : CommandSettings
{
    [CommandArgument(0, "<preset>")]
    [Description("Fichier preset (*.ntlike.json).")]
    public string PresetPath { get; set; } = string.Empty;

    [CommandOption("-s|--source <CHEMIN>")]
    [Description("ISO, dossier de support, fichier WIM/ESD/SWM ou image Linux.")]
    public string? Source { get; set; }

    [CommandOption("-i|--index <INDEX>")]
    [Description("Édition à traiter ; répétable. Linux : numéro, identifiant ou nom de la variante. Par défaut : toutes.")]
    public string[] Editions { get; set; } = [];

    /// <summary>Numéros parmi <see cref="Editions"/>.</summary>
    public int[] Indexes
    {
        get => Editions.Where(e => int.TryParse(e, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)).Select(e => int.Parse(e, CultureInfo.InvariantCulture)).ToArray();
        set => Editions = value.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();
    }

    [CommandOption("-w|--workspace <DOSSIER>")]
    [Description("Espace de travail. Par défaut : C:\\NTLike, ou ~/NTLike pour une image Linux construite sous Linux.")]
    public string? Workspace { get; set; }

    [CommandOption("--preset-dir <DOSSIER>")]
    [Description("Dossier du preset sur l'ordinateur de construction (jeton {preset}).")]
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
            return ValidationResult.Error("L'option --source est obligatoire (ISO, dossier de support, fichier WIM/ESD/SWM ou image Linux).");
        }

        if (Indexes.Any(i => i < 1))
        {
            return ValidationResult.Error("Les index d'édition commencent à 1.");
        }

        return Workspace is not null && string.IsNullOrWhiteSpace(Workspace)
            ? ValidationResult.Error("L'espace de travail (--workspace) ne peut pas être vide.")
            : ValidationResult.Success();
    }

    /// <summary>Demande de construction correspondant aux options.</summary>
    /// <param name="knownImages">Éditions lues dans la source (architecture, build), si disponibles.</param>
    /// <param name="presetDirectory">Dossier du preset (jeton <c>{preset}</c>) ; par défaut <see cref="PresetDirectory"/>, sinon celui de <see cref="PresetPath"/>.</param>
    public virtual BuildRequest ToRequest(IReadOnlyList<WimImageInfo>? knownImages = null, string? presetDirectory = null) => new()
    {
        PresetFile = PresetDirectory is null ? HostPaths.ToAbsolute(PresetPath) : WinPath.Combine(PresetDirectory, Path.GetFileName(PresetPath)),
        SourcePath = Source is null ? string.Empty : HostPaths.ToAbsolute(Source),
        Indexes = Indexes.Distinct().Order().ToList(),
        WorkspaceRoot = HostPaths.Workspace(Workspace, null, isWindows: true),
        KnownImages = knownImages?.ToList() ?? [],
        PresetDirectory = presetDirectory ?? PresetDirectory ?? Path.GetDirectoryName(Path.GetFullPath(PresetPath)),
    };
}

/// <summary>Options des commandes qui construisent un plan complet (aperçu, exécution, export de script, contrôle).</summary>
public class BuildSettings : PresetSourceSettings, ILinuxHostOptions
{
    /// <summary><c>--linux-host</c>.</summary>
    [CommandOption("--linux-host <HOTE>")]
    [Description(LinuxHostTexts.Host)]
    public string? LinuxHost { get; set; }

    /// <summary><c>--linux-key</c>.</summary>
    [CommandOption("--linux-key <FICHIER>")]
    [Description(LinuxHostTexts.Key)]
    public string? LinuxKey { get; set; }

    /// <summary><c>--linux-host-key</c>.</summary>
    [CommandOption("--linux-host-key <EMPREINTE>")]
    [Description(LinuxHostTexts.HostKey)]
    public string? LinuxHostKey { get; set; }

    [CommandOption("--in-place")]
    [Description("Modifie le dossier de support sur place, sans le copier.")]
    public bool InPlace { get; set; }

    [CommandOption("--iso <CHEMIN>")]
    [Description("ISO à créer. {output} : dossier Output de l'espace de travail.")]
    public string? IsoOutput { get; set; }

    [CommandOption("--mounted <DOSSIER>")]
    [Description("Édition déjà montée dans ce dossier (un seul index).")]
    public string? MountedDirectory { get; set; }

    [CommandOption("--no-online-updates")]
    [Description("Ignore updates.online : aucune mise à jour n'est cherchée ni téléchargée.")]
    public bool NoOnlineUpdates { get; set; }

    /// <summary>Accès au catalogue des mises à jour ; null avec <c>--no-online-updates</c>.</summary>
    internal OnlineUpdateMode? OnlineUpdates(OnlineUpdateMode mode) => NoOnlineUpdates ? null : mode;

    [CommandOption("--winre-per-edition")]
    [Description("Traite winre.wim dans chaque édition au lieu de copier celui de la première.")]
    public bool WinREPerEdition { get; set; }

    public override ValidationResult Validate() => base.Validate() is { Successful: false } error
        ? error
        : MountedDirectory is not null && Editions.Length > 1
            ? ValidationResult.Error("--mounted ne permet de traiter qu'une seule édition.")
            : ValidationResult.Success();

    /// <inheritdoc />
    public override BuildRequest ToRequest(IReadOnlyList<WimImageInfo>? knownImages = null, string? presetDirectory = null)
    {
        var request = base.ToRequest(knownImages, presetDirectory);
        request.CopySourceToWorkspace = !InPlace;
        request.ServiceWinREPerEdition = WinREPerEdition;
        request.ExistingMountDirectory = MountedDirectory is null ? null : HostPaths.ToAbsolute(MountedDirectory);
        request.IsoOutputPath = IsoOutput is null ? null : HostPaths.ToAbsoluteOrToken(IsoOutput);
        return request;
    }
}
