namespace Ntlike.Core.Presets;

public static partial class PresetValidator
{
    private static readonly BuildStage[] StagesWithoutImage = [BuildStage.BeforeBuild, BuildStage.SourceReady, BuildStage.MediaReady, BuildStage.AfterBuild];

    private sealed partial class Checker
    {
        /// <summary>Commandes libres (<c>commands</c>).</summary>
        private void CheckCommands()
        {
            foreach (var (i, command) in Items(P.Commands))
            {
                if (!command.Enabled)
                {
                    continue;
                }

                var path = Index("commands", i);
                var name = Brief(Has(command.Name) ? command.Name : $"Commande {Number(i + 1)}");
                var inline = Has(command.Content);
                if (!inline && !Has(command.Path))
                {
                    Error("NTL-CMD-101", path, $"Commande vide : {name}");
                    continue;
                }

                if (inline && Has(command.Path))
                {
                    Warning("NTL-CMD-102", path + ".path", $"{name} : le fichier est ignoré, le contenu en ligne est exécuté.");
                }

                var used = new[] { inline ? command.Content : command.Path, command.Arguments };
                if (StagesWithoutImage.Contains(command.Stage) && used.Any(v => v?.Contains("{mount}", StringComparison.OrdinalIgnoreCase) == true))
                {
                    Error("NTL-CMD-103", path + ".stage", $"{name} utilise {{mount}} alors qu'aucune image n'est montée.");
                }

                if (P.System == PresetSystem.Linux && command.Stage is not (BuildStage.BeforeBuild or BuildStage.AfterBuild))
                {
                    WarningDetailed(
                        "NTL-CMD-104", path + ".stage", $"{name} ne s'exécutera pas : moment propre aux images Windows.", "Page « Scripts » pour agir dans l'image.");
                }

                var reached = P.System == PresetSystem.Linux || command.Stage switch
                {
                    BuildStage.WinREMounted => ProcessesWinRE,
                    BuildStage.WinPEMounted => ProcessesBootWinPE,
                    BuildStage.SetupMounted => ProcessesBootSetup,
                    _ => true,
                };
                if (!reached)
                {
                    WarningDetailed(
                        "NTL-CMD-104",
                        path + ".stage",
                        $"{name} ne s'exécutera pas : cette image n'est pas traitée.",
                        "Page « Images de démarrage ».");
                }

                if (command.TimeoutMinutes < 0)
                {
                    Error("NTL-CMD-105", path + ".timeoutMinutes", $"{name} : délai négatif (0 = illimité).");
                }

                if (command.SuccessExitCodes is { Count: 0 })
                {
                    Warning("NTL-CMD-106", path + ".successExitCodes", $"{name} : aucun code de succès indiqué, 0 est utilisé.");
                }
            }
        }
    }
}
