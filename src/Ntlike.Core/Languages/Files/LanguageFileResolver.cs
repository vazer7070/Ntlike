using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Languages.Files;

/// <summary>Télécharge, avant une construction, les supports de Microsoft que le preset demande (<c>languages.download</c>).</summary>
public interface ILanguageFileResolver
{
    /// <summary>
    /// Place les fichiers là où le plan les attend (<see cref="LanguageNeeds.Downloads"/>). Sans effet hors de
    /// <see cref="OnlineUpdateMode.Download"/> : le plan nomme lui-même ce qui sera téléchargé.
    /// </summary>
    /// <returns>Problèmes à joindre à ceux du plan.</returns>
    /// <exception cref="OperationCanceledException">Annulation ; ce qui est reçu est gardé.</exception>
    Task<IReadOnlyList<ValidationIssue>> ResolveAsync(
        Preset preset, BuildRequest request, IPlanInputs inputs, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ILanguageFileResolver"/>
public sealed class LanguageFileResolver(LanguageFileStore store) : ILanguageFileResolver
{
    /// <summary>Le preset permet de télécharger des langues ou des fonctionnalités.</summary>
    public static bool IsRequested(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return preset is { System: PresetSystem.Windows, Languages.Download: true };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ValidationIssue>> ResolveAsync(
        Preset preset, BuildRequest request, IPlanInputs inputs, OnlineUpdateMode mode, IProgress<OnlineUpdateProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        // Un Windows installé ne reçoit pas de langue, et prend dans Windows Update les capacités que les sources n'ont pas.
        if (mode != OnlineUpdateMode.Download || !IsRequested(preset) || request.Installed is not null)
        {
            return [];
        }

        var issues = new List<ValidationIssue>();
        foreach (var download in LanguageNeeds.Of(preset, request, inputs).Downloads.Where(d => !d.IsPresent))
        {
            try
            {
                WorkspaceFolders.Prepare(download.Path, request.WorkspaceRoot);
                await store.GetAsync(download.Media, download.Path, progress, cancellationToken).ConfigureAwait(false);
            }
            catch (DownloadException ex)
            {
                issues.Add(new ValidationIssue(IssueSeverity.Error, LanguageIssueCodes.DownloadFailed, $"{ShortText.Cut(download.Media.Name, 90)} : non obtenu.")
                {
                    Path = "languages.download",
                    Detail = $"{ex.Message}\n{download.Media.Address}\nPage de Microsoft : {download.Media.Page}",
                });
            }
        }

        return issues;
    }
}
