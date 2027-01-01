using System.Text;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Planning;
using static Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples;

namespace Ntlike.Core.Tests.Drivers.Hardware;

public class HardwareImporterTests
{
    private const string English = """
        Microsoft PnP Utility

        Instance ID:                PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&11583659&0&FE
        Device Description:         Intel(R) Ethernet Connection (13) I219-LM
        Class Name:                 Net
        Class GUID:                 {4d36e972-e325-11ce-bfc1-08002be10318}
        Manufacturer Name:          Intel
        Status:                     Started
        Driver Name:                oem12.inf
        Hardware IDs:               PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20
                                    PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028
        Compatible IDs:             PCI\VEN_8086&DEV_15FB&REV_20
                                    PCI\VEN_8086&DEV_15FB
                                    PCI\CC_0200
        Matching Drivers:
            Driver Name:            oem12.inf
            Original Name:          e1d.inf
            Provider Name:          Intel
            Class Name:             Net
            Class GUID:             {4d36e972-e325-11ce-bfc1-08002be10318}
            Driver Version:         02/14/2024 12.19.2.60
            Signer Name:            Microsoft Windows Hardware Compatibility Publisher
            Matching Device ID:     PCI\VEN_8086&DEV_15FB
            Driver Rank:            00FF2003
            Driver Status:          Best Ranked / Installed

        Instance ID:                PCI\VEN_8086&DEV_51E8&SUBSYS_0A1F1028&REV_01\3&11583659&0&A8
        Device Description:         PCI Device
        Class Name:                 Unknown
        Class GUID:                 {00000000-0000-0000-0000-000000000000}
        Manufacturer Name:          Unknown
        Status:                     Problem
        Problem Code:               28 (0x1C) [CM_PROB_FAILED_INSTALL]
        Hardware IDs:               PCI\VEN_8086&DEV_51E8&SUBSYS_0A1F1028&REV_01

        Instance ID:                USB\VID_0BDA&PID_8153&REV_3000\000001
        Device Description:         Realtek USB GbE
        Class Name:                 Net
        Class GUID:                 {4d36e972-e325-11ce-bfc1-08002be10318}
        Manufacturer Name:          Realtek
        Status:                     Disconnected
        Driver Name:                rtu53cx22x64.inf
        """;

    private const string French = """
        Utilitaire Microsoft PnP

        ID d'instance :                PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&11583659&0&FE
        Description du périphérique :  Intel(R) Ethernet Connection (13) I219-LM
        Nom de la classe :             Net
        GUID de classe :               {4d36e972-e325-11ce-bfc1-08002be10318}
        Nom du fabricant :             Intel
        État :                         Démarré
        Nom du pilote :                oem12.inf
        ID de matériel :               PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20
                                       PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028
        ID compatibles :               PCI\VEN_8086&DEV_15FB&REV_20
                                       PCI\VEN_8086&DEV_15FB
        """;

    private static HardwareComputer Import(string text, string name = @"C:\Relevés\PC-12.txt") => Assert.Single(HardwareImporter.Read(Utf8(text), name).Computers);

    [Fact]
    public void PnpUtilText_IsReadCompletely()
    {
        var import = HardwareImporter.Read(Utf8(English), @"C:\Relevés\PC-12.txt");
        var computer = Assert.Single(import.Computers);

        Assert.Equal(("pnputil", "PC-12", 3), (import.Format, computer.Name, computer.Devices.Count));
        var network = computer.Devices[0];
        Assert.Equal(("Intel(R) Ethernet Connection (13) I219-LM", "Net", "Intel", "Started", "oem12.inf"), (network.Name, network.Class, network.Manufacturer, network.Status, network.DriverInf));
        Assert.Equal((new DateOnly(2024, 2, 14), "12.19.2.60", true, false), (network.DriverDate, network.DriverVersion, network.IsPresent, network.AreIdsDerived));
        Assert.Equal([@"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20", @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028"], network.HardwareIds);
        Assert.Equal([@"PCI\VEN_8086&DEV_15FB&REV_20", @"PCI\VEN_8086&DEV_15FB", @"PCI\CC_0200"], network.CompatibleIds);
        Assert.Equal((28, null), (computer.Devices[1].Problem, computer.Devices[1].DriverInf));
        var hidden = computer.Devices[2];
        Assert.Equal((false, true), (hidden.IsPresent, hidden.AreIdsDerived));
        Assert.Equal([@"USB\VID_0BDA&PID_8153&REV_3000", @"USB\VID_0BDA&PID_8153"], hidden.HardwareIds);
        Assert.Contains(HardwareImporter.DerivedNote, import.Notes);
    }

    [Fact]
    public void PnpUtilText_InFrenchAndUtf16_GivesTheSameDevice()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(French.Replace("\n", "\r\n", StringComparison.Ordinal))).ToArray();
        var device = Assert.Single(Assert.Single(HardwareImporter.Read(bytes, "a.txt").Computers).Devices);
        var english = Import(English).Devices[0];

        Assert.Equal((english.Name, english.Class, english.DriverInf, english.InstanceId), (device.Name, device.Class, device.DriverInf, device.InstanceId));
        Assert.Equal(english.HardwareIds, device.HardwareIds);
        Assert.Equal(2, device.CompatibleIds.Count);
    }

    [Fact]
    public void PnpUtilText_WithoutBlankLines_StillSeparatesTheDevices()
    {
        var text = string.Join('\n', English.Split('\n').Where(l => l.Trim().Length > 0));

        Assert.Equal(3, Import(text).Devices.Count);
    }

    [Theory]
    [InlineData(',', "\"")]
    [InlineData(';', "")]
    public void GetPnpDeviceCsv_IsRead(char separator, string quote)
    {
        string Row(params string[] cells) => string.Join(separator, cells.Select(c => quote + c + quote));
        var csv = "#TYPE Microsoft.Management.Infrastructure.CimInstance#ROOT/cimv2/Win32_PnPEntity\r\n" + string.Join("\r\n",
            Row("Class", "FriendlyName", "InstanceId", "Problem", "ConfigManagerErrorCode", "Present", "Status", "Manufacturer"),
            Row("Net", "Intel I219", @"PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&1&0&FE", "CM_PROB_NONE", "CM_PROB_NONE", "True", "OK", "Intel"),
            Row("", "PCI Device", @"PCI\VEN_8086&DEV_51E8&SUBSYS_0A1F1028&REV_01\3&1&0&A8", "CM_PROB_FAILED_INSTALL", "CM_PROB_FAILED_INSTALL", "True", "Error", ""),
            Row("USB", "Clé", @"USB\VID_0781&PID_5581\1", "CM_PROB_PHANTOM", "CM_PROB_PHANTOM", "False", "Unknown", "SanDisk"));

        var import = HardwareImporter.Read(Utf8(csv), "PC-13.csv");
        var devices = Assert.Single(import.Computers).Devices;

        Assert.Equal("Get-PnpDevice CSV", import.Format);
        Assert.Equal([(0, true), (28, true), (45, false)], devices.Select(d => (d.Problem!.Value, d.IsPresent)));
        Assert.All(devices, d => Assert.True(d.AreIdsDerived));
        Assert.Contains(@"PCI\VEN_8086&DEV_15FB", devices[0].CompatibleIds);
    }

    [Fact]
    public void CsvWithIdentifierColumns_IsRead()
    {
        const string Csv = "Instance ID,Device Description,Hardware IDs,Compatible IDs,Driver Name\n"
            + "PCI\\VEN_8086&DEV_15FB\\3,\"Carte \"\"I219\"\", LM\",\"PCI\\VEN_8086&DEV_15FB&REV_20;PCI\\VEN_8086&DEV_15FB\",PCI\\CC_0200,oem1.inf\n";

        var device = Assert.Single(Import(Csv).Devices);

        Assert.Equal(("Carte \"I219\", LM", "oem1.inf", 2, 1), (device.Name, device.DriverInf, device.HardwareIds.Count, device.CompatibleIds.Count));
    }

    [Theory]
    [InlineData("PnpUtil", "pnputil XML")]
    [InlineData("AutreLogiciel", "XML")]
    public void Xml_IsReadByShape(string root, string format)
    {
        var xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <{root} Version="10.0">
              <Device InstanceId="PCI\VEN_8086&amp;DEV_15FB&amp;SUBSYS_0A1F1028&amp;REV_20\3&amp;1&amp;0&amp;FE">
                <DeviceDescription>Intel I219</DeviceDescription>
                <ClassName>Net</ClassName>
                <Status>Started</Status>
                <DriverName>oem12.inf</DriverName>
                <HardwareIds><HardwareId>PCI\VEN_8086&amp;DEV_15FB&amp;REV_20</HardwareId><HardwareId>PCI\VEN_8086&amp;DEV_15FB</HardwareId></HardwareIds>
                <CompatibleIds><CompatibleId>PCI\CC_0200</CompatibleId></CompatibleIds>
              </Device>
              <Group><Device><InstanceId>USB\VID_0BDA&amp;PID_8153\1</InstanceId></Device></Group>
            </{root}>
            """;

        var import = HardwareImporter.Read(Utf8(xml), "a.xml");
        var devices = Assert.Single(import.Computers).Devices;

        Assert.Equal((format, 2), (import.Format, devices.Count));
        Assert.Equal(("Intel I219", "Net", "oem12.inf"), (devices[0].Name, devices[0].Class, devices[0].DriverInf));
        Assert.Equal([@"PCI\VEN_8086&DEV_15FB&REV_20", @"PCI\VEN_8086&DEV_15FB"], devices[0].HardwareIds);
        Assert.Equal([@"PCI\CC_0200"], devices[0].CompatibleIds);
        Assert.True(devices[1].AreIdsDerived);
        Assert.Equal(format == "XML", import.Notes.Any(n => n.StartsWith("Structure non documentée", StringComparison.Ordinal)));
    }

    [Fact]
    public void SystemInformation_GivesTheModelAndTheDevices()
    {
        const string Nfo = """
            <?xml version="1.0"?>
            <MsInfo>
            <Metadata><Version>8.0</Version></Metadata>
            <Category name="Résumé système">
            <Data><Élément><![CDATA[Nom du système]]></Élément><Valeur><![CDATA[UC001122334455]]></Valeur></Data>
            <Data><Élément><![CDATA[Fabricant]]></Élément><Valeur><![CDATA[Dell Inc.]]></Valeur></Data>
            <Data><Élément><![CDATA[Modèle]]></Élément><Valeur><![CDATA[Latitude 5450]]></Valeur></Data>
            <Category name="Composants"><Category name="Réseau"><Category name="Adaptateur">
            <Data><Élément><![CDATA[Nom]]></Élément><Valeur><![CDATA[[00000001] Intel I219]]></Valeur></Data>
            <Data><Élément><![CDATA[ID de périphérique PNP]]></Élément><Valeur><![CDATA[PCI\VEN_8086&DEV_15FB&SUBSYS_0A1F1028&REV_20\3&1&0&FE]]></Valeur></Data>
            <Data><Élément><![CDATA[]]></Élément><Valeur><![CDATA[]]></Valeur></Data>
            <Data><Élément><![CDATA[Nom]]></Élément><Valeur><![CDATA[Autre]]></Valeur></Data>
            <Data><Élément><![CDATA[ID de périphérique PNP]]></Élément><Valeur><![CDATA[USB\VID_0BDA&PID_8153\1]]></Valeur></Data>
            </Category></Category><Category name="Périphériques à problème">
            <Data><Périphérique><![CDATA[Contrôleur RAID]]></Périphérique><ID><![CDATA[PCI\VEN_8086&DEV_A77F&SUBSYS_0A1F1028&REV_00\3&2]]></ID><Code><![CDATA[Aucun pilote]]></Code></Data>
            </Category></Category></Category>
            </MsInfo>
            """;

        var import = HardwareImporter.Read(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Nfo)).ToArray(), "a.nfo");
        var computer = Assert.Single(import.Computers);

        Assert.Equal(("msinfo32", "UC001122334455", "Dell Latitude 5450"), (import.Format, computer.Name, computer.ModelName));
        Assert.Equal(["[00000001] Intel I219", "Autre", "Contrôleur RAID"], computer.Devices.Select(d => d.Name));
    }

    [Fact]
    public void OwnFormat_KeepsEverything()
    {
        var disk = new HardwareDisk { Number = 1, Model = "PC801", SizeBytes = 512_110_190_592, Bus = "NVMe", SerialNumbers = ["ACE4"], Media = DiskMediaKind.Ssd, PartitionCount = 3 };
        var list = new HardwareList { Computers = [Computer(Network with { Problem = 0, DriverInf = "oem1.inf" }) with { Disks = [disk], Build = 26100, Origin = HardwareOrigin.WinPE }] };

        var import = HardwareImporter.Read(Utf8(list.ToJson()), "a.json");

        Assert.Equal("NTLike", import.Format);
        Assert.Equal(list.ToJson(), new HardwareList { Computers = import.Computers }.ToJson());
        Assert.Equal(("NVMe", "ACE4", 512_110_190_592L), (import.Computers[0].Disks[0].ToFacts().Bus, import.Computers[0].Disks[0].ToFacts().SerialNumbers[0], import.Computers[0].Disks[0].ToFacts().SizeBytes));
    }

    /// <summary>Un relevé des premières versions : Windows PowerShell 5.1 y a mis « {} » à la place de ce qui manquait.</summary>
    [Fact]
    public void ListOfTheFirstVersions_IsReadWithoutItsEmptyObjects()
    {
        const string Text = """
            {
                "format":  "ntlike-materiel",
                "version":  1,
                "computers":  [
                                  {
                                      "name":  "PC-01",
                                      "manufacturer":  "Dell Inc.",
                                      "model":  "Latitude 5450",
                                      "version":  {

                                                  },
                                      "sku":  {

                                              },
                                      "build":  26200,
                                      "devices":  [
                                                      {
                                                          "name":  "Accolades {} du nom",
                                                          "manufacturer":  null,
                                                          "isPresent":  true,
                                                          "hardwareIds":  [
                                                                              "PCI\\VEN_8086\u0026DEV_15FB"
                                                                          ],
                                                          "driverDate":  {

                                                                         }
                                                      },
                                                      {

                                                      }
                                                  ],
                                      "disks":  [

                                                ]
                                  }
                              ]
            }
            """;

        var import = HardwareImporter.Read(Utf8(Text), "poste.materiel.json");
        var computer = Assert.Single(import.Computers);

        Assert.Equal(("NTLike", 0), (import.Format, import.Notes.Count));
        Assert.Equal(("PC-01", "Dell Latitude 5450", null, null, 26200), (computer.Name, computer.ModelName, computer.Version, computer.Sku, computer.Build));
        var device = Assert.Single(computer.Devices);
        Assert.Equal(("Accolades {} du nom", null, null), (device.Name, device.Manufacturer, device.DriverDate));
        Assert.Equal([@"PCI\VEN_8086&DEV_15FB"], device.HardwareIds);
    }

    [Theory]
    [InlineData("\"driverInf\": \"oem1.inf\"", "\"driverDate\": \"hier\"", "Valeur inattendue : computers[0].devices[0].driverDate")]
    [InlineData("\"name\": \"UC001122334455\"", "\"name\": [\"a\"]", "Valeur inattendue : computers[0].name")]
    [InlineData("\"computers\"", "\"autres\"", "Aucun ordinateur dans ce fichier.")]
    public void OwnFormat_SaysWhatIsWrong(string former, string replacement, string note)
    {
        var text = new HardwareList { Computers = [Computer(Network with { DriverInf = "oem1.inf" })] }.ToJson();
        Assert.Contains(former, text, StringComparison.Ordinal);

        var import = HardwareImporter.Read(Utf8(text.Replace(former, replacement, StringComparison.Ordinal)), "a.materiel.json");

        Assert.Empty(import.Computers);
        Assert.Equal(("NTLike", note), (import.Format, Assert.Single(import.Notes)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bonjour")]
    [InlineData("{}")]
    [InlineData("[1,2]")]
    [InlineData("{\"format\":\"ntlike-materiel\",\"computers\":")]
    [InlineData("<a><b>C:\\Windows\\System32</b></a>")]
    [InlineData("<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><a>&x;</a>")]
    [InlineData("Nom : C:\\Windows\\notepad.exe\nChemin : D:\\a\\b\\c")]
    [InlineData("a,b,c\n1,2,3")]
    public void UnknownContent_IsRefusedWithoutException(string text)
    {
        var import = HardwareImporter.Read(Utf8(text), "x");

        Assert.Empty(import.Computers);
        Assert.Null(import.Format);
    }

    [Fact]
    public void BrokenOwnFile_NeverThrows()
    {
        var text = new HardwareList { Computers = [Computer(Network)] }.ToJson();

        foreach (var broken in new[] { text.Replace("\"devices\"", "\"autre\"", StringComparison.Ordinal), text.Replace("\"hardwareIds\": [", "\"hardwareIds\": null, \"x\": [", StringComparison.Ordinal), """{"format":"ntlike-materiel","computers":[null,{"devices":[null],"disks":null}]}""" })
        {
            Assert.NotNull(HardwareImporter.Read(Utf8(broken), "x").Computers);
        }
    }

    [Fact]
    public void Merge_KeepsTheLatestReadingOfAComputer()
    {
        var first = Computer(Network) with { CollectedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var second = Computer(Network, Storage) with { CollectedAt = new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero), Name = "RENOMMÉ" };
        var preinstallation = Computer(Network) with { CollectedAt = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero), Origin = HardwareOrigin.WinPE };
        var other = Computer(Network) with { SerialNumber = "XYZ9876", Name = "UC2" };
        var anonymous = Computer(Network) with { SerialNumber = "To be filled by O.E.M.", Name = "UC3" };

        var merged = HardwareList.Merge([second, first, preinstallation, other, anonymous]);

        Assert.Equal([second, other, anonymous], merged.Computers);
        Assert.Equal(3, Assert.Single(merged.Models()).Computers.Count);
    }

    /// <summary>Clavier, puce de sécurité et carte Broadcom 57810 : leurs identifiants n'ont pas tous la forme <c>BUS\VEN_…</c>.</summary>
    private const string UnusualIds = """
        ID d'instance :                HID\VID_046D&PID_C31C&MI_00\7&2B1F&0&0000
        Description du périphérique :  Périphérique clavier PIH
        Nom de la classe :             Keyboard
        GUID de classe :               {4d36e96b-e325-11ce-bfc1-08002be10318}
        Nom du fabricant :             (Claviers standard)
        État :                         Démarré
        Nom du pilote :                keyboard.inf
        ID de matériel :               HID\VID_046D&PID_C31C&REV_6402&MI_00
                                       HID\VID_046D&PID_C31C&MI_00
                                       HID\VID_046D&UP:0001_U:0006
                                       HID_DEVICE_SYSTEM_KEYBOARD
                                       HID_DEVICE_UP:0001_U:0006
                                       HID_DEVICE

        ID d'instance :                ACPI\MSFT0101\1
        Description du périphérique :  Trusted Platform Module 2.0
        Nom de la classe :             SecurityDevices
        GUID de classe :               {d94ee5d8-d189-4994-83d2-f68d7d41b0e6}
        Nom du fabricant :             (Standard)
        État :                         Démarré
        Nom du pilote :                tpm.inf
        Noms des pilotes d'extension : oem4.inf
                                       oem5.inf
        ID de matériel :               ACPI\VEN_MSFT&DEV_0101
                                       ACPI\MSFT0101
                                       *MSFT0101

        ID d'instance :                EBDRV\L2ND&PCI_163D14E4&SUBSYS_10061028\5&1
        Description du périphérique :  Broadcom BCM57810
        Nom de la classe :             Net
        GUID de classe :               {4d36e972-e325-11ce-bfc1-08002be10318}
        Nom du fabricant :             Broadcom
        État :                         Démarré
        Nom du pilote :                oem7.inf
        ID de matériel :               EBDRV\L2ND&PCI_163D14E4&SUBSYS_10061028
                                       EBDRV\L2ND&PCI_163D14E4
        ID compatibles :               EBDRV\L2ND

        ID d'instance :                ROOT\NET\0000
        Description du périphérique :  TAP-Windows Adapter V9
        Nom de la classe :             Net
        GUID de classe :               {4d36e972-e325-11ce-bfc1-08002be10318}
        Nom du fabricant :             TAP-Windows Provider V9
        État :                         Démarré
        Nom du pilote :                oem9.inf
        ID de matériel :               tap0901
        Pilotes correspondants :
            Nom du pilote :            oem9.inf
            ID de périphérique correspondant : tap0901
        """;

    [Fact]
    public void PnpUtilText_KeepsIdentifiersOfEveryShape()
    {
        var devices = Import(UnusualIds).Devices;

        Assert.Equal(4, devices.Count);
        Assert.Equal(
            [@"HID\VID_046D&PID_C31C&REV_6402&MI_00", @"HID\VID_046D&PID_C31C&MI_00", @"HID\VID_046D&UP:0001_U:0006", "HID_DEVICE_SYSTEM_KEYBOARD", "HID_DEVICE_UP:0001_U:0006", "HID_DEVICE"],
            devices[0].HardwareIds);
        Assert.Empty(devices[0].CompatibleIds);
        Assert.Equal([@"ACPI\VEN_MSFT&DEV_0101", @"ACPI\MSFT0101", "*MSFT0101"], devices[1].HardwareIds);
        Assert.Equal([@"EBDRV\L2ND&PCI_163D14E4&SUBSYS_10061028", @"EBDRV\L2ND&PCI_163D14E4"], devices[2].HardwareIds);
        Assert.Equal([@"EBDRV\L2ND"], devices[2].CompatibleIds);
        Assert.True(devices[2].IsNetwork);
        Assert.All(devices, d => Assert.False(d.AreIdsDerived && d.NeedsDriver));

        // Un périphérique que Windows crée lui-même n'attend aucun pilote du constructeur.
        Assert.False(devices[3].NeedsDriver);
    }

    [Fact]
    public void NamedFields_KeepIdentifiersOfEveryShape()
    {
        const string Csv = "InstanceId,FriendlyName,HardwareID,CompatibleID\n"
            + "HID\\VID_046D&PID_C31C&MI_00\\7,Clavier,HID\\VID_046D&PID_C31C&MI_00|HID_DEVICE_SYSTEM_KEYBOARD|HID_DEVICE_UP:0001_U:0006,\n"
            + "PCI\\VEN_8086&DEV_15FB\\3,Carte,System.String[],System.String[]\n"
            + "EBDRV\\L2ND&PCI_163D14E4\\5,Broadcom,EBDRV\\L2ND&PCI_163D14E4,\n";
        const string Xml = """
            <PnpUtil><Device InstanceId="EBDRV\L2ND&amp;PCI_163D14E4\5"><ClassName>Net</ClassName>
              <HardwareIds><HardwareId>EBDRV\L2ND&amp;PCI_163D14E4</HardwareId><HardwareId>HID_DEVICE</HardwareId></HardwareIds></Device></PnpUtil>
            """;

        var devices = Import(Csv, "a.csv").Devices;
        Assert.Equal([@"HID\VID_046D&PID_C31C&MI_00", "HID_DEVICE_SYSTEM_KEYBOARD", "HID_DEVICE_UP:0001_U:0006"], devices[0].HardwareIds);
        Assert.True(devices[1].AreIdsDerived);
        Assert.Equal([@"EBDRV\L2ND&PCI_163D14E4"], devices[2].HardwareIds);
        Assert.Equal([@"EBDRV\L2ND&PCI_163D14E4", "HID_DEVICE"], Assert.Single(Import(Xml, "a.xml").Devices).HardwareIds);
    }

    [Theory]
    [InlineData(850)]
    [InlineData(1252)]
    [InlineData(65001)]
    public void PnpUtilText_RedirectedByTheCommandPrompt_KeepsItsAccents(int codePage)
    {
        var text = UnusualIds.Replace("Démarré", "Déconnecté", StringComparison.Ordinal);
        var bytes = (System.Text.CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? new UTF8Encoding(false)).GetBytes(text);

        var device = Assert.Single(HardwareImporter.Read(bytes, "pc.txt").Computers).Devices[0];

        Assert.Equal(("Périphérique clavier PIH", "Déconnecté", false), (device.Name, device.Status, device.IsPresent));
    }

    [Theory]
    [InlineData("N/A")]
    [InlineData("00000000")]
    [InlineData("123456789")]
    [InlineData("0123456789")]
    [InlineData("Chassis Serial Number")]
    [InlineData("Not Applicable")]
    [InlineData("................")]
    public void Merge_WithoutARealSerialNumber_KeepsEachComputer(string serial)
    {
        var merged = HardwareList.Merge([Computer(Network) with { Name = "PC1", SerialNumber = serial }, Computer(Storage) with { Name = "PC2", SerialNumber = serial }]);

        Assert.Equal(["PC1", "PC2"], merged.Computers.Select(c => c.Name));
    }

    [Fact]
    public void Merge_WithTheSameSerialNumber_ButAnotherModel_KeepsBoth() =>
        Assert.Equal(2, HardwareList.Merge([Computer(Network), Computer(Storage) with { Model = "Latitude 7450", Name = "B" }]).Computers.Count);

    [Fact]
    public void Folder_KeepsTheComputersWhoseFilesHaveTheSameName()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\mat\PC1\pnputil.txt", UnusualIds)
            .AddText(@"D:\mat\PC2\pnputil.txt", UnusualIds.Replace("046D", "0461", StringComparison.Ordinal))
            .AddText(@"D:\mat\PC3\autre.txt", UnusualIds);

        var library = HardwareLibrary.Read(inputs, [@"D:\mat", @"D:\mat\PC1\pnputil.txt"]);

        Assert.Equal(["PC1", "PC2", "autre"], library.List.Computers.Select(c => c.Name));
        Assert.Equal(3, library.List.Models().Count);
    }

    [Fact]
    public void Folder_TellsTheListsThatItCannotRead()
    {
        var text = new HardwareList { Computers = [Computer(Network)] }.ToJson();
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\mat\pc1.materiel.json", text)
            .AddText(@"D:\mat\pc2.materiel.json", text[..(text.Length / 2)])
            .AddText(@"D:\mat\pc3.nfo", "coupé")
            .AddText(@"D:\mat\lisezmoi.txt", "bonjour");

        var library = HardwareLibrary.Read(inputs, [@"D:\mat"]);

        Assert.Single(library.List.Computers);
        Assert.Equal([@"D:\mat\pc2.materiel.json", @"D:\mat\pc3.nfo"], library.Problems.Select(p => p.Path));
        Assert.Contains(library.Notes, n => n.Path == @"D:\mat\lisezmoi.txt");
    }

    [Theory]
    [InlineData(@"ACPI\VEN_INT&DEV_34C5\0", new[] { @"ACPI\VEN_INT&DEV_34C5", @"ACPI\INT34C5", "*INT34C5" })]
    [InlineData(@"ACPI\INT34C5\0", new[] { @"ACPI\INT34C5", "*INT34C5" })]
    [InlineData(@"USB\VID_0BDA&PID_8153&MI_00\6&1", new[] { @"USB\VID_0BDA&PID_8153&MI_00" })]
    [InlineData(@"HID\VID_06CB&PID_CE67&COL01\5&1", new[] { @"HID\VID_06CB&PID_CE67&COL01" })]
    public void DerivedIdentifiers_AreCertain(string instance, string[] expected) => Assert.Equal(expected, DeviceIds.FromInstance(instance).Hardware);
}
