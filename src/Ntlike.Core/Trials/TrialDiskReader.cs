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

    /// <summary>Linux : le système du disque a démarré pendant l'essai ; null si le disque ne permet pas de le dire.</summary>
    public bool? HasStarted { get; init; }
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
    /// <summary>Clé où Windows note que son installation ou son premier démarrage est en cours.</summary>
    private const string SetupKey = @"HKLM\SYSTEM\Setup";

    private const string VersionKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    private static readonly string[] SetupValues = ["SystemSetupInProgress", "OOBEInProgress"];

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
            var version = await inventory.ReadRegistryKeyAsync(windows.Root, VersionKey, cancellationToken).ConfigureAwait(false);
            var found = new TrialFacts { BuildId = Value(identity, BuildIdentity.IdValue), Edition = Value(version, "EditionID") };
            var comparison = await installed.CompareAsync(InstalledScript.PresetOfImage(plan.Request.Preset), new InstalledRequest { Windows = windows }, layout, inputs, cancellationToken).ConfigureAwait(false);
            var setup = await inventory.ReadRegistryKeyAsync(windows.Root, SetupKey, cancellationToken).ConfigureAwait(false);
            bool? unfinished = setup is null ? null : setup.Values.Any(v => v.Name is { } name && SetupValues.Contains(name, StringComparer.OrdinalIgnoreCase) && v.Data.Trim() is not ("0" or "" or "0x0" or "0x00000000"));
            return new TrialDiskReading(windows.Label, [Finished(unfinished), .. TrialChecks.Offline(plan, found, comparison, reason, inputs)]) { IsUnfinished = unfinished == true };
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

    private static string Value(OfflineRegistryKey? key, string name) => key?.Values.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))?.Data ?? string.Empty;

    private async Task<TrialDiskReading> LinuxAsync(TrialPlan plan, string disk, IReadOnlyDictionary<string, string>? searched, CancellationToken cancellationToken)
    {
        var file = LocalPathFileSystem.PathForThisComputer(disk);
        try
        {
            var image = await Task.Run(() => LinuxImageProbe.Read(file, null, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (image is null)
            {
                return new TrialDiskReading(string.Empty, [new TrialCheck(TrialChecks.Setup, "Système installé", TrialCheckState.Failed) { Actual = "aucun Linux reconnu sur le disque" }]) { HasStarted = false };
            }

            var target = LinuxTargets.Of(image, new LinuxImageOptions())[0];
            using var root = await linux.OpenAsync(file, image, target, cancellationToken).ConfigureAwait(false);
            if (root is null)
            {
                return new TrialDiskReading(image.Name ?? string.Empty, [Unread("ce disque ne se lit pas sans être monté")]);
            }

            var reading = await Task.Run(() => TrialLinuxChecks.Read(plan, root, image.Name ?? string.Empty, searched, cancellationToken), cancellationToken).ConfigureAwait(false);
            var started = await HasStartedAsync(plan, root, cancellationToken).ConfigureAwait(false);

            // Un système qui n'a pas démarré n'a rien commencé : le relancer n'y changerait rien.
            return reading with { HasStarted = started, IsUnfinished = reading.IsUnfinished && started != false };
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

    /// <summary>L'image essayée n'a pas changé : ce qui diffère sur la copie vient du démarrage. Une ISO n'avait rien écrit avant.</summary>
    private async Task<bool?> HasStartedAsync(TrialPlan plan, ILinuxRoot root, CancellationToken cancellationToken)
    {
        var after = TrialLinuxStart.Traces(root);
        if (plan.Image.Kind != TrialMediaKind.Disk)
        {
            return TrialLinuxStart.HasStarted(after, null);
        }

        try
        {
            var source = LocalPathFileSystem.PathForThisComputer(plan.Image.Path);
            var image = await Task.Run(() => LinuxImageProbe.Read(source, null, cancellationToken), cancellationToken).ConfigureAwait(false);
            using var original = image is null ? null : await linux.OpenAsync(source, image, LinuxTargets.Of(image, new LinuxImageOptions())[0], cancellationToken).ConfigureAwait(false);
            return original is null ? null : TrialLinuxStart.HasStarted(after, TrialLinuxStart.Traces(original));
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Arrêté sur une question, Windows ne fait plus rien non plus : c'est son registre qui dit s'il avait fini.</summary>
    private static TrialCheck Finished(bool? unfinished) => new(TrialChecks.Setup, "Installation finie", unfinished switch { true => TrialCheckState.Failed, false => TrialCheckState.Right, _ => TrialCheckState.Review })
    {
        Actual = unfinished switch { true => "le premier démarrage attend quelqu'un", false => string.Empty, _ => "non lu sur ce disque" },
    };

    private static TrialCheck Unread(string reason) => new(TrialChecks.SystemSection, "Contenu du disque", TrialCheckState.Review) { Actual = ShortText.Cut(reason, 200) };
}
