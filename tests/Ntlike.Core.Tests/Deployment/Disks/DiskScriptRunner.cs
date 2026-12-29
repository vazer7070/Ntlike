using System.Diagnostics;
using System.Globalization;
using System.Text;
using Ntlike.Core.Deployment.Disks;

namespace Ntlike.Core.Tests.Deployment.Disks;

/// <summary>
/// Programmes de Windows employés par les tests : ceux du système, ou ceux que désignent <c>NTLIKE_CSCRIPT</c> et
/// <c>NTLIKE_CMD</c> (ex. des scripts qui les lancent dans Wine).
/// </summary>
internal static class WindowsPrograms
{
    /// <summary>cscript avec VBScript ; null = absent.</summary>
    public static string? Cscript { get; } = Find("NTLIKE_CSCRIPT", "cscript.exe", "vbscript.dll");

    /// <summary>cmd.exe ; null = absent.</summary>
    public static string? Cmd { get; } = Find("NTLIKE_CMD", "cmd.exe", "cmd.exe");

    /// <summary>Chemin vu par ces programmes.</summary>
    public static string PathOf(string path) => OperatingSystem.IsWindows() ? path : "Z:" + path.Replace('/', '\\');

    public static (int Code, string Output) Run(string program, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(120_000));
        return (process.ExitCode, output + errors.Result);
    }

    private static string? Find(string variable, string program, string library)
    {
        if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } chosen)
        {
            return chosen;
        }

        var native = Path.Combine(Environment.SystemDirectory, program);
        return OperatingSystem.IsWindows() && File.Exists(native) && File.Exists(Path.Combine(Environment.SystemDirectory, library)) ? native : null;
    }
}

/// <summary>Test qui exécute un script VBScript.</summary>
public sealed class CscriptFactAttribute : FactAttribute
{
    public CscriptFactAttribute() => Skip = WindowsPrograms.Cscript is null ? "cscript absent : définissez NTLIKE_CSCRIPT." : null;
}

/// <summary>Test qui exécute un script de commandes.</summary>
public sealed class CmdFactAttribute : FactAttribute
{
    public CmdFactAttribute() => Skip = WindowsPrograms.Cmd is null ? "cmd.exe absent : définissez NTLIKE_CMD." : null;
}

/// <summary>Disque simulé, tel que WMI le décrit.</summary>
internal sealed record FakeDisk(int Index, string Model, double SizeGb)
{
    public int Bus { get; init; } = 11;

    /// <summary>Bus de MSFT_PhysicalDisk : 3 = plateaux, 4 = SSD, 0 = inconnu.</summary>
    public int Media { get; init; }

    public string Serial { get; init; } = "S1";

    public string InterfaceType { get; init; } = "IDE";

    public string MediaType { get; init; } = "Fixed hard disk media";

    public string Pnp { get; init; } = @"SCSI\DISK&VEN_ATA";

    public int Sector { get; init; } = 512;

    public bool ReadOnly { get; init; }

    public string UniqueId { get; init; } = "id";

    /// <summary>Présent dans l'inventaire du stockage (MSFT_Disk).</summary>
    public bool InStorage { get; init; } = true;

    /// <summary>Présent dans Win32_DiskDrive.</summary>
    public bool InWin32 { get; init; } = true;

    public bool IsMbr { get; init; }

    public IReadOnlyList<FakePartition> Partitions { get; init; } = [];

    public long Bytes => (long)(SizeGb * 1e9);

    public static FakeDisk Usb(int index) => new(index, "SanDisk Ultra", 32) { Bus = 7, InterfaceType = "USB", MediaType = "Removable Media", Pnp = @"USBSTOR\DISK&VEN_SANDISK" };

    public static FakeDisk Nvme(int index, double size = 512) => new(index, "SAMSUNG MZVL2512HCJQ", size) { Bus = 17, Media = 4, InterfaceType = "SCSI", Pnp = @"SCSI\DISK&VEN_NVME&PROD_SAMSUNG" };

    public static FakeDisk Reader(int index) => new(index, "Generic- SD/MMC", 0) { Bus = 7, InterfaceType = "USB", MediaType = "Removable Media", Pnp = @"USBSTOR\DISK&VEN_GENERIC" };
}

/// <summary>Partition simulée.</summary>
internal sealed record FakePartition(int Number, double SizeGb, string Gpt = FakePartition.Basic)
{
    public const string Basic = "{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}";
    public const string Efi = "{c12a7328-f81f-11d2-ba4b-00a0c93ec93b}";
    public const string Msr = "{e3c9e316-0b5c-4db8-817d-f92df00215ae}";
    public const string Recovery = "{de94bba4-06d1-4d40-a16a-bfd50179d6ac}";

    public string? Letter { get; init; }

    /// <summary>Contient Windows.</summary>
    public bool Windows { get; init; }

    /// <summary>Volume illisible (BitLocker verrouillé).</summary>
    public bool Locked { get; init; }

    public string Type { get; init; } = "GPT: Basic Data";

    public int Mbr { get; init; }

    public bool Active { get; init; }

    public string Offset => (Number * 1048576L).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Résultat de <c>disks.vbs</c>.</summary>
internal sealed record DiskScriptResult(int Code, string Output, string? Disk, string? Partition)
{
    /// <summary>Motif de la décision (dernière ligne).</summary>
    public string Reason => Output.TrimEnd().Split('\n')[^1].Trim();
}

/// <summary>Exécute <c>disks.vbs</c> avec un inventaire simulé à la place de WMI.</summary>
internal static class DiskScriptRunner
{
    public static string PartitionScript { get; } = "rem Kit\r\nselect disk 0\r\nclean\r\nconvert gpt\r\nexit\r\n";

    /// <param name="options">Règle.</param>
    /// <param name="disks">Disques du poste.</param>
    /// <param name="number">Numéro de la règle.</param>
    /// <param name="requiredGb">Taille nécessaire.</param>
    /// <param name="source">Lettre du support.</param>
    /// <param name="asked">Numéro tapé.</param>
    /// <param name="storage">L'inventaire du stockage répond.</param>
    /// <param name="uefi">Poste démarré en UEFI.</param>
    /// <param name="efiSizeMb">Partition EFI.</param>
    /// <param name="partitionScript">Script diskpart du partage.</param>
    /// <param name="diskpart">Sans l'inventaire du stockage : diskpart décrit les partitions.</param>
    /// <param name="files">Fichiers présents.</param>
    public static DiskScriptResult Run(
        TargetDiskOptions options,
        IReadOnlyList<FakeDisk> disks,
        int number = 0,
        int requiredGb = 0,
        string source = "Z:",
        int? asked = null,
        bool storage = true,
        bool uefi = true,
        int efiSizeMb = 300,
        string? partitionScript = null,
        bool diskpart = true,
        params string[] files)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-disks-").FullName;
        try
        {
            var script = TargetDiskScript.Build(options, number, efiSizeMb, hasRecovery: true);
            var start = script.IndexOf("'#inventory", StringComparison.Ordinal);
            var end = script.IndexOf("'#end", StringComparison.Ordinal);
            Assert.True(start > 0 && end > start);
            script = script[..start] + Fake(disks, storage, uefi, files).ReplaceLineEndings("\r\n") + script[end..];
            Assert.Contains("cmd.exe /c diskpart.exe /s ", script, StringComparison.Ordinal);
            script = script.Replace("cmd.exe /c diskpart.exe /s ", "cmd.exe /c " + WindowsPrograms.PathOf(folder) + "\\diskpart.cmd ", StringComparison.Ordinal);
            WriteDiskpart(folder, diskpart ? disks : []);
            File.WriteAllText(Path.Combine(folder, "disks.vbs"), script, Encoding.Latin1);
            File.WriteAllText(Path.Combine(folder, "source.txt"), partitionScript ?? PartitionScript, Encoding.ASCII);
            var native = WindowsPrograms.PathOf(folder);
            var arguments = new List<string> { "//Nologo", "//E:vbscript", native + "\\disks.vbs", native, native + "\\source.txt", source, requiredGb.ToString(CultureInfo.InvariantCulture) };
            if (asked is { } typed)
            {
                arguments.Add(typed.ToString(CultureInfo.InvariantCulture));
            }

            var (code, output) = WindowsPrograms.Run(WindowsPrograms.Cscript!, arguments);
            string? Read(string name) => File.Exists(Path.Combine(folder, name)) ? File.ReadAllText(Path.Combine(folder, name)) : null;
            return new DiskScriptResult(code, output, Read("disk.txt"), Read("partition.txt"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>diskpart remplacé par un script qui rend la liste des partitions d'un disque, ou leur détail, comme le vrai le fait en français.</summary>
    private static void WriteDiskpart(string folder, IReadOnlyList<FakeDisk> disks)
    {
        File.WriteAllText(
            Path.Combine(folder, "diskpart.cmd"),
            "@echo off\r\nfor /f \"usebackq tokens=1-3\" %%A in (\"%~1\") do if \"%%A %%B\"==\"select disk\" set NTL_D=%%C\r\nset NTL_K=list\r\nfind \"detail\" \"%~1\" >nul && set NTL_K=detail\r\n"
                + "if not exist \"%~dp0%NTL_K%-%NTL_D%.out\" exit /b 1\r\ntype \"%~dp0%NTL_K%-%NTL_D%.out\"\r\nexit /b 0\r\n",
            Encoding.ASCII);
        const string Header = "\r\nMicrosoft DiskPart version 10.0.26100.1150\r\n\r\nCopyright (C) Microsoft Corporation.\r\nSur l'ordinateur : MININT-1A2B3C\r\n\r\nLe disque 0 est maintenant le disque s\u0082lectionn\u0082.\r\n\r\n";
        foreach (var disk in disks)
        {
            var list = new StringBuilder(Header);
            var detail = new StringBuilder(Header);
            if (disk.Partitions.Count == 0)
            {
                list.Append("Il n'y a pas de partitions sur ce disque.\r\n");
            }
            else
            {
                list.Append("  N\u00f8 partition   Type              Taille   D\u0082calage\r\n  -------------  ----------------  -------  --------\r\n");
            }

            foreach (var p in disk.Partitions)
            {
                list.Append(CultureInfo.InvariantCulture, $"  Partition {p.Number}    Principale         {p.SizeGb:0} G octets  {p.Number} M octets\r\n");
                detail.Append(CultureInfo.InvariantCulture, $"La partition {p.Number} est maintenant la partition s\u0082lectionn\u0082e.\r\n\r\nPartition {p.Number}\r\n");
                detail.Append(disk.IsMbr
                    ? $"Type  : {p.Mbr:X2}\r\nMasqu\u0082 : Non\r\nActif  : {(p.Active ? "Oui" : "Non")}\r\n"
                    : $"Type    : {p.Gpt.Trim('{', '}')}\r\nMasqu\u0082  : Non\r\nRequis: Non\r\nAttrib  : 0000000000000000\r\n");
                detail.Append(CultureInfo.InvariantCulture, $"D\u0082calage en octets : {p.Offset}\r\n\r\n  N\u00f8 volume   Ltr  Nom          Fs     Type        Taille   Statut     Info\r\n  ----------  ---  -----------  -----  ----------  -------  ---------  --------\r\n* Volume {p.Number}     {p.Letter ?? " "}   Donnees      NTFS   Partition    {p.SizeGb:0} G   Sain\r\n\r\n");
            }

            File.WriteAllText(Path.Combine(folder, $"list-{disk.Index}.out"), list.ToString(), Encoding.Latin1);
            File.WriteAllText(Path.Combine(folder, $"detail-{disk.Index}.out"), detail.ToString(), Encoding.Latin1);
        }
    }

    private static string Fake(IReadOnlyList<FakeDisk> disks, bool storage, bool uefi, string[] files)
    {
        // Une seule variable par ligne : le VBScript de Wine s'arrête sur une liste.
        var s = new StringBuilder("Class Obj\n");
        foreach (var property in (string[])
        [
            "Index", "Model", "Size", "SerialNumber", "BytesPerSector", "PNPDeviceID", "MediaType", "InterfaceType", "Number", "FriendlyName",
            "LogicalSectorSize", "NumberOfPartitions", "PartitionStyle", "BusType", "IsOffline", "IsReadOnly", "UniqueId", "DeviceId",
            "AdapterSerialNumber", "DiskIndex", "Type_", "DiskNumber", "PartitionNumber", "DriveLetter", "GptType", "MbrType", "IsActive",
            "Antecedent", "Dependent", "StartingOffset", "BootPartition",
        ])
        {
            s.Append("  Public ").Append(property).Append('\n');
        }

        // « Type » est réservé : le VBScript de Windows veut des crochets, celui de Wine les refuse.
        var type = OperatingSystem.IsWindows() ? "[Type]" : "Type";
        s.Append($"  Public Property Get {type}\n    {type} = Type_\n  End Property\nEnd Class\n");
        s.Append("Function Instances(space, className)\n  Dim o, list\n  Set list = CreateObject(\"Scripting.Dictionary\")\n  Instances = Null\n  Select Case className\n");
        void Class(string name, IEnumerable<Dictionary<string, object?>> items, bool present = true)
        {
            s.Append("  Case \"").Append(name).Append("\"\n");
            if (!present)
            {
                return;
            }

            var all = items.ToList();
            if (all.Count == 0)
            {
                s.Append("    Instances = Array()\n");
                return;
            }

            foreach (var item in all)
            {
                s.Append("    Set o = New Obj\n");
                foreach (var (property, value) in item)
                {
                    s.Append("    o.").Append(property).Append(" = ").Append(value switch
                    {
                        null => "Null",
                        bool b => b ? "True" : "False",
                        int n => n.ToString(CultureInfo.InvariantCulture),
                        _ => TargetDiskScript.Literal((string)value),
                    }).Append('\n');
                }

                s.Append("    list.Add list.Count, o\n");
            }

            s.Append("    Instances = list.Items\n");
        }

        Class("Win32_DiskDrive", disks.Where(d => d.InWin32).Select(d => new Dictionary<string, object?>
        {
            ["Index"] = d.Index,
            ["Model"] = d.Model,
            ["Size"] = d.Bytes == 0 ? null : d.Bytes.ToString(CultureInfo.InvariantCulture),
            ["SerialNumber"] = d.Serial + " ",
            ["BytesPerSector"] = d.Sector,
            ["PNPDeviceID"] = d.Pnp,
            ["MediaType"] = d.MediaType,
            ["InterfaceType"] = d.InterfaceType,
        }));
        Class("MSFT_Disk", disks.Where(d => d.InStorage).Select(d => new Dictionary<string, object?>
        {
            ["Number"] = d.Index,
            ["FriendlyName"] = d.Model,
            ["Size"] = d.Bytes.ToString(CultureInfo.InvariantCulture),
            ["SerialNumber"] = d.Serial,
            ["LogicalSectorSize"] = d.Sector,
            ["NumberOfPartitions"] = d.Partitions.Count,
            ["PartitionStyle"] = d.Partitions.Count == 0 ? 0 : d.IsMbr ? 1 : 2,
            ["BusType"] = d.Bus,
            ["IsOffline"] = false,
            ["IsReadOnly"] = d.ReadOnly,
            ["UniqueId"] = d.UniqueId,
        }), storage);
        Class("MSFT_PhysicalDisk", disks.Select(d => new Dictionary<string, object?>
        {
            ["DeviceId"] = d.Index.ToString(CultureInfo.InvariantCulture),
            ["MediaType"] = d.Media,
            ["SerialNumber"] = d.Serial,
            ["AdapterSerialNumber"] = d.Serial,
        }), storage);
        Class("Win32_DiskPartition", disks.SelectMany(d => d.Partitions.Where(p => p.Gpt != FakePartition.Msr).Select(p => new Dictionary<string, object?>
        {
            ["DiskIndex"] = d.Index,
            ["Type_"] = p.Type,
            ["DeviceId"] = $"Disk #{d.Index}, Partition #{p.Number - 1}",
            ["StartingOffset"] = p.Offset,
            ["Size"] = ((long)(p.SizeGb * 1e9)).ToString(CultureInfo.InvariantCulture),
            ["BootPartition"] = p.Active,
        })));
        Class("MSFT_Partition", disks.SelectMany(d => d.Partitions.Select(p => new Dictionary<string, object?>
        {
            ["DiskNumber"] = d.Index,
            ["PartitionNumber"] = p.Number,
            ["DriveLetter"] = p.Letter is null ? 0 : (int)p.Letter[0],
            ["GptType"] = d.IsMbr ? null : p.Gpt,
            ["MbrType"] = d.IsMbr ? p.Mbr : null,
            ["IsActive"] = p.Active,
            ["Size"] = ((long)(p.SizeGb * 1e9)).ToString(CultureInfo.InvariantCulture),
        })), storage);
        Class("Win32_LogicalDiskToPartition", disks.SelectMany(d => d.Partitions.Where(p => p.Letter is not null).Select(p => new Dictionary<string, object?>
        {
            ["Antecedent"] = $"\\\\PC\\root\\cimv2:Win32_DiskPartition.DeviceID=\"Disk #{d.Index}, Partition #{p.Number - 1}\"",
            ["Dependent"] = $"\\\\PC\\root\\cimv2:Win32_LogicalDisk.DeviceID=\"{p.Letter}:\"",
        })));
        s.Append("  End Select\nEnd Function\n");

        var partitions = disks.SelectMany(d => d.Partitions).Where(p => p.Letter is not null).ToList();
        var found = files.Concat(partitions.Where(p => p.Windows).Select(p => p.Letter + @":\Windows\System32\config\SYSTEM"));
        s.Append("Function FileFound(path)\n  FileFound = InStr(").Append(TargetDiskScript.Literal("|" + string.Join('|', found) + "|")).Append(", \"|\" & path & \"|\") > 0\nEnd Function\n");
        var locked = string.Join('|', partitions.Where(p => p.Locked).Select(p => p.Letter + ":"));
        s.Append("Function DriveReady(letter)\n  DriveReady = InStr(").Append(TargetDiskScript.Literal("|" + locked + "|")).Append(", \"|\" & letter & \"|\") = 0\nEnd Function\n");
        s.Append("Function RegistryValue(name)\n  RegistryValue = \"\"\n  If InStr(name, \"PEFirmwareType\") > 0 Then RegistryValue = \"").Append(uefi ? '2' : '1').Append("\"\nEnd Function\n");
        return s.ToString();
    }
}
