using Ntlike.App.Services.Linux;
using Ntlike.App.Services.Source;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Finish;

/// <summary>Rouvre le preset, l'image et les éditions d'une construction arrêtée, pour en refaire le plan.</summary>
public sealed class StoppedBuildOpener(ProjectSession session, PresetDocumentService presets, SourceInspector windows, LinuxSource linux)
{
    /// <returns>Faux si l'utilisateur garde le preset ouvert, ou si celui de la construction ne peut pas être lu.</returns>
    /// <exception cref="InvalidOperationException">Le preset de la construction n'était pas enregistré, ou sa source ne peut pas être lue.</exception>
    public async Task<bool> OpenAsync(BuildJournal journal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (journal.PresetFile is { } preset)
        {
            // Le preset ouvert, même modifié, sert tel quel : la reprise compare les étapes.
            if (!WinPath.EqualsPath(preset, session.PresetPath) && (!presets.ConfirmDiscard() || !presets.Open(preset)))
            {
                return false;
            }
        }
        else if (!string.Equals(session.Preset.Name, journal.Preset, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Le preset « {journal.Preset} » n'avait pas été enregistré : il ne peut pas être rouvert.");
        }

        var source = journal.Sources[0].Path;
        if (!WinPath.EqualsPath(source, session.SourcePath))
        {
            if (journal.System == PresetSystem.Linux)
            {
                if (!await linux.TryOpenAsync(source, cancellationToken))
                {
                    throw new InvalidOperationException($"Image illisible : {source}");
                }
            }
            else
            {
                await windows.LoadAsync(source, null, cancellationToken);
            }
        }

        if (journal.System == PresetSystem.Windows && journal.Indexes.Count > 0)
        {
            session.SelectedIndexes.Clear();
            foreach (var index in journal.Indexes)
            {
                session.SelectedIndexes.Add(index);
            }
        }

        return true;
    }
}
