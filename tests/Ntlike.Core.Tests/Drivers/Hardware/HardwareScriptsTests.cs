using System.Globalization;
using System.Text;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Drivers.Hardware;
using Ntlike.Core.Imaging;
using Ntlike.Core.Tests.Deployment.Disks;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Drivers.Hardware;

/// <summary>Relevés du matériel exécutés avec un inventaire simulé, puis relus par l'import.</summary>
public sealed class HardwareScriptsTests
{
    private const string FakeComputer = """
        function Get-NtlikeInstance { 'PCI\VEN_8086&DEV_15FB\3&1'; 'USB\VID_046D&PID_C31C\5&2'; 'PCI\VEN_1234&DEV_0001\9'; 'ROOT\SANS_ID\0000' }
        function Get-NtlikeKey {
            param([string]$Path)
            switch ($Path) {
                'SYSTEM\CurrentControlSet\Enum\PCI\VEN_8086&DEV_15FB\3&1' { [pscustomobject]@{ HardwareID = @('PCI\VEN_8086&DEV_15FB&REV_20', 'PCI\VEN_8086&DEV_15FB'); CompatibleIDs = @('PCI\CC_0200'); ClassGUID = '{4d36e972}'; Driver = '{4d36e972}\0001'; DeviceDesc = '@oem3.inf,%x%;Intel(R) Ethernet' } }
                'SYSTEM\CurrentControlSet\Enum\USB\VID_046D&PID_C31C\5&2' { [pscustomobject]@{ HardwareID = 'USB\VID_046D&PID_C31C'; DeviceDesc = 'Clavier USB'; ClassGUID = '{4d36e96b}' } }
                'SYSTEM\CurrentControlSet\Control\Class\{4d36e972}' { [pscustomobject]@{ Class = 'Net' } }
                'SYSTEM\CurrentControlSet\Control\Class\{4d36e96b}' { [pscustomobject]@{ Class = 'Keyboard' } }
                'SYSTEM\CurrentControlSet\Control\Class\{4d36e972}\0001' { [pscustomobject]@{ InfPath = 'oem3.inf'; ProviderName = 'Intel'; DriverVersion = '12.19.2.45'; DriverDate = '6-30-2021' } }
                'HARDWARE\DESCRIPTION\System\BIOS' { [pscustomobject]@{ SystemManufacturer = 'Dell Inc.'; SystemProductName = 'Latitude 5450 '; SystemSKU = '0CB2'; BaseBoardProduct = '0ABCDE' } }
                'SYSTEM\CurrentControlSet\Control\Session Manager\Environment' { [pscustomobject]@{ PROCESSOR_ARCHITECTURE = 'AMD64' } }
            }
        }
        function Get-NtlikeCim {
            param([string]$Class, [string]$Namespace)
            switch ($Class) {
                'Win32_PnPEntity' {
                    [pscustomobject]@{ PNPDeviceID = 'PCI\VEN_8086&DEV_15FB\3&1'; Name = 'Intel(R) Ethernet I219-LM'; ConfigManagerErrorCode = 0; Status = 'OK'; PNPClass = 'Net'; Manufacturer = 'Intel' }
                    [pscustomobject]@{ PNPDeviceID = 'PCI\VEN_1234&DEV_0001\9'; Name = 'Contrôleur « é »'; ConfigManagerErrorCode = 28; Status = 'Error'; HardwareID = @('PCI\VEN_1234&DEV_0001&REV_01', 'PCI\VEN_1234&DEV_0001'); CompatibleID = @('PCI\CC_0780') }
                }
                'Win32_BIOS' { [pscustomobject]@{ SerialNumber = 'ABC1234' } }
                'Win32_OperatingSystem' { [pscustomobject]@{ BuildNumber = '26200' } }
                'Win32_DiskDrive' {
                    [pscustomobject]@{ Index = 1; Model = 'SanDisk Ultra'; Size = 32000000000; InterfaceType = 'USB'; PNPDeviceID = 'USBSTOR\DISK'; MediaType = 'Removable Media'; SerialNumber = 'U1'; Partitions = 1 }
                    [pscustomobject]@{ Index = 0; Model = 'PC801 NVMe'; Size = 512110190592; InterfaceType = 'SCSI'; PNPDeviceID = 'SCSI\DISK&VEN_NVME'; MediaType = 'Fixed'; SerialNumber = 'ACE4_2E00_1.'; Partitions = 3 }
                }
                'MSFT_Disk' { [pscustomobject]@{ Number = 0; BusType = 17; SerialNumber = 'ACE4_2E00_1.'; NumberOfPartitions = 4 } }
                'MSFT_PhysicalDisk' { [pscustomobject]@{ DeviceId = '0'; MediaType = 4; SerialNumber = 'ACE4_2E00_1'; AdapterSerialNumber = 'S0MEADAPTER ' } }
            }
        }
        """;

    /// <summary>Le script, avec les lectures de Windows remplacées juste avant leur emploi.</summary>
    private static string Simulated(string script)
    {
        const string Start = "$system = @(";
        Assert.Contains(Start, script, StringComparison.Ordinal);
        return script.Replace(Start, FakeComputer + "\n" + Start, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportScript_IsValidPowerShell()
    {
        ScriptChecks.AssertPowerShell51(HardwareScripts.Export());
        Assert.DoesNotContain("@@", HardwareScripts.Export(), StringComparison.Ordinal);
    }

    [PowerShellFact]
    public void ExportScript_WritesAListThatTheImportReads()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-hardware-").FullName;
        try
        {
            var path = Path.Combine(folder, "poste" + HardwareList.Extension);
            var result = PwshRunner.Run("& ([scriptblock]::Create(@'\n" + Simulated(HardwareScripts.Export()) + "\n'@)) -Path '" + path + "'");
            Assert.True(result.Succeeded, result.Output);

            var import = HardwareImporter.Read(File.ReadAllBytes(path), path);
            var computer = Assert.Single(import.Computers);
            Assert.Equal(("NTLike", "Dell Latitude 5450", "0CB2", "ABC1234", ImageArchitecture.Amd64, 26200), (import.Format, computer.ModelName, computer.Sku, computer.SerialNumber, computer.Architecture, computer.Build));
            Assert.Equal(HardwareOrigin.Windows, computer.Origin);

            Assert.Equal(["Contrôleur « é »", "Intel(R) Ethernet I219-LM", "Clavier USB"], computer.Devices.Select(d => d.Name));
            var (missing, network, keyboard) = (computer.Devices[0], computer.Devices[1], computer.Devices[2]);
            Assert.Equal((28, true, null), (missing.Problem, missing.IsPresent, missing.DriverInf));
            Assert.Equal([@"PCI\VEN_1234&DEV_0001&REV_01", @"PCI\VEN_1234&DEV_0001"], missing.HardwareIds);
            Assert.Equal(("Net", "oem3.inf", "Intel", "12.19.2.45", new DateOnly(2021, 6, 30)), (network.Class, network.DriverInf, network.DriverProvider, network.DriverVersion, network.DriverDate));
            Assert.Equal([@"PCI\CC_0200"], network.CompatibleIds);
            Assert.Equal((false, "Keyboard"), (keyboard.IsPresent, keyboard.Class));
            Assert.Equal([@"USB\VID_046D&PID_C31C"], keyboard.HardwareIds);

            Assert.Equal([0, 1], computer.Disks.Select(d => d.Number));
            Assert.Equal(("NVMe", DiskMediaKind.Ssd, false, 4, 512110190592L), (computer.Disks[0].Bus, computer.Disks[0].Media, computer.Disks[0].IsRemovable, computer.Disks[0].PartitionCount, computer.Disks[0].SizeBytes));
            Assert.Equal(["ACE4_2E00_1", "S0MEADAPTER"], computer.Disks[0].SerialNumbers);
            Assert.Equal(("USB", true), (computer.Disks[1].Bus, computer.Disks[1].IsRemovable));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [PowerShellFact]
    public void MissingDrivers_AreListedWithTheirIdentifiers()
    {
        var result = PwshRunner.Run(HardwareScripts.Devices() + "\n" + FakeComputer + "\n[Console]::OutputEncoding = [Text.Encoding]::UTF8\nGet-NtlikeMissingDriver | ForEach-Object { '{0}|{1}|{2}|{3}' -f $_.Name, $_.Id, ($_.HardwareIds -join ','), ($_.CompatibleIds -join ',') }");
        Assert.True(result.Succeeded, result.Output);
        Assert.Equal(@"Contrôleur « é »|PCI\VEN_1234&DEV_0001|PCI\VEN_1234&DEV_0001&REV_01,PCI\VEN_1234&DEV_0001|PCI\CC_0780", result.Output.Trim());
    }

    [Fact]
    public void WinPEScript_IsAscii_AndReadsTheDisksLikeTheRule()
    {
        var script = HardwareScripts.WinPE();
        Assert.All(script, c => Assert.True(c is '\r' or '\n' or '\t' or (>= ' ' and <= '~'), $"U+{(int)c:X4}"));
        Assert.DoesNotContain("@@", script, StringComparison.Ordinal);
        Assert.Contains("Sub ReadDisks\r\n", script, StringComparison.Ordinal);
        Assert.DoesNotContain("partition.txt", script, StringComparison.Ordinal);
    }

    /// <summary>La lecture des disques vient d'un autre script : ses variables et ses fonctions aussi.</summary>
    [Fact]
    public void WinPEScript_DeclaresEveryName() => Assert.Empty(VbScriptNames.Problems(HardwareScripts.WinPE()));

    [CscriptFact]
    public void WinPEScript_WritesAListThatTheImportReads()
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-winpe-").FullName;
        try
        {
            var script = HardwareScripts.WinPE();
            var start = script.IndexOf("'#inventory", StringComparison.Ordinal);
            var end = script.IndexOf("'#end", StringComparison.Ordinal);
            script = script[..start] + Inventory().ReplaceLineEndings("\r\n") + script[end..];

            // Les objets simulés n'ont pas la collection de propriétés de WMI.
            const string Read = "item.Properties_(name).Value";
            Assert.Contains(Read, script, StringComparison.Ordinal);
            script = script.Replace(Read, "item.Item(name)", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(folder, "materiel.vbs"), script, Encoding.ASCII);
            var native = WindowsPrograms.PathOf(folder);
            var (code, output) = WindowsPrograms.Run(WindowsPrograms.Cscript!, ["//Nologo", "//E:vbscript", native + "\\materiel.vbs", native, "Z:"]);

            Assert.True(code == 0, output);
            var path = Path.Combine(folder, "Latitude-5450_001122334455" + HardwareList.Extension);
            Assert.True(File.Exists(path), output + string.Join(", ", Directory.GetFiles(folder)));
            var import = HardwareImporter.Read(File.ReadAllBytes(path), path);
            var computer = Assert.Single(import.Computers);
            Assert.Equal(("Dell Latitude 5450", "ABC1234", "001122334455", HardwareOrigin.WinPE, ImageArchitecture.Amd64), (computer.ModelName, computer.SerialNumber, computer.Name, computer.Origin, computer.Architecture));
            var device = Assert.Single(computer.Devices);
            Assert.Equal(("Carte réseau \"é\"", "oem3.inf", 0), (device.Name, device.DriverInf, device.Problem));
            Assert.Equal([@"PCI\VEN_8086&DEV_15FB&REV_20", @"PCI\VEN_8086&DEV_15FB"], device.HardwareIds);
            Assert.Equal([@"PCI\CC_0200"], device.CompatibleIds);
            var disk = Assert.Single(computer.Disks);
            Assert.Equal(("PC801 NVMe", "NVMe", DiskMediaKind.Ssd, 512110190592L, false), (disk.Model, disk.Bus, disk.Media, disk.SizeBytes, disk.IsRemovable));
            Assert.Equal(["ACE4"], disk.SerialNumbers);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Inventaire simulé : classe à propriétés nommées, comme WMI.</summary>
    private static string Inventory()
    {
        var s = new StringBuilder("Class Obj\n");
        string[] properties =
        [
            "Index", "Model", "Size", "SerialNumber", "BytesPerSector", "PNPDeviceID", "MediaType", "InterfaceType", "Name", "PNPClass", "ClassGuid", "Manufacturer", "Status", "ConfigManagerErrorCode",
            "HardwareID", "CompatibleID", "IPEnabled", "MACAddress",
        ];
        foreach (var property in properties)
        {
            s.Append("  Public ").Append(property).Append('\n');
        }

        s.Append("  Public Function Item(wanted)\n    Select Case wanted\n");
        foreach (var property in properties)
        {
            s.Append(CultureInfo.InvariantCulture, $"      Case \"{property}\" Item = {property}\n");
        }

        s.Append("    End Select\n  End Function\nEnd Class\n");
        s.Append("""""
            Function Instances(space, className)
              Dim o
              Instances = Null
              Set o = New Obj
              Select Case className
                Case "Win32_DiskDrive"
                  o.Index = 0
                  o.Model = "PC801 NVMe"
                  o.Size = "512110190592"
                  o.SerialNumber = "ACE4."
                  o.BytesPerSector = 512
                  o.PNPDeviceID = "SCSI\DISK&VEN_NVME&PROD_PC801"
                  o.MediaType = "Fixed hard disk media"
                  o.InterfaceType = "SCSI"
                  Instances = Array(o)
                Case "Win32_BIOS"
                  o.SerialNumber = "ABC1234"
                  Instances = Array(o)
                Case "Win32_NetworkAdapterConfiguration"
                  o.IPEnabled = True
                  o.MACAddress = "00:11:22:33:44:55"
                  Instances = Array(o)
                Case "Win32_PnPEntity"
                  o.PNPDeviceID = "PCI\VEN_8086&DEV_15FB\3&1"
                  o.ConfigManagerErrorCode = 0
                  o.HardwareID = Array("PCI\VEN_8086&DEV_15FB&REV_20", "PCI\VEN_8086&DEV_15FB")
                  o.CompatibleID = Array("PCI\CC_0200")
                  o.Name = "Carte r" & Chr(233) & "seau """ & Chr(233) & """"
                  Instances = Array(o)
              End Select
            End Function
            Function FileFound(path)
              FileFound = False
            End Function
            Function DriveReady(letter)
              DriveReady = True
            End Function
            Function RegistryValue(name)
              RegistryValue = ""
              Select Case name
                Case "HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemManufacturer" RegistryValue = "Dell Inc."
                Case "HKLM\HARDWARE\DESCRIPTION\System\BIOS\SystemProductName" RegistryValue = "Latitude 5450"
                Case "HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment\PROCESSOR_ARCHITECTURE" RegistryValue = "AMD64"
                Case "HKLM\SYSTEM\CurrentControlSet\Enum\PCI\VEN_8086&DEV_15FB\3&1\Driver" RegistryValue = "{4d36e972}\0001"
                Case "HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e972}\0001\InfPath" RegistryValue = "oem3.inf"
              End Select
            End Function

            """"");
        return s.ToString();
    }
}
