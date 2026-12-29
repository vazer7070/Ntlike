using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Installed;
using Ntlike.Core.Inventory;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.Core.Trials;

/// <summary>Contrôles faits sur le disque d'une machine éteinte.</summary>
/// <param name="System">Système trouvé.</param>
/// <param name="Checks">Résultats.</param>
public sealed record TrialDiskReading(string System, IReadOnlyList<TrialCheck> Checks)
{
    /// <summary>Le premier démarrage n'avait pas fini son travail.</summary>
    public bool IsUnfinished { get; init; }
}

/// <summary>Lit le disque d'une machine d'essai éteinte, sans le modifier.</summary>
public interface ITrialDiskReader
{
    /// <param name="plan">Essai.</param>
    /// <param name="disk">Disque du système.</param>
    /// <param name="reason">Pourquoi la machine n'a pas été contrôlée en marche.</param>
    /// <param name="inputs">Fichiers du preset.</param>
    /// <param name="searched">Secrets du preset, par libellé, qui ne doivent plus être sur le disque (Linux).</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="TrialHostException">Disque illisible.</exception>
    Task<TrialDiskReading> ReadAsync(TrialPlan plan, string disk, string reason, IPlanInputs? inputs = null, IReadOnlyDictionary<string, string>? searched = null, CancellationToken cancellationToken = default);
}

/// <summary>Disque de Windows par <see cref="IInstalledHost"/>, disque de Linux par <see cref="ILinuxRootReader"/>.</summary>
public sealed class TrialDiskReader(IInstalledHost installed, IImageInventory inventory, ILinuxRootReader linux) : ITrialDiskReader
{
    public Task<TrialDiskReading> ReadAsync(TrialPlan plan, string disk, string reason, IPlanInputs? inputs = null, IReadOnlyDictionary<string, string>? searched = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Image.System == PresetSystem.Linux ? LinuxAsync(plan, disk, searched, cancellationToken) : WindowsAsync(plan, disk, reason, inputs, cancellationToken);
    }

    private async Task<TrialDiskReading> WindowsAsync(TrialPlan plan, string disk, string reason, IPlanInputs? inputs, CancellationToken cancellationToken)
    {
        var layout = plan.Request.Layout;
        OpenedWindows? opened = null;
        try
        {
            opened = await installed.OpenAsync(disk, layout, cancellationToken).ConfigureAwait(false);
            var windows = opened.Windows;
            var identity = await inventory.ReadRegistryKeyAsync(windows.Root, BuildIdentity.RegistryKey, cancellationToken).ConfigureAwait(false);
            var buildId = identity?.Values.FirstOrDefault(v => string.Equals(v.Name, BuildIdentity.IdValue, StringComparison.OrdinalIgnoreCase))?.Data;
            var comparison = await installed.CompareAsync(plan.Request.Preset, new InstalledRequest { Windows = windows }, layout, inputs, cancellationToken).ConfigureAwait(false);
            return new TrialDiskReading(windows.Label, TrialChecks.Offline(plan, buildId, comparison, reason, inputs));
        }
        catch (InstalledHostException ex)
        {
            throw new TrialHostException(ex.Message, ex.Detail, ex);
        }
        finally
        {
            if (opened?.Disk is { } attached)
            {
                await installed.CloseAsync(attached, layout).ConfigureAwait(false);
            }
        }
    }

    private async Task<TrialDiskReading> LinuxAsync(TrialPlan plan, string disk, IReadOnlyDictionary<string, string>? searched, CancellationToken cancellationToken)
    {
        var file = LocalPathFileSystem.PathForThisComputer(disk);
        try
        {
            var image = await Task.Run(() => LinuxImageProbe.Read(file, null, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (image is null)
            {
                return new TrialDiskReading(string.Empty, [new TrialCheck(TrialChecks.Setup, "Système installé", TrialCheckState.Failed) { Actual = "aucun Linux reconnu sur le disque" }]);
            }

            var target = LinuxTargets.Of(image, new LinuxImageOptions())[0];
            using var root = await linux.OpenAsync(file, image, target, cancellationToken).ConfigureAwait(false);
            return root is null
                ? new TrialDiskReading(image.Name ?? string.Empty, [Unread("ce disque ne se lit pas sans être monté")])
                : await Task.Run(() => TrialLinuxChecks.Read(plan, root, image.Name ?? string.Empty, searched, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
        {
            // XFS, Btrfs, LVM ou chiffré : l'installation a eu lieu, son contenu n'est pas lu.
            return new TrialDiskReading(string.Empty, [Unread(ex.Message)]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TrialHostException($"Disque illisible : {ShortText.Path(disk)}", ex.Message, ex);
        }
    }

    private static TrialCheck Unread(string reason) => new(TrialChecks.SystemSection, "Contenu du disque", TrialCheckState.Review) { Actual = ShortText.Cut(reason, 200) };
}
