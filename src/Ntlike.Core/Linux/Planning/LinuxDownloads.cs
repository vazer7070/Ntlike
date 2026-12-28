using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Execution;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Planning;
using Ntlike.Core.PostSetup.Embedding;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Fichiers https qu'un plan télécharge avant d'ouvrir l'image ; une même adresse n'est téléchargée qu'une fois.</summary>
public sealed class LinuxDownloads(PlanContext context)
{
    private readonly List<SoftwareDownload> _items = [];

    public IReadOnlyList<SoftwareDownload> Items => _items;

    /// <summary>Demande un fichier et rend le chemin de l'ordinateur où il sera, à donner à une <see cref="LinuxInput"/>.</summary>
    /// <param name="name">Nom montré.</param>
    /// <param name="address">Adresse http ou https.</param>
    /// <param name="sha256">Empreinte attendue : le fichier est alors gardé d'une construction à l'autre ; null = téléchargé à chaque fois.</param>
    public string Add(string name, string address, string? sha256 = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(address);
        var uri = new Uri(address);
        var download = SoftwareDownloads.ForUrl(
            context, new SoftwareItem { Name = name }, _items.Count, name, address, uri.GetLeftPart(UriPartial.Path), FileName(address), string.IsNullOrWhiteSpace(sha256) ? null : sha256.Trim());
        if (_items.All(d => d.Directory != download.Directory))
        {
            _items.Add(download);
        }

        return WinPath.Combine(download.Directory, download.FileName!);
    }

    /// <summary>Nom de fichier d'une adresse (<c>https://x/y/outil.deb?v=2</c> → <c>outil.deb</c>).</summary>
    public static string FileName(string address)
    {
        var name = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.Segments[^1].Trim('/')) : address[(address.LastIndexOfAny(['/', '\\']) + 1)..];
        return SafeFileName.From(name, "fichier");
    }

    internal IEnumerable<PlanStep> Steps() => _items.Select(d => new PlanStep
    {
        Id = context.StepId("linux-download"),
        Title = $"Téléchargement de {d.Name}",
        Phase = PlanPhase.Prepare,
        IsLongRunning = true,
        Actions = [new LinuxDownloadAction(d, context.Timestamp.ToUniversalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture))],
    });
}

/// <summary>Télécharge un fichier dans l'espace de travail, avec <see cref="SoftwareDownloader"/>.</summary>
public sealed record LinuxDownloadAction(SoftwareDownload Download, string BuildStamp) : HostedAction
{
    public override string Summary => $"Récupérer « {Download.Name} »";

    public override IReadOnlyList<string> Details => [Download.Origin, "Dossier : " + Download.Directory];

    public override string? Command => null;

    public override bool HasChecks => false;

    public override IEnumerable<string?> Definition => [.. base.Definition, .. Download.Definition];

    /// <summary>Fichier obtenu.</summary>
    public string Path => WinPath.Combine(Download.Directory, Download.FileName!);

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken) =>
        new DownloadSoftwareAction(Download, BuildStamp).RunAsync(context, cancellationToken);

    /// <summary>Le même téléchargement en bash.</summary>
    internal string Bash => $"ntl_fetch {LinuxShell.Quote(Download.Url)} {LinuxShell.HostPath(Path)} {LinuxShell.Quote(Download.Sha256?.ToLowerInvariant())}";
}
