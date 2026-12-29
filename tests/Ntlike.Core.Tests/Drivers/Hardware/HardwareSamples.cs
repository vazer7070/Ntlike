using System.Text;
using Ntlike.Core.Drivers;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;

namespace Ntlike.Core.Tests.Drivers.Hardware;

/// <summary>Matériel et pilotes d'essai.</summary>
internal static class HardwareSamples
{
    public static readonly DriverPlatform Windows11 = DriverPlatform.Of(ImageArchitecture.Amd64, 26100);

    public static HardwareDevice Network { get; } = new()
    {
        Name = "Intel(R) Ethernet Connection (13) I219-LM",
        Class = "Net",
        InstanceId = @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&11583659&0&FE",
        HardwareIds = [@"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20", @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028"],
        CompatibleIds = [@"PCI\VEN_8086&DEV_15FB&REV_20", @"PCI\VEN_8086&DEV_15FB", @"PCI\VEN_8086&CC_020000", @"PCI\CC_020000", @"PCI\CC_0200"],
    };

    public static HardwareDevice Storage { get; } = new()
    {
        Name = "Contrôleur RAID",
        HardwareIds = [@"PCI\VEN_8086&DEV_A77F&SUBSYS_0A1F1028&REV_00", @"PCI\VEN_8086&DEV_A77F&SUBSYS_0A1F1028"],
        CompatibleIds = [@"PCI\VEN_8086&DEV_A77F", @"PCI\VEN_8086&CC_010400", @"PCI\CC_010400", @"PCI\CC_0104"],
    };

    public static HardwareDevice Display { get; } = new()
    {
        Name = "Carte graphique",
        HardwareIds = [@"PCI\VEN_8086&DEV_7D55&SUBSYS_0A1F1028&REV_08", @"PCI\VEN_8086&DEV_7D55&SUBSYS_0A1F1028"],
        CompatibleIds = [@"PCI\VEN_8086&DEV_7D55", @"PCI\VEN_8086&CC_030000", @"PCI\CC_030000", @"PCI\CC_0300"],
    };

    public static HardwareDevice Disk { get; } = new()
    {
        Name = "Disque",
        Class = "DiskDrive",
        HardwareIds = [@"SCSI\DiskNVMe____PC801_NVMe", @"GenDisk"],
        CompatibleIds = [@"SCSI\Disk"],
    };

    public static HardwareComputer Computer(params HardwareDevice[] devices) => new()
    {
        Name = "UC001122334455",
        Manufacturer = "Dell Inc.",
        Model = "Latitude 5450",
        Sku = "0CB2",
        SerialNumber = "ABC1234",
        Devices = devices,
    };

    /// <summary>Fichier .inf minimal.</summary>
    /// <param name="ids">Identifiants d'un même modèle : le premier est celui du matériel, une chaîne vide s'il n'y en a pas.</param>
    /// <param name="driverClass">Classe.</param>
    /// <param name="date">Date (mois, jour, année).</param>
    /// <param name="version">Version.</param>
    /// <param name="decoration">Décoration.</param>
    /// <param name="install">Lignes de la section d'installation, puis autres sections.</param>
    /// <param name="header">Autres lignes de <c>[Version]</c>.</param>
    /// <param name="provider">Éditeur.</param>
    public static string Inf(
        string[] ids, string driverClass = "Net", string date = "01/02/2024", string version = "1.0.0.0", string decoration = "NTamd64", string install = "", string header = "", string provider = "Contoso") =>
        $"""
        [Version]
        Signature = "$Windows NT$"
        Class = {driverClass}
        Provider = "{provider}"
        DriverVer = {date},{version}
        {header}
        [Manufacturer]
        "{provider}" = Models, {decoration}
        [Models.{decoration}]
        "Appareil" = Install, {string.Join(", ", ids)}
        [Install.NT]
        {install}
        """;

    public static DriverFile Driver(string path, string inf, string source = "Source") => DriverSet.ReadFile(new InMemoryPlanInputs().AddText(path, inf), path, source, Windows11);

    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);
}
