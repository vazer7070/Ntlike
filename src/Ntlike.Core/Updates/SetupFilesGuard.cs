using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Updates;

/// <summary>
/// Mise à jour dynamique du programme d'installation : ses fichiers ne remplacent, dans <c>sources</c> du support, que des versions plus anciennes.
/// </summary>
/// <param name="File">Mise à jour (.cab).</param>
/// <param name="Sources">Dossier <c>sources</c> du support.</param>
/// <param name="Temporary">Dossier où elle est extraite.</param>
internal sealed record SetupFilesGuard(UpdateFileInfo File, string Sources, string Temporary) : ActionGuard
{
    public override async Task<PlanAction?> PrepareAsync(PlanAction action, IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(context);
        if (action is not RunProcessAction expand || !System.IO.File.Exists(File.Path))
        {
            return action;
        }

        try
        {
            FileTree.Delete(Temporary);
            WorkspaceFolders.Create(Temporary);
            var result = await context.Processes.RunAsync(
                OperatingSystem.IsWindows()
                    ? new ProcessRequest(expand.FileName, $"{CommandLine.QuoteAlways(File.Path)} -F:* {CommandLine.QuoteAlways(Temporary)}")
                    : new ProcessRequest("cabextract", $"-q -d {CommandLine.QuoteAlways(Temporary)} {CommandLine.QuoteAlways(File.Path)}"),
                null,
                cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return action;
            }

            var (copied, kept) = CopyNewer(Temporary, Sources);
            context.Report($"{UpdatePackageGuard.Name(File)} : {copied.Count} fichiers mis à jour, {kept.Count} déjà à jour.");
            context.Contribute(copied.Count == 0
                ? new ReportEntry(ReportSections.Updates, ReportStatus.Info, UpdatePackageGuard.Name(File)) { Detail = "Déjà présent : aucun fichier du support n'est plus ancien" }
                : new ReportEntry(ReportSections.Updates, ReportStatus.Added, UpdatePackageGuard.Name(File))
                {
                    Detail = $"{copied.Count} fichiers mis à jour" + (kept.Count == 0 ? string.Empty : $", {kept.Count} gardés, au moins aussi récents : {string.Join(", ", kept.Take(5))}{(kept.Count > 5 ? "…" : string.Empty)}"),
                });
            return null;
        }
        finally
        {
            FileTree.Delete(Temporary);
        }
    }

    public override void Succeeded(PlanAction action, IHostedActionContext context) =>
        context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Added, UpdatePackageGuard.Name(File)));

    public override void Failed(PlanAction action, string reason, IHostedActionContext context) =>
        context.Contribute(new ReportEntry(ReportSections.Updates, ReportStatus.Refused, UpdatePackageGuard.Name(File)) { Detail = reason });

    /// <summary>Copie les fichiers absents, plus récents, ou sans version et différents.</summary>
    internal static (IReadOnlyList<string> Copied, IReadOnlyList<string> Kept) CopyNewer(string from, string to)
    {
        var copied = new List<string>();
        var kept = new List<string>();
        var existing = Directory.Exists(to) ? Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(to, f), StringComparer.OrdinalIgnoreCase) : [];
        foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetRelativePath(from, source);
            var destination = existing.GetValueOrDefault(name) ?? Path.Combine(to, name);
            if (System.IO.File.Exists(destination))
            {
                var isNewer = PeVersion.Read(source) is { } version && PeVersion.Read(destination) is { } current
                    ? version > current
                    : !System.IO.File.ReadAllBytes(source).AsSpan().SequenceEqual(System.IO.File.ReadAllBytes(destination));
                if (!isNewer)
                {
                    kept.Add(name);
                    continue;
                }

                System.IO.File.SetAttributes(destination, FileAttributes.Normal);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            System.IO.File.Copy(source, destination, overwrite: true);
            copied.Add(name);
        }

        return (copied, kept);
    }
}
