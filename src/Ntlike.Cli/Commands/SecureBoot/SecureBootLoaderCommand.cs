using System.ComponentModel;
using Ntlike.Core.Presets;
using Ntlike.Core.SecureBoot;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.SecureBoot;

/// <summary>Chargeur UEFI demandé sur la ligne de commande.</summary>
internal static class LoaderChoice
{
    public static IsoBootCertificate? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "auto" => IsoBootCertificate.Auto,
        "2011" => IsoBootCertificate.Pca2011,
        "2023" => IsoBootCertificate.UefiCa2023,
        "both" => IsoBootCertificate.Both,
        _ => null,
    };

    public static string Unknown(string? value) => $"Chargeur inconnu : « {value} ». Valeurs : auto, 2011, 2023, both.";
}

/// <summary>Change le chargeur UEFI d'une clé ou d'un dossier de support avec les fichiers de son boot.wim.</summary>
internal sealed class SecureBootLoaderCommand(IAnsiConsole console) : Command<SecureBootLoaderCommand.Settings>
{
    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<support>")]
        [Description("Clé USB ou dossier de support.")]
        public string Media { get; set; } = string.Empty;

        [CommandOption("--use <CHOIX>")]
        [Description("auto (2023 si boot.wim l'a), 2011, 2023 ou both (2023, et 2011 dans efi\\boot2011). Obligatoire.")]
        public string? Loader { get; set; }

        public override ValidationResult Validate() =>
            LoaderChoice.Parse(Loader) is null
                ? ValidationResult.Error(Loader is null ? "L'option --use est obligatoire : auto, 2011, 2023 ou both." : LoaderChoice.Unknown(Loader))
                : ValidationResult.Success();
    }

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var root = HostPaths.ToAbsolute(settings.Media);
        var changed = BootLoaderSwitch.Apply(root, LoaderChoice.Parse(settings.Loader)!.Value);
        console.WriteRawLine(changed.Count == 0 ? "Rien à changer." : string.Join(Environment.NewLine, changed));
        foreach (var row in new BootAuditor().ReadPath(root, cancellationToken).Rows.Where(r => r.IsEntry))
        {
            console.WriteRawLine($"{row.Place}/{row.Names} : {row.File.SignedBy}");
        }

        return ExitCodes.Success;
    }
}
