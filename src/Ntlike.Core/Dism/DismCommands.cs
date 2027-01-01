using System.Globalization;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Dism;

/// <summary>
/// Arguments dism.exe (sans options globales). Les chemins sont toujours quotés : <c>/MountDir:"C:\NTLike\Mount\Install"</c>.
/// Référence : DISM Image Management / Operating System Package Servicing command-line options.
/// </summary>
/// <remarks>
/// Volontairement absents : <c>/Get-PackageInfo /PackagePath:</c>, qui n'accepte qu'un .cab ou le dossier d'un .cab
/// développé, jamais un .msu ; <c>/Export-Image /All</c>, non documenté et évité par W10UI à partir de DISM 10.0.25115
/// (chaque édition est exportée séparément) ; <c>/EA</c> avec <c>/Apply-Image</c>, que KB3179598 ne propose pas contre
/// l'erreur 5 (voir <see cref="DismErrors"/>).
/// </remarks>
public static class DismArgs
{
    private static string O(string name, string value) => CommandLine.Option(name, value);

    private static string I(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary><c>/Image:"..."</c> ou <c>/Online</c>.</summary>
    public static string Target(DismImageRef image) => image.IsOnline ? "/Online" : O("Image", image.Path!);

    public static string Compress(CompressionKind kind) => kind switch
    {
        CompressionKind.None => "/Compress:none",
        CompressionKind.Fast => "/Compress:fast",
        CompressionKind.Maximum => "/Compress:max",
        CompressionKind.Recovery => "/Compress:recovery",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // ----- Gestion des images -----

    public static string GetImageInfo(string imageFile, int? index = null) =>
        $"/Get-ImageInfo {O("ImageFile", imageFile)}" + (index is null ? string.Empty : $" /Index:{I(index.Value)}");

    /// <summary>
    /// Montage complet, jamais <c>/Optimize</c> : un dossier que personne n'a encore ouvert y cache ses jonctions, donc des
    /// dossiers de cet ordinateur.
    /// </summary>
    public static string MountImage(string imageFile, int index, string mountDir, bool readOnly = false, bool checkIntegrity = false) =>
        $"/Mount-Image {O("ImageFile", imageFile)} /Index:{I(index)} {O("MountDir", mountDir)}"
        + (readOnly ? " /ReadOnly" : string.Empty)
        + (checkIntegrity ? " /CheckIntegrity" : string.Empty);

    public static string UnmountImage(string mountDir, bool commit, bool checkIntegrity = false, bool append = false) =>
        $"/Unmount-Image {O("MountDir", mountDir)} " + (commit ? "/Commit" : "/Discard")
        + (commit && checkIntegrity ? " /CheckIntegrity" : string.Empty)
        + (commit && append ? " /Append" : string.Empty);

    public static string CommitImage(string mountDir, bool append = false) =>
        $"/Commit-Image {O("MountDir", mountDir)}" + (append ? " /Append" : string.Empty);

    public static string RemountImage(string mountDir) => $"/Remount-Image {O("MountDir", mountDir)}";

    public static string CleanupMountpoints() => "/Cleanup-Mountpoints";

    public static string GetMountedImageInfo() => "/Get-MountedImageInfo";

    public static string ExportImage(
        string sourceFile,
        int sourceIndex,
        string destinationFile,
        CompressionKind? compression = CompressionKind.Maximum,
        string? destinationName = null,
        bool bootable = false,
        bool checkIntegrity = true) =>
        $"/Export-Image {O("SourceImageFile", sourceFile)} /SourceIndex:{I(sourceIndex)} {O("DestinationImageFile", destinationFile)}"
        + (destinationName is null ? string.Empty : " " + O("DestinationName", destinationName))
        + (compression is null ? string.Empty : " " + Compress(compression.Value))
        + (bootable ? " /Bootable" : string.Empty)
        + (checkIntegrity ? " /CheckIntegrity" : string.Empty);

    /// <summary>Export depuis un jeu .swm (<paramref name="swmPattern"/> ex. <c>C:\...\install*.swm</c>).</summary>
    public static string ExportImageFromSwm(string firstSwm, string swmPattern, int sourceIndex, string destinationFile, CompressionKind compression = CompressionKind.Maximum) =>
        $"/Export-Image {O("SourceImageFile", firstSwm)} {O("SWMFile", swmPattern)} /SourceIndex:{I(sourceIndex)} {O("DestinationImageFile", destinationFile)} {Compress(compression)} /CheckIntegrity";

    public static string DeleteImage(string imageFile, int index, bool checkIntegrity = true) =>
        $"/Delete-Image {O("ImageFile", imageFile)} /Index:{I(index)}" + (checkIntegrity ? " /CheckIntegrity" : string.Empty);

    public static string ApplyImage(string imageFile, int index, string applyDir, bool compact = false) =>
        $"/Apply-Image {O("ImageFile", imageFile)} /Index:{I(index)} {O("ApplyDir", applyDir)}" + (compact ? " /Compact" : string.Empty);

    public static string CaptureImage(string imageFile, string captureDir, string name, CompressionKind compression = CompressionKind.Maximum) =>
        $"/Capture-Image {O("ImageFile", imageFile)} {O("CaptureDir", captureDir)} {O("Name", name)} {Compress(compression)}";

    // ----- Applications provisionnées -----

    public static string GetProvisionedAppx(DismImageRef image) => $"{Target(image)} /Get-ProvisionedAppxPackages";

    public static string RemoveProvisionedAppx(DismImageRef image, string packageName) =>
        $"{Target(image)} /Remove-ProvisionedAppxPackage {O("PackageName", packageName)}";

    /// <summary>Remplace les fichiers identiques des applications par des liens physiques (image hors ligne seulement).</summary>
    public static string OptimizeProvisionedAppx(DismImageRef image) => $"{Target(image)} /Optimize-ProvisionedAppxPackages";

    public static string AddProvisionedAppx(DismImageRef image, string packagePath, IEnumerable<string>? dependencies = null, string? licensePath = null, string? regions = null)
    {
        var args = $"{Target(image)} /Add-ProvisionedAppxPackage {O("PackagePath", packagePath)}";
        foreach (var dep in dependencies ?? [])
        {
            args += " " + O("DependencyPackagePath", dep);
        }

        args += licensePath is null ? " /SkipLicense" : " " + O("LicensePath", licensePath);
        if (!string.IsNullOrWhiteSpace(regions))
        {
            args += " " + O("Region", regions);
        }

        return args;
    }

    // ----- Capacités -----

    public static string GetCapabilities(DismImageRef image) => $"{Target(image)} /Get-Capabilities";

    public static string AddCapability(DismImageRef image, string capabilityName, string? source = null, bool limitAccess = false) =>
        $"{Target(image)} /Add-Capability {O("CapabilityName", capabilityName)}"
        + (source is null ? string.Empty : " " + O("Source", source))
        + (limitAccess ? " /LimitAccess" : string.Empty);

    public static string RemoveCapability(DismImageRef image, string capabilityName) =>
        $"{Target(image)} /Remove-Capability {O("CapabilityName", capabilityName)}";

    // ----- Fonctionnalités -----

    /// <summary>
    /// Fonctionnalités que DISM décrit, active et désactive par leur nom sans jamais les donner dans <c>/Get-Features</c>, qui s'arrête au paquet Foundation.
    /// Relevé sur une image de Windows 11 25H2 : une seule, <c>mstsc</c>.
    /// </summary>
    public static IReadOnlyList<string> UnlistedFeatures { get; } = ["Microsoft-RemoteDesktopConnection"];

    public static string GetFeatures(DismImageRef image) => $"{Target(image)} /Get-Features";

    /// <summary>Jamais avec <c>/PackageName</c> : d'un paquet remplacé, DISM rend un ancien état ; de l'autre, une fonctionnalité inconnue.</summary>
    public static string GetFeatureInfo(DismImageRef image, string featureName) => $"{Target(image)} /Get-FeatureInfo {O("FeatureName", featureName)}";

    public static string EnableFeature(DismImageRef image, string featureName, bool all = true, string? source = null, bool limitAccess = false) =>
        $"{Target(image)} /Enable-Feature {O("FeatureName", featureName)}"
        + (all ? " /All" : string.Empty)
        + (source is null ? string.Empty : " " + O("Source", source))
        + (limitAccess ? " /LimitAccess" : string.Empty);

    public static string DisableFeature(DismImageRef image, string featureName, bool removePayload = false) =>
        $"{Target(image)} /Disable-Feature {O("FeatureName", featureName)}" + (removePayload ? " /Remove" : string.Empty);

    // ----- Paquets -----

    public static string GetPackages(DismImageRef image) => $"{Target(image)} /Get-Packages";

    public static string AddPackage(DismImageRef image, string packagePath, bool ignoreCheck = false, bool preventPending = false) =>
        $"{Target(image)} /Add-Package {O("PackagePath", packagePath)}"
        + (ignoreCheck ? " /IgnoreCheck" : string.Empty)
        + (preventPending ? " /PreventPending" : string.Empty);

    public static string RemovePackage(DismImageRef image, string packageName) =>
        $"{Target(image)} /Remove-Package {O("PackageName", packageName)}";

    public static string CleanupImage(DismImageRef image, bool resetBase) =>
        $"{Target(image)} /Cleanup-Image /StartComponentCleanup" + (resetBase ? " /ResetBase" : string.Empty);

    // ----- Pilotes -----

    public static string GetDrivers(DismImageRef image, bool all = false) => $"{Target(image)} /Get-Drivers" + (all ? " /All" : string.Empty);

    public static string AddDriver(DismImageRef image, string driverPath, bool recurse = false, bool forceUnsigned = false) =>
        $"{Target(image)} /Add-Driver {O("Driver", driverPath)}"
        + (recurse ? " /Recurse" : string.Empty)
        + (forceUnsigned ? " /ForceUnsigned" : string.Empty);

    public static string RemoveDriver(DismImageRef image, string publishedName) =>
        $"{Target(image)} /Remove-Driver {O("Driver", publishedName)}";

    public static string ExportDriver(DismImageRef image, string destination) =>
        $"{Target(image)} /Export-Driver {O("Destination", destination)}";

    // ----- International et paramètres -----

    public static string SetAllIntl(DismImageRef image, string locale) => $"{Target(image)} /Set-AllIntl:{locale}";

    public static string SetInputLocale(DismImageRef image, string inputLocale) => $"{Target(image)} /Set-InputLocale:{inputLocale}";

    public static string SetSysLocale(DismImageRef image, string locale) => $"{Target(image)} /Set-SysLocale:{locale}";

    public static string SetUserLocale(DismImageRef image, string locale) => $"{Target(image)} /Set-UserLocale:{locale}";

    public static string SetUILang(DismImageRef image, string language) => $"{Target(image)} /Set-UILang:{language}";

    /// <summary>
    /// Langue d'interface préférée du système (<c>/Set-SysUILang</c>). Fonctionne sur une image hors ligne, pas seulement
    /// Windows PE ; échoue si la langue n'est pas installée dans l'image.
    /// </summary>
    public static string SetSysUILang(DismImageRef image, string language) => $"{Target(image)} /Set-SysUILang:{language}";

    /// <summary>Interface, formats, clavier et fuseau horaire que Microsoft associe à une langue.</summary>
    public static string SetSkuIntlDefaults(DismImageRef image, string language) => $"{Target(image)} /Set-SKUIntlDefaults:{language}";

    /// <summary>Langue d'interface utilisée quand la principale manque.</summary>
    public static string SetUILangFallback(DismImageRef image, string language) => $"{Target(image)} /Set-UILangFallback:{language}";

    public static string GetIntl(DismImageRef image) => $"{Target(image)} /Get-Intl";

    /// <summary>Écrit <c>sources\lang.ini</c> d'un support d'après les langues de l'image.</summary>
    /// <param name="image">Édition d'install.wim.</param>
    /// <param name="media">Racine du support.</param>
    public static string GenLangIni(DismImageRef image, string media) => $"{Target(image)} /Gen-LangINI {O("Distribution", media)}";

    public static string SetTimeZone(DismImageRef image, string timeZoneId) => $"{Target(image)} /Set-TimeZone:{CommandLine.QuoteAlways(timeZoneId)}";

    public static string ImportDefaultAppAssociations(DismImageRef image, string xmlPath) =>
        $"{Target(image)} /Import-DefaultAppAssociations:{CommandLine.QuoteAlways(xmlPath)}";

    public static string ApplyUnattend(DismImageRef image, string xmlPath) => $"{Target(image)} /Apply-Unattend:{CommandLine.QuoteAlways(xmlPath)}";

    public static string GetCurrentEdition(DismImageRef image) => $"{Target(image)} /Get-CurrentEdition";

    public static string GetTargetEditions(DismImageRef image) => $"{Target(image)} /Get-TargetEditions";

    public static string SetEdition(DismImageRef image, string editionId) => $"{Target(image)} /Set-Edition:{editionId}";

    public static string SetProductKey(DismImageRef image, string productKey) => $"{Target(image)} /Set-ProductKey:{productKey}";
}

/// <summary>Construit des <see cref="RunProcessAction"/> dism.exe avec les options globales du plan.</summary>
public static class DismCommand
{
    /// <summary>
    /// Codes de sortie considérés comme un succès (3010 = redémarrage requis) ; <see cref="Create"/> y ajoute 1641 pour une
    /// commande <c>/Online</c>.
    /// </summary>
    public static readonly IReadOnlyList<int> SuccessCodes = [0, 3010];

    /// <summary>
    /// Action dism.exe. Ajoute <c>/English</c> et <c>/LogPath</c> ; ajoute <c>/ScratchDir</c> pour les commandes de maintenance
    /// (<paramref name="servicing"/> = commande avec <c>/Image</c>).
    /// </summary>
    public static RunProcessAction Create(PlanContext context, string arguments, string description, bool servicing = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Create(context.Tools, context.Layout, arguments, description, servicing);
    }

    /// <summary>Même action, sans plan : reprise ou abandon d'une construction interrompue.</summary>
    internal static RunProcessAction Create(IToolLocator tools, WorkspaceLayout layout, string arguments, string description, bool servicing = false)
    {
        var args = arguments + " /English " + CommandLine.Option("LogPath", layout.DismLogFile);
        if (servicing)
        {
            args += " " + CommandLine.Option("ScratchDir", layout.ScratchDirectory);
        }

        return new RunProcessAction(tools.DismPath, args)
        {
            Description = description,
            SuccessExitCodes = DismErrors.IsOnline(arguments) ? DismErrors.OnlineSuccessExitCodes : SuccessCodes,
            OutputKind = ProcessOutputKind.Dism,
        };
    }

    /// <summary>
    /// Remise en état d'un dossier de montage : démontage sans enregistrer, échec toléré. Un dossier où rien n'est plus monté est déjà en état : l'étape a pu
    /// échouer avant le montage, ou après le démontage.
    /// </summary>
    internal static RunProcessAction Discard(IToolLocator tools, WorkspaceLayout layout, string mountDirectory, string description) =>
        Create(tools, layout, DismArgs.UnmountImage(mountDirectory, commit: false), description)
            with { SuccessExitCodes = [.. SuccessCodes, DismErrors.NothingMounted], AllowFailure = true };
}
