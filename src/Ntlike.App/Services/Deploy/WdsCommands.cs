using System.Globalization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Deploy;

/// <summary>Postes auxquels le serveur PXE répond.</summary>
public enum WdsAnswerClients
{
    All,
    Known,
    None,
}

/// <summary>Demande faite au poste avant le démarrage par PXE.</summary>
public enum WdsPxePrompt
{
    /// <summary>F12 pour démarrer.</summary>
    OptIn,

    /// <summary>Démarrage sans demande.</summary>
    NoPrompt,

    /// <summary>Démarrage, sauf si Échap est pressée.</summary>
    OptOut,
}

/// <summary>Lignes d'arguments de wdsutil.exe (syntaxe : docs/dev/research/wds.md, § 3.3).</summary>
public static class WdsCommands
{
    public const string StartService = "/Start-Server";

    public const string StopService = "/Stop-Server";

    public const string ListTransmissions = "/Get-AllMulticastTransmissions /Show:All";

    public const string ShowConfiguration = "/Get-Server /Show:Config";

    /// <summary>Rend le port 67 au serveur DHCP du même ordinateur, qui annonce alors WDS aux postes par l'option 60.</summary>
    public const string ShareWithDhcpServer = "/Set-Server /UseDhcpPorts:No /DhcpOption60:Yes";

    /// <summary>Initialise le serveur : crée le dossier RemoteInstall et le partage REMINST.</summary>
    public static string Initialize(string folder) => Join("/Initialize-Server", Option("RemInst", folder));

    public static string AddGroup(string name) => Join("/Add-ImageGroup", Option("ImageGroup", name));

    public static string Enable(WdsServerImage image, bool enabled) =>
        Join(["/Set-Image", .. Identity(image), "/Enabled:" + (enabled ? "Yes" : "No")]);

    public static string Remove(WdsServerImage image) => Join(["/Remove-Image", .. Identity(image)]);

    /// <summary>
    /// Désigne l'image de démarrage par défaut : clients UEFI, et BIOS si demandé. Le chemin est relatif à RemoteInstall ; WDS y
    /// range les images x64 des deux microprogrammes au même endroit.
    /// </summary>
    public static IReadOnlyList<string> SetDefaultBoot(WdsServerImage image, bool includeBios)
    {
        ArgumentNullException.ThrowIfNull(image);
        var folder = image.Architecture ?? "x64";
        var path = $@"Boot\{folder}\Images\{image.FileName}";
        IEnumerable<string> architectures = folder == "x64"
            ? includeBios ? ["x64uefi", "x64"] : ["x64uefi"]
            : [folder];
        return architectures.Select(a => Join("/Set-Server", Option("BootImage", path), "/Architecture:" + a)).ToList();
    }

    public static string AnswerClients(WdsAnswerClients clients) => "/Set-Server /AnswerClients:" + clients;

    /// <summary>Demande faite aux postes connus et aux autres ; null = inchangé.</summary>
    public static string PxePrompt(WdsPxePrompt? known, WdsPxePrompt? others) => Join(
        "/Set-Server",
        "/PxePromptPolicy",
        known is null ? null : "/Known:" + known,
        others is null ? null : "/New:" + others);

    /// <summary>
    /// Transmission multidiffusion d'une image d'installation : sans heure ni nombre de postes, elle démarre avec le premier
    /// client et accueille les suivants (<c>AutoCast</c>) ; sinon elle attend ces conditions (<c>ScheduledCast</c>).
    /// </summary>
    public static string NewTransmission(WdsServerImage image, string name, DateTime? time, int? clients) => Join([
        "/New-MulticastTransmission",
        .. Identity(image),
        Option("FriendlyName", name),
        "/TransmissionType:" + (time is null && clients is null ? "AutoCast" : "ScheduledCast"),
        time is { } start ? "/Time:" + start.ToString("yyyy/MM/dd:HH:mm", CultureInfo.InvariantCulture) : null,
        clients is { } count ? "/Clients:" + count.ToString(CultureInfo.InvariantCulture) : null]);

    /// <summary>Démarre sans attendre les conditions d'une transmission planifiée.</summary>
    public static string StartTransmission(WdsServerImage image) => Join(["/Start-MulticastTransmission", .. Identity(image)]);

    /// <summary>Retire la transmission et déconnecte ses clients.</summary>
    public static string RemoveTransmission(WdsServerImage image) => Join(["/Remove-MulticastTransmission", .. Identity(image), "/Force"]);

    private static IEnumerable<string?> Identity(WdsServerImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        yield return Option("Image", image.Name);
        yield return image.IsBoot ? "/ImageType:Boot" : "/ImageType:Install";
        yield return image.IsBoot ? "/Architecture:" + (image.Architecture ?? "x64") : Option("ImageGroup", image.Group!);
        yield return string.IsNullOrEmpty(image.FileName) ? null : Option("Filename", image.FileName);
    }

    private static string Option(string name, string value) => CommandLine.Quote("/" + name + ":" + value);

    private static string Join(params IEnumerable<string?> parts) => string.Join(' ', parts.Where(p => p is not null));
}
