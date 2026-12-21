using Ntlike.Core.Imaging;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

internal static class ExceptionHandler
{
    /// <summary>Affiche une erreur lisible (sans pile d'appels, sauf avec la variable NTLIKE_DEBUG=1).</summary>
    public static int Handle(Exception exception, ITypeResolver? resolver)
    {
        var debug = Environment.GetEnvironmentVariable("NTLIKE_DEBUG") == "1";
        switch (exception)
        {
            case CommandParseException or CommandRuntimeException when !debug:
                AnsiConsole.MarkupLineInterpolated($"[red]Erreur :[/] {exception.Message}");
                return ExitCodes.InvalidArguments;
            case OperationCanceledException:
                AnsiConsole.MarkupLine("[yellow]Opération annulée.[/]");
                return ExitCodes.Cancelled;
            case DismException dism when !debug:
                AnsiConsole.MarkupLineInterpolated($"[red]DISM a échoué[/] (code {dism.ExitCode}) : {dism.Message}");
                if (!string.IsNullOrWhiteSpace(dism.Explanation))
                {
                    AnsiConsole.MarkupLineInterpolated($"[grey]{dism.Explanation}[/]");
                }

                return ExitCodes.ExecutionFailed;
            case SecretResolutionException secret when !debug:
                AnsiConsole.MarkupLineInterpolated($"[red]Secret indisponible :[/] {secret.Message}");
                return ExitCodes.Error;
            default:
                if (debug)
                {
                    AnsiConsole.WriteException(exception);
                }
                else
                {
                    AnsiConsole.MarkupLineInterpolated($"[red]Erreur :[/] {exception.Message}");
                }

                return ExitCodes.Error;
        }
    }
}
