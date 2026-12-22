using System.Text.RegularExpressions;
using Ntlike.App.Services.Registry;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;

namespace Ntlike.App.Services.Remove;

/// <summary>Paquet du magasin de composants, lu dans le registre de l'image ou, à défaut, par DISM.</summary>
public sealed record ImagePackage(string Identity, bool IsInstalled, bool IsHidden);

/// <summary>Contenu retirable de l'image montée.</summary>
/// <param name="Errors">Listes illisibles, une ligne par liste.</param>
public sealed record ImageComponents(
    IReadOnlyList<AppxPackageInfo> Appx,
    IReadOnlyList<ImageSystemAppInfo> SystemApps,
    IReadOnlyList<CapabilityInfo> Capabilities,
    IReadOnlyList<FeatureInfo> Features,
    IReadOnlyList<ImagePackage> Packages,
    IReadOnlyList<string> Errors);

/// <summary>Lit les listes de la page « Composants » dans l'image montée ; une liste illisible n'empêche pas les autres.</summary>
public sealed class ComponentReader
{
    private const string AppFolder = @"Program Files\WindowsApps";

    private readonly ProjectSession _session;
    private readonly IImageInventory _inventory;

    public ComponentReader(ProjectSession session, IImageInventory inventory)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
    }

    public async Task<ImageComponents> ReadAsync(MountedImageState image, bool refresh, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        var contents = _session.Contents;
        var reference = image.ImageRef;
        var errors = new List<string>();
        var appx = await Read("Applications", () => contents.GetAppxAsync(reference, refresh, cancellationToken));
        var systemApps = await Read("Applications système", () => contents.GetSystemAppsAsync(image, refresh, cancellationToken));
        var capabilities = await Read("Capacités", () => contents.GetCapabilitiesAsync(reference, refresh, cancellationToken));
        var features = await Read("Fonctionnalités", () => contents.GetFeaturesAsync(reference, refresh, cancellationToken));
        var cbs = await Read("Paquets", () => contents.GetCbsPackagesAsync(image, refresh, cancellationToken));
        var packages = cbs.Select(p => new ImagePackage(p.Identity, p.State is null or InstalledState, p.IsHidden)).ToList();
        if (packages.Count == 0)
        {
            packages = (await Read("Paquets", () => contents.GetPackagesAsync(reference, refresh, cancellationToken)))
                .Where(p => p.State is not (InstallState.NotPresent or InstallState.Removed))
                .Select(p => new ImagePackage(p.Identity, p.State == InstallState.Installed, IsHidden: false))
                .ToList();
        }

        return new ImageComponents(appx, systemApps, capabilities, features, packages, errors.Distinct().ToList());

        async Task<IReadOnlyList<T>> Read<T>(string label, Func<Task<IReadOnlyList<T>>> read)
        {
            try
            {
                return await read();
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                errors.Add($"{label} : {RemoveText.Of(ex)}");
                return [];
            }
        }
    }

    /// <summary>
    /// Dossiers de <c>Program Files\WindowsApps</c> par application (nom et éditeur) : un lot en a un par architecture et par langue.
    /// </summary>
    public async Task<ILookup<string, string>> ReadAppFoldersAsync(MountedImageState image, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(image);
        IReadOnlyList<ImageFileInfo> folders;
        try
        {
            folders = await _inventory.ListFolderAsync(image.MountDirectory, AppFolder, cancellationToken);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            folders = [];
        }

        return folders.Where(f => f is { IsDirectory: true, IsLink: false })
            .ToLookup(f => AppFamily(f.Name), f => f.RelativePath, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Nom et éditeur d'un nom complet de paquet (<c>Nom_1.0_x64__éditeur</c> → <c>Nom_éditeur</c>).</summary>
    public static string AppFamily(string packageFullName)
    {
        ArgumentNullException.ThrowIfNull(packageFullName);
        var parts = packageFullName.Split('_');
        return parts.Length < 3 ? packageFullName : parts[0] + "_" + parts[^1];
    }

    /// <summary><c>CurrentState</c> d'un paquet installé.</summary>
    private const int InstalledState = 112;
}

/// <summary>Textes communs aux pages « Alléger ».</summary>
internal static partial class RemoveText
{
    /// <summary>Message d'une erreur, sur une ligne.</summary>
    public static string Of(Exception exception)
    {
        var text = exception is DismException { Explanation: { Length: > 0 } explanation } ? explanation : exception.Message;
        return text.ReplaceLineEndings(" ").Trim();
    }

    public static string Count(int count, string singular, string plural) =>
        count < 2 ? $"{count} {singular}" : $"{count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} {plural}";

    /// <summary>Remarque d'un catalogue sans ses renvois à la documentation (« Réf. A38. ») ; null s'il n'en reste rien.</summary>
    public static string? Notes(string? notes) =>
        CatalogText.WithoutReferences(notes) is { } text && ReferenceRegex().Replace(text, string.Empty).Trim() is { Length: > 0 } clean ? clean : null;

    [GeneratedRegex(@"\s*\bRéf\.\s[^.]*\.?", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceRegex();
}
