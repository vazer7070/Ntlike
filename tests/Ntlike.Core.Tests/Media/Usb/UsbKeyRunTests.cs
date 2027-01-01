using System.Security.Cryptography;
using Ntlike.Core.Execution;
using Ntlike.Core.Media.Usb;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Execution;
using TestTools = Ntlike.Core.Tests.TestSupport.TestTools;

namespace Ntlike.Core.Tests.Media.Usb;

/// <summary>Exécution du plan : progression, annulation et, sur un Windows de CI, vrai disque.</summary>
public sealed class UsbKeyRunTests
{
    [Fact]
    public async Task Cancelled_copy_dismounts_the_iso_and_keeps_the_unfinished_label()
    {
        using var cancellation = new CancellationTokenSource();
        var scripts = new List<string>();
        var runner = new FakeProcessRunner().OnAsync(_ => true, (request, output, token) =>
        {
            scripts.Add(request.Arguments);
            if (request.Arguments.Contains("copy", StringComparison.Ordinal))
            {
                output?.Invoke("[12.5%]");
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }

            return Task.FromResult(FakeProcessRunner.Ok());
        });
        var plan = UsbKeyPlanner.BuildPlan(UsbTestData.Request(@"D:\Win11.iso"), TestTools.System32());
        var observer = new RecordingObserver();

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), TestTools.System32()).ExecuteAsync(plan, null, observer, cancellation.Token);

        Assert.True(result.Cancelled);
        Assert.Equal("usb:copy", result.FailedStepId);
        Assert.Equal("usb:source", result.ResumeStepId);
        Assert.Empty(result.RollbackErrors);

        // Lecture, formatage, copie interrompue, puis démontage : jamais l'étiquette définitive.
        Assert.Equal(4, scripts.Count);
    }

    /// <summary>Disque virtuel effacé, partitionné et rempli par les scripts du plan, avec Windows PowerShell 5.1 et diskpart.</summary>
    [Fact]
    public void Real_disk_becomes_a_key_on_windows_ci()
    {
        if (!OperatingSystem.IsWindows() || !Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("CI") != "true")
        {
            return;
        }

        var root = Directory.CreateTempSubdirectory("ntlike-usb-");
        var vhd = Path.Combine(root.FullName, "cle.vhdx");
        try
        {
            foreach (var name in new[] { "bootmgr", @"efi\boot\bootx64.efi", @"sources\boot.wim", @"sources\install.wim", @"sources\été.txt" })
            {
                var path = Path.Combine(root.FullName, "image", name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, name);
            }

            File.WriteAllText(Path.Combine(root.FullName, "disque.txt"), $"create vdisk file=\"{vhd}\" maximum=6144 type=expandable\r\n");
            Run($"diskpart /s '{Path.Combine(root.FullName, "disque.txt")}'\r\nif ($LASTEXITCODE -ne 0) {{ throw 'diskpart' }}\r\nMount-DiskImage -ImagePath '{vhd}' -NoDriveLetter | Out-Null\r\n");

            foreach (var layout in Enum.GetValues<UsbKeyLayout>().Where(l => l != UsbKeyLayout.Raw))
            {
                var disk = Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.BusName == "File Backed Virtual" && d.SizeBytes == 6144L * 1024 * 1024);
                var plan = UsbKeyPlanner.BuildPlan(new UsbKeyRequest
                {
                    Source = Path.Combine(root.FullName, "image"),
                    Disk = disk,
                    Label = "ESSAI",
                    Layout = layout,
                    WorkspaceRoot = Path.Combine(root.FullName, "travail"),
                });
                Directory.CreateDirectory(Path.Combine(root.FullName, "travail", "Temp", "usb"));
                foreach (var script in plan.AllActions.OfType<PowerShellAction>())
                {
                    Run(script.Script);
                }

                var done = Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.Number == disk.Number);
                var volumes = done.Partitions.Where(p => p.Letter is not null).ToList();
                Assert.Equal(layout == UsbKeyLayout.Fat32Ntfs ? ["FAT32", "NTFS"] : ["FAT32"], volumes.Select(v => v.FileSystem));
                Assert.All(volumes, v => Assert.Equal("ESSAI", v.Label));
                Assert.All(volumes, v => Assert.Equal(UsbVolumeContent.Setup, v.Content));
                Assert.Equal(@"sources\été.txt", File.ReadAllText(volumes[^1].Letter + @":\sources\été.txt"));
                Assert.NotEqual(disk.DiskId, done.DiskId);
            }

            // Copie brute d'une image avec une table GPT, comme l'ISO d'Ubuntu : Windows l'adapte à la clé dès qu'il la voit.
            var hybrid = Path.Combine(root.FullName, "hybride.iso");
            var identifier = Guid.NewGuid();
            File.WriteAllBytes(hybrid, UsbTestData.GptImage(64 * 1024 * 1024, identifier));
            var target = Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.BusName == "File Backed Virtual" && d.SizeBytes == 6144L * 1024 * 1024);
            foreach (var script in UsbKeyPlanner.BuildPlan(new UsbKeyRequest { Source = hybrid, Disk = target, Layout = UsbKeyLayout.Raw, WorkspaceRoot = Path.Combine(root.FullName, "travail") }).AllActions.OfType<PowerShellAction>())
            {
                Run(script.Script);
            }

            Assert.Equal(identifier, Guid.Parse(Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.Number == target.Number).DiskId!));

            // Copie brute d'une image de plus de 2 Go : le disque prend sa table des partitions et sa signature, relues par le plan.
            var image = RandomNumberGenerator.GetBytes(9_000_001);
            Array.Clear(image, 446, 64);
            new byte[] { 0x78, 0x56, 0x34, 0x12 }.CopyTo(image, 440);
            new byte[] { 0x80, 0, 0, 0, 0x17, 0, 0, 0, 0x40, 0, 0, 0, 0, 0x40, 0, 0 }.CopyTo(image, 446);
            new byte[] { 0x55, 0xAA }.CopyTo(image, 510);
            var iso = Path.Combine(root.FullName, "linux.iso");
            using (var file = File.Create(iso))
            {
                file.Write(image);
                file.SetLength(2_200_000_001);
                file.Seek(-image.Length, SeekOrigin.End);
                file.Write(image);
            }

            var key = Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.BusName == "File Backed Virtual" && d.SizeBytes == 6144L * 1024 * 1024);
            var raw = UsbKeyPlanner.BuildPlan(new UsbKeyRequest { Source = iso, Disk = key, Layout = UsbKeyLayout.Raw, WorkspaceRoot = Path.Combine(root.FullName, "travail") });
            var outputs = raw.AllActions.OfType<PowerShellAction>().Select(s => Run(s.Script)).ToList();
            using (var file = File.OpenRead(iso))
            {
                Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(file)), outputs[^2]);
            }

            Assert.Equal("305419896", Assert.Single(UsbDiskReader.Parse(Run(UsbDiskReader.Script))!, d => d.Number == key.Number).DiskId);
        }
        finally
        {
            PwshRunner.Run($"Dismount-DiskImage -ImagePath '{vhd}'");
            root.Delete(recursive: true);
        }

        static string Run(string script)
        {
            var result = PwshRunner.Run(script);
            Assert.True(result.Succeeded, result.Output);
            return result.Output;
        }
    }
}
