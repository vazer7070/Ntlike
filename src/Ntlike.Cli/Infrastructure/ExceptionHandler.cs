using System.Globalization;
using System.Net.Http;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Imaging;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli;

/// <summary>Traduit les exceptions en messages lisibles (sortie d'erreur) et en codes de sortie.</summary>
internal static class ExceptionHandler
{
    /// <summary>Variable d'environnement qui ajoute la pile d'appels aux messages d'erreur (valeur « 1 »).</summary>
    public const string DebugVariable = "NTLIKE_DEBUG";

    /// <summary>Affiche une erreur lisible (sans pile d'appels, sauf avec la variable NTLIKE_DEBUG=1).</summary>
    /// <param name="exception">Erreur.</param>
    /// <param name="resolver">Services de l'application ; null pour une erreur d'analyse des arguments.</param>
    /// <param name="fallback">Console utilisée quand les services ne sont pas disponibles ; sortie d'erreur du processus par défaut.</param>
    public static int Handle(Exception exception, ITypeResolver? resolver, ErrorConsole? fallback = null) =>
        Handle(exception, FindErrorConsole(resolver, fallback), Environment.GetEnvironmentVariable(DebugVariable) == "1");

    /// <summary>Affiche une erreur sur <paramref name="console"/> et retourne le code de sortie correspondant.</summary>
    internal static int Handle(Exception exception, IAnsiConsole console, bool debug)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(console);
        var (exitCode, label, message, advice) = Describe(exception);
        if (exitCode == ExitCodes.Cancelled)
        {
            console.WriteMarkupLine($"[yellow]{message}[/]");
        }
        else
        {
            console.WriteMarkupLine($"[red]{label} :[/] {message}");
        }

        if (!string.IsNullOrWhiteSpace(advice))
        {
            console.WriteNote(advice);
        }

        if (debug)
        {
            console.WriteRawLine(exception.ToString());
        }

        return exitCode;
    }

    /// <summary>Code de sortie, libellé, message et conseil correspondant à une exception.</summary>
    internal static (int ExitCode, string Label, string Message, string? Advice) Describe(Exception exception) => exception switch
    {
        CliException cli => (cli.ExitCode, "Erreur", cli.Message, cli.Advice),
        Core.Trials.TrialHostException trial => (ExitCodes.ExecutionFailed, "Erreur", trial.Message, trial.Detail),
        CommandRuntimeException runtime => (ExitCodes.InvalidArguments, "Erreur", ParserMessages.Translate(runtime.Message), ParserMessages.HelpHint),
        CommandAppException app => (ExitCodes.InvalidArguments, "Erreur", ParserMessages.Translate(app.Message), ParserMessages.HelpHint),
        OperationCanceledException { InnerException: TimeoutException } => (ExitCodes.RemoteServiceFailed, "Délai dépassé", "le serveur n'a pas répondu à temps.", null),
        OperationCanceledException => (ExitCodes.Cancelled, "Annulation", "Opération annulée.", null),
        DismException dism => (ExitCodes.ExecutionFailed, $"DISM a échoué ({dism.ErrorCode ?? "code " + dism.ExitCode.ToString(CultureInfo.InvariantCulture)})", dism.Message, dism.Explanation),
        PresetFormatException format => (ExitCodes.ValidationFailed, $"Preset illisible ({format.Code})", format.Message, null),
        SecretResolutionException secret => (ExitCodes.ValidationFailed, "Secret indisponible", secret.Message, null),
        FogApiException fog => (ExitCodes.RemoteServiceFailed, "Serveur FOG", fog.Message, null),
        FogPreconditionException precondition => (ExitCodes.RemoteServiceFailed, "Serveur FOG", precondition.Message, null),
        FogServerShellException shell => (ExitCodes.RemoteServiceFailed, "Serveur FOG", shell.Message, null),
        FogCertificateException certificate => (ExitCodes.RemoteServiceFailed, "Certificat du serveur FOG", certificate.Message, null),
        FogConnectionException connection => (ExitCodes.RemoteServiceFailed, "Connexion impossible", connection.Message, null),
        LinuxHostException linux => (LinuxExitCode(linux.State), "Système Linux", linux.Message, LinuxHostTrust.Advice(linux)),
        UpdateCatalogException catalog => (ExitCodes.RemoteServiceFailed, "Mises à jour", catalog.Message, catalog.Address),
        DownloadException download => (DownloadExitCode(download.Kind), "Erreur", download.Message, download.CanRetry ? "La même commande reprend." : null),
        HttpRequestException http => (ExitCodes.RemoteServiceFailed, "Connexion impossible", InnermostMessage(http), null),
        TimeoutException timeout => (ExitCodes.RemoteServiceFailed, "Délai dépassé", timeout.Message, null),
        UnauthorizedAccessException denied => (ExitCodes.Error, "Accès refusé", denied.Message, null),
        _ => (ExitCodes.Error, "Erreur", exception.Message, null),
    };

    /// <summary>Code de sortie d'un système Linux inutilisable.</summary>
    internal static int LinuxExitCode(LinuxHostState state) => state switch
    {
        LinuxHostState.RightsMissing => ExitCodes.NotElevated,
        LinuxHostState.WrongSystem => ExitCodes.WindowsRequired,
        LinuxHostState.RestartPending => ExitCodes.RestartRequired,
        LinuxHostState.SshNotConfigured or LinuxHostState.SshKeyUnknown => ExitCodes.InvalidArguments,
        LinuxHostState.SshUnreachable or LinuxHostState.SshKeyChanged or LinuxHostState.SshRefused => ExitCodes.RemoteServiceFailed,
        _ => ExitCodes.Error,
    };

    private static int DownloadExitCode(DownloadErrorKind kind) => kind switch
    {
        DownloadErrorKind.InvalidAddress or DownloadErrorKind.InvalidCatalog => ExitCodes.InvalidArguments,
        DownloadErrorKind.NotFound or DownloadErrorKind.Forbidden or DownloadErrorKind.ProxyAuthentication or DownloadErrorKind.Server
            or DownloadErrorKind.Network or DownloadErrorKind.ResumeNotSupported or DownloadErrorKind.VersionUnknown or DownloadErrorKind.ChecksumMismatch or DownloadErrorKind.SizeMismatch => ExitCodes.RemoteServiceFailed,
        DownloadErrorKind.Disk or DownloadErrorKind.DiskFull or DownloadErrorKind.InUse => ExitCodes.Error,
        _ => ExitCodes.ExecutionFailed,
    };

    /// <summary>Console d'erreur injectée ; à défaut (erreur survenue avant la création des services), la console de repli.</summary>
    private static IAnsiConsole FindErrorConsole(ITypeResolver? resolver, ErrorConsole? fallback)
    {
        try
        {
            if (resolver?.Resolve(typeof(ErrorConsole)) is ErrorConsole errors)
            {
                return errors.Console;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Conteneur inutilisable : la console de repli suffit.
        }

        return fallback?.Console ?? ConsoleFactory.CreateError();
    }

    private static string InnermostMessage(Exception exception)
    {
        var message = exception.Message;
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (!message.Contains(inner.Message, StringComparison.Ordinal))
            {
                message += " " + inner.Message;
            }
        }

        return message;
    }
}
