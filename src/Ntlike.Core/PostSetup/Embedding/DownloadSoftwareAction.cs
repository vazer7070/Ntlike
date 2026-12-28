using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>
/// Récupère un logiciel pendant la construction. <see cref="FileDownloader"/> et <see cref="IProcessRunner"/> viennent de
/// l'application s'ils y sont enregistrés.
/// </summary>
public sealed record DownloadSoftwareAction(SoftwareDownload Download, string BuildStamp) : HostedAction
{
    public override string Summary => $"Récupérer « {Download.Name} »";

    public override IReadOnlyList<string> Details => [Download.Origin, "Dossier : " + Download.Directory];

    public override string Command => "software download";

    public override string CommandOptions => string.Create(
        CultureInfo.InvariantCulture,
        $"--item {Download.Index + 1} --dir {CommandLine.QuoteAlways(Download.Directory)}")
        + (Download.Architecture == ImageArchitecture.Unknown ? string.Empty : " --architecture " + ImageArchitectures.Tag(Download.Architecture));

    public override IEnumerable<string?> Definition => [.. base.Definition, .. Download.Definition];

    public override async Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.GetService<FileDownloader>() is { } files)
        {
            await RunAsync(files).ConfigureAwait(false);
            return;
        }

        using var client = DownloadHttp.CreateClient();
        await RunAsync(new FileDownloader(client)).ConfigureAwait(false);

        Task RunAsync(FileDownloader downloader) =>
            new SoftwareDownloader(downloader, context.Processes).DownloadAsync(Download, BuildStamp, context.Report, context.ReportProgress, cancellationToken);
    }
}
