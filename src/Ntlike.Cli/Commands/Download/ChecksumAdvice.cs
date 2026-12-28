using Ntlike.Core.Downloads;

namespace Ntlike.Cli.Commands.Download;

/// <summary>Propose <c>--sha256</c> quand la reprise demande une empreinte, dans les commandes qui ont cette option.</summary>
internal static class ChecksumAdvice
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (DownloadException ex) when (ex.Kind == DownloadErrorKind.VersionUnknown)
        {
            throw new CliException(ExitCodes.RemoteServiceFailed, ex.Message, "Ajoutez --sha256 <EMPREINTE>.", ex);
        }
    }
}
