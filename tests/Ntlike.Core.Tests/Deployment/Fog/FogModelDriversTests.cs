using System.Diagnostics;
using System.Text;
using Ntlike.Core.Deployment.Fog.ModelDrivers;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Pilotes par modèle : plan, scripts exécutés dans un FOS simulé, envoi vers un serveur SSH local.</summary>
public sealed class FogModelDriversTests : IDisposable
{
    private const string Dell = @"D:\Pilotes\Dell";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-drivers-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void A_driver_at_the_drive_root_can_use_files_from_a_subfolder()
    {
        var inputs = new InMemoryPlanInputs()
            .AddText(@"D:\net.inf", Inf("NTamd64"))
            .AddText(@"D:\shared\old.inf", Inf("NTx86"));
        var drivers = Ntlike.Core.Drivers.DriverScanner.Scan(inputs, @"D:\", recurse: true).Drivers;

        Assert.Equal(2, drivers.Count);
        Assert.Empty(FogModelDriversPlanner.ExcludedDirectories(@"D:\", drivers, [drivers.Single(d => d.Path == @"D:\net.inf")]));
    }

    [Fact]
    public void Nothing_without_the_option()
    {
        var context = Deploy.Global(Preset(p => p.Deployment.Fog.ModelDrivers.Enabled = false));
        Assert.Empty(FogModelDriversPlanner.CreateArtifacts(context));
        Assert.Empty(FogModelDriversPlanner.ApplyToImage(TestContexts.Create(Preset(p => p.Deployment.Fog.ModelDrivers.Enabled = false))));
    }

    [Fact]
    public void Kit_is_complete_without_ssh()
    {
        var steps = FogModelDriversPlanner.CreateArtifacts(Deploy.Global(Preset())).ToList();

        PlanAssert.WellFormed(steps);
        var script = steps.OutputFile(@"FOG\Drivers\ntlike.drivers").Content;
        Deploy.AssertLf(script);
        Deploy.AssertLf(steps.OutputFile(@"FOG\Drivers\install.sh").Content);
        Assert.Contains("exact 'Latitude 5450' 'Latitude-5450'", script);
        Assert.Contains("prefix '20XW' '20XW'", script);
        var copy = steps.ActionsOf<RunProcessAction>().First();
        Assert.Equal("robocopy.exe", copy.FileName);
        Assert.StartsWith(Dell + @" C:\NTLike\Output\FOG\Drivers\models\Latitude-5450 /MIR", copy.Arguments);
        Assert.Contains(1, copy.SuccessExitCodes);
        Assert.Empty(steps.ActionsOf<HostedAction>());
    }

    [Fact]
    public void Ssh_sends_the_drivers_at_the_end_of_the_plan()
    {
        var steps = FogModelDriversPlanner.CreateArtifacts(Deploy.Global(Preset(WithSsh))).ToList();

        PlanAssert.WellFormed(steps);
        Assert.Empty(steps.ActionsOf<RunProcessAction>());
        var action = Assert.IsType<PublishFogDriversAction>(Assert.Single(steps.ActionsOf<HostedAction>()));
        Assert.Equal(PlanPhase.Publish, steps[^1].Phase);
        Assert.Equal("fog drivers", action.Command);
        Assert.Equal("fog.exemple.local", action.Ssh.Host);
        Assert.DoesNotContain("secret-ssh", action + string.Join('\n', action.Details));
    }

    [Fact]
    public void Folders_of_another_architecture_are_left_out()
    {
        var inputs = new InMemoryPlanInputs();
        inputs.AddText(Dell + @"\net\x64\e1d.inf", Inf("NTamd64"));
        inputs.AddText(Dell + @"\net\x86\e1d.inf", Inf("NTx86"));
        inputs.AddText(Dell + @"\old\a\b\c.inf", Inf("NTx86"));
        inputs.AddText(@"D:\Pilotes\Lenovo\a.inf", Inf("NTarm64"));
        var context = Deploy.Global(Preset(), inputs: inputs);

        var kit = FogModelDriversPlanner.CreateKit(context);

        Assert.Equal([Dell + @"\net\x86", Dell + @"\old"], kit.Models[0].Excluded);
        Assert.Equal(["NTL-DRV-032", "NTL-FOG-031"], context.Codes());
        Assert.Contains(@"/XD D:\Pilotes\Dell\net\x86 D:\Pilotes\Dell\old", FogModelDriversPlanner.CreateArtifacts(context).ActionsOf<RunProcessAction>().First().Arguments);
    }

    /// <summary>pnputil n'a pas d'équivalent de <c>/ForceUnsigned</c> : l'option du preset ne change rien pour ces dossiers.</summary>
    [Fact]
    public void Unsigned_drivers_are_told_whatever_the_dism_option()
    {
        var inputs = new InMemoryPlanInputs();
        inputs.AddText(Dell + @"\a.inf", Ntlike.Core.Tests.Drivers.Hardware.HardwareSamples.Inf([@"PCI\VEN_8086&DEV_15FB"]));
        inputs.AddText(@"D:\Pilotes\Lenovo\a.inf", Inf("NTarm64"));
        var context = Deploy.Global(Preset(p => p.Drivers.ForceUnsigned = true), inputs: inputs);

        _ = FogModelDriversPlanner.CreateKit(context);

        var issue = Assert.Single(context.Issues, i => i.Code == "NTL-DRV-032");
        Assert.Equal((IssueSeverity.Warning, "« Latitude 5450 » : 1 pilote sans signature valide, que Windows refusera."), (issue.Severity, issue.Message));
    }

    [Fact]
    public void Missing_folder_is_an_error_and_other_models_remain()
    {
        var inputs = new InMemoryPlanInputs();
        inputs.AddText(Dell + @"\a.inf", Inf("NTamd64"));
        var context = Deploy.Global(Preset(), inputs: inputs);

        Assert.Equal("Latitude 5450", Assert.Single(FogModelDriversPlanner.CreateKit(context).Models).Model);
        Assert.Equal(["NTL-FOG-030"], context.Codes(IssueSeverity.Error));
    }

    [Fact]
    public void Two_models_never_share_a_folder()
    {
        var kit = FogDriverKit.FromPreset(new FogModelDriverOptions
        {
            Models =
            {
                new FogModelDrivers { Model = "OptiPlex 7010", Path = @"D:\a" },
                new FogModelDrivers { Model = "OptiPlex/7010", Path = @"D:\b" },
                new FogModelDrivers { Model = "Éteint", Path = @"D:\c", Enabled = false },
            },
        });
        Assert.Equal(["OptiPlex-7010", "OptiPlex-7010-2"], kit.Models.Select(m => m.Folder));
    }

    [Theory]
    [InlineData("/images/drivers", "/images/drivers")]
    [InlineData("/images/pilotes/pc/", "/images/pilotes/pc")]
    [InlineData("/data/fog/images/drivers", "/images/drivers")]
    public void Fos_sees_the_storage_under_images(string server, string fos) => Assert.Equal(fos, new FogDriverKit([], server).FosDirectory);

    [Fact]
    public void Image_searches_the_folder_filled_by_fos()
    {
        var context = TestContexts.Create(Preset(p => p.Unattend.Enabled = true));
        var steps = FogModelDriversPlanner.ApplyToImage(context).ToList();

        PlanAssert.WellFormed(steps, context.Issues);
        var operation = Assert.Single(Assert.Single(steps.ActionsOf<ApplyRegistryAction>()).Operations);
        Assert.Equal("DevicePath", operation.Name);
        Assert.Contains(@"%SystemRoot%\inf;%SystemRoot%\Setup\NTLikeDrivers", operation.Data);
        Assert.EndsWith("install.cmd\" specialize", Assert.Single(context.Contributions.SpecializeCommands).CommandLine);
    }

    /// <summary>Avec une clé OEM, Windows ignore SetupComplete.cmd : la phase système, que d'autres déclencheurs lancent, passe d'abord par là.</summary>
    [Fact]
    public void System_phase_installs_the_drivers_of_the_model_first()
    {
        var plan = new PlanBuilder().Build(Preset(), TestContexts.IsoRequest(6));

        PlanAssert.WellFormed(plan.Steps.ToList(), plan.Issues);
        var script = Assert.Single(plan.Steps.ActionsOf<WriteTextFileAction>(), a => a.Path.EndsWith(@"\PostSetup.ps1", StringComparison.OrdinalIgnoreCase)).Content;
        Assert.Contains("Pilotes du modèle", script);
        Assert.Contains(plan.Steps, s => s.Title.Contains(@"SetupComplete.cmd, FirstBoot\PostOobe, tâche au démarrage", StringComparison.Ordinal));
        ScriptChecks.AssertPowerShell51(script);

        Assert.DoesNotContain(new PlanBuilder().Build(Preset(p => p.Deployment.Fog.ModelDrivers.Enabled = false), TestContexts.IsoRequest(6)).Steps, s => s.Phase == PlanPhase.PostSetup);
    }

    /// <summary>Doublures du poste : pnputil attend puis note son passage, reg note ses arguments.</summary>
    private const string Computer = """
        function Note([string]$Text) { [IO.File]::AppendAllText((Join-Path $env:SystemRoot 'appels.txt'), $Text + "`n") }
        function pnputil.exe {
            $global:LASTEXITCODE = 0
            if ($args[0] -eq '/?') { return 'PNPUTIL [/add-driver ...]' }
            Note ('debut ' + ($args -join ' '))
            Start-Sleep -Milliseconds 1500
            Note 'fin'
            $global:LASTEXITCODE = [int]$env:NTL_CODE
            return 'Package pilote ajouté'
        }
        function reg.exe { Note ('reg ' + $args[-2]) }

        """;

    [Theory]
    [InlineData(0, false)]
    [InlineData(3010, true)]
    public void Drivers_are_installed_once_when_two_triggers_start_together(int code, bool restart)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = ModelFolder();
        ScriptChecks.AssertPowerShell51(FogDriverKit.InstallScriptOnTarget());
        var environment = ComputerEnvironment(code);

        var runs = Enumerable.Range(0, 3).AsParallel().WithDegreeOfParallelism(3).Select(_ => PowerShellRunner.Run(InstallScript(), environment)).ToList();

        Assert.All(runs, r => Assert.True(r.ExitCode == 0, r.StandardOutput + r.StandardError));
        var calls = File.ReadAllLines(Path.Combine(_root.FullName, "appels.txt"));
        Assert.Equal(3, calls.Length);
        Assert.EndsWith("*.inf /subdirs /install", calls[0]);
        Assert.Equal(["fin", @"reg %SystemRoot%\inf"], calls[1..]);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(restart, File.Exists(folder + ".restart"));
        Assert.Contains("Code " + code, File.ReadAllText(Path.Combine(_root.FullName, "Logs", "NTLike", "Drivers.log")));
    }

    [Fact]
    public void Specialize_keeps_the_drivers_for_the_next_pass()
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = ModelFolder();
        var run = PowerShellRunner.Run(InstallScript("specialize"), ComputerEnvironment(0));

        Assert.True(run.ExitCode == 0, run.StandardOutput + run.StandardError);
        Assert.True(File.Exists(Path.Combine(folder, "net", "a.inf")));
        PowerShellRunner.Run(InstallScript(), ComputerEnvironment(0));
        Assert.False(Directory.Exists(folder));
        Assert.Equal(2, File.ReadAllLines(Path.Combine(_root.FullName, "appels.txt")).Count(l => l == "fin"));
    }

    [Theory]
    [InlineData(null, false, "")]
    [InlineData(0, false, "Info:Pilotes du modèle installés.")]
    [InlineData(3010, true, "Info:Pilotes du modèle installés.")]
    [InlineData(5, false, "Warning:Pilotes du modèle : code 5 de pnputil, voir Drivers.log.")]
    public void System_phase_reports_the_drivers_and_takes_the_restart(int? code, bool restart, string expected)
    {
        if (!ScriptChecks.PowerShellAvailable)
        {
            return;
        }

        var folder = Path.Combine(_root.FullName, "Setup", "NTLikeDrivers");
        if (code is not null)
        {
            ModelFolder();
        }

        var context = TestContexts.Create(Preset());
        _ = FogModelDriversPlanner.ApplyToImage(context);
        var hook = Assert.Single(context.Contributions.SetupCompleteHooks);
        Assert.Equal(PostSetupHookStage.Early, hook.Stage);
        var run = PowerShellRunner.Run(
            "function Write-NtlikeLog { param($Message, $Level = 'Info') Write-Output ($Level + ':' + $Message) }\n"
            + "function Request-NtlikeReboot { Write-Output 'RESTART' }\n"
            + "function Invoke-NtlikeProcess { param($FilePath, $ArgumentList, $TimeoutMinutes) & {\n" + InstallScript() + "\n} | Out-Null; return 0 }\n"
            + hook.PowerShell,
            ComputerEnvironment(code ?? 0));

        var lines = run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal(expected, string.Concat(lines.Where(l => l != "RESTART")));
        Assert.Equal(restart, lines.Contains("RESTART"));
        Assert.False(Directory.Exists(folder) || File.Exists(folder + ".restart"), run.StandardError);
    }

    private string ModelFolder()
    {
        var folder = Path.Combine(_root.FullName, "Setup", "NTLikeDrivers");
        Directory.CreateDirectory(Path.Combine(folder, "net"));
        File.WriteAllText(Path.Combine(folder, "net", "a.inf"), "[Version]");
        File.WriteAllText(Path.Combine(folder, "install.cmd"), "@echo off");
        return folder;
    }

    private Dictionary<string, string> ComputerEnvironment(int code) => new() { ["SystemRoot"] = _root.FullName, ["NTL_CODE"] = code.ToString(System.Globalization.CultureInfo.InvariantCulture) };

    /// <summary>Script du poste, avec ses doublures après le bloc param et un verrou propre à l'essai.</summary>
    private string InstallScript(string mode = "") => FogDriverKit.InstallScriptOnTarget()
        .Replace("param([string]$Mode = '')", $"$Mode = '{mode}'\n" + Computer, StringComparison.Ordinal)
        .Replace(@"Global\NTLike-ModelDrivers", @"Global\" + _root.Name, StringComparison.Ordinal);

    [Theory]
    [InlineData("Latitude 5450", "", "Latitude-5450")]
    [InlineData("LATITUDE 5450", "", "Latitude-5450")]
    [InlineData("Latitude 5450 XCTO", "", null)]
    [InlineData("20XWCTO1WW", "ThinkPad X1", "20XW,X1")]
    [InlineData("Virtual Machine", "", null)]
    public void Fos_copies_the_drivers_of_the_model(string product, string version, string? folders)
    {
        if (!Bash())
        {
            return;
        }

        var kit = new FogDriverKit(
            [
                new("Latitude 5450", FogModelMatch.Exact, "Latitude-5450", "x"),
                new("20XW", FogModelMatch.Prefix, "20XW", "x"),
                new("pad x1", FogModelMatch.Contains, "X1", "x"),
            ],
            "/images/drivers");
        var disk = Path.Combine(_root.FullName, "disk");
        var images = Path.Combine(_root.FullName, "images", "drivers");
        foreach (var folder in kit.Models.Select(m => m.Folder))
        {
            Directory.CreateDirectory(Path.Combine(images, folder, "net"));
            File.WriteAllText(Path.Combine(images, folder, "net", folder + ".inf"), "[Version]");
        }

        Directory.CreateDirectory(Path.Combine(disk, "Windows", "System32", "config"));
        File.WriteAllText(Path.Combine(disk, "Windows", "System32", "config", "SYSTEM"), "regf");
        var scripts = Directory.CreateDirectory(Path.Combine(disk, "Windows", "Setup", "scripts")).FullName;
        var complete = Path.Combine(scripts, "SetupComplete.cmd");
        File.WriteAllText(complete, "@echo off\r\necho existant\r\n");
        var script = kit.FosScript().Replace("/ntfs", disk, StringComparison.Ordinal).Replace("'/images/drivers'", $"'{images}'", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_root.FullName, "ntlike.drivers"), script);

        // Fonctions et variables que FOS fournit ; le script est inclus deux fois, comme après une tâche relancée.
        var (code, output) = Run("bash", $$"""
            parts=garde; fstype=garde; hd=/dev/sda; disks=/dev/sda
            dmidecode() { case $2 in system-product-name) echo '{{product}} ';; system-version) echo '{{version}}';; *) echo '# SMBIOS';; esac; }
            getPartitions() { parts="/dev/sda1 /dev/sda3"; }
            fsTypeSetting() { fstype=fat; [[ $1 == /dev/sda3 ]] && fstype=ntfs; }
            ntfs-3g() { [[ $3 == /dev/sda3 ]]; }
            umount() { :; }
            postdownpath="{{_root.FullName}}/"
            . ${postdownpath}ntlike.drivers
            . ${postdownpath}ntlike.drivers
            [[ $parts == garde && $fstype == garde ]] || echo VARIABLES
            declare -F ntlikeDrivers >/dev/null && echo FONCTION
            true
            """);

        Assert.True(code == 0, output);
        Assert.DoesNotContain("VARIABLES", output);
        Assert.DoesNotContain("FONCTION", output);
        var target = Path.Combine(disk, "Windows", "Setup", "NTLikeDrivers");
        if (folders is null)
        {
            Assert.Contains("aucun pilote pour " + product.ToLowerInvariant(), output);
            Assert.False(Directory.Exists(target));
            Assert.StartsWith("@echo off", File.ReadAllText(complete));
            return;
        }

        Assert.Equal(folders.Split(',').Order(), Directory.EnumerateDirectories(target).Select(d => Path.GetFileName(d)!).Order());
        Assert.All(folders.Split(','), f => Assert.True(File.Exists(Path.Combine(target, f, "net", f + ".inf"))));
        ScriptChecks.AssertBatchFile(File.ReadAllText(Path.Combine(target, "install.cmd")));
        Assert.EndsWith("-File \"%~dp0install.ps1\" %1 & exit /b 0\r\n", File.ReadAllText(Path.Combine(target, "install.cmd")));
        var install = File.ReadAllText(Path.Combine(target, "install.ps1"));
        Assert.Equal(FogDriverKit.InstallScriptOnTarget(), install.TrimEnd());
        Assert.True(install.All(char.IsAscii));
        var lines = File.ReadAllLines(complete);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith(@"@if exist ""%WINDIR%\Setup\NTLikeDrivers\install.cmd"" call ", lines[0]);
        Assert.Equal("echo existant", lines[2]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Server_script_installs_once_and_can_be_undone(bool store)
    {
        if (!Bash())
        {
            return;
        }

        var kit = new FogDriverKit([new("A'B", FogModelMatch.Exact, "A-B", "x")], "/images/drivers");
        var server = Path.Combine(_root.FullName, "server");
        var folders = store
            ? new[] { Path.Combine(server, "opt/fog/fos-scripts/1/postdownload"), Path.Combine(server, "opt/fog/fos-scripts/7/postdownload") }
            : [Path.Combine(server, "images/postdownloadscripts")];
        Directory.CreateDirectory(Path.Combine(server, "images", "postdownloadscripts"));
        foreach (var folder in folders)
        {
            Directory.CreateDirectory(folder);
        }

        File.WriteAllText(Path.Combine(folders[0], "fog.postdownload"), "#!/bin/bash\n. ${postdownpath}autre");
        var directory = Directory.CreateDirectory(Path.Combine(_root.FullName, "kit")).FullName;
        File.WriteAllText(Path.Combine(directory, "ntlike.drivers"), kit.FosScript());
        File.WriteAllText(Path.Combine(directory, "install.sh"), kit.InstallScript());
        Directory.CreateDirectory(Path.Combine(directory, "models", "A-B"));
        File.WriteAllText(Path.Combine(directory, "models", "A-B", "a.inf"), "x");

        var command = $"export NTLIKE_ROOT='{server}'; cd '{directory}'; sh install.sh && sh install.sh";
        var (code, output) = Run("sh", command);
        Assert.True(code == 0, output);
        foreach (var folder in folders)
        {
            var entry = File.ReadAllLines(Path.Combine(folder, "fog.postdownload"));
            Assert.Equal("#!/bin/bash", entry[0]);
            Assert.Single(entry, l => l == ". ${postdownpath}ntlike.drivers");
            Assert.Equal(kit.FosScript(), File.ReadAllText(Path.Combine(folder, "ntlike.drivers")));
        }

        Assert.Contains(". ${postdownpath}autre", File.ReadAllLines(Path.Combine(folders[0], "fog.postdownload")));
        Assert.True(File.Exists(Path.Combine(server, "images/drivers/A-B/a.inf")));
        Assert.Equal(store, !File.Exists(Path.Combine(server, "images/postdownloadscripts/ntlike.drivers")));

        (code, output) = Run("sh", $"export NTLIKE_ROOT='{server}'; sh '{directory}/install.sh' --remove");
        Assert.True(code == 0, output);
        Assert.False(Directory.Exists(Path.Combine(server, "images", "drivers")));
        Assert.All(folders, f => Assert.False(File.Exists(Path.Combine(f, "ntlike.drivers"))));
        Assert.Contains(". ${postdownpath}autre", File.ReadAllLines(Path.Combine(folders[0], "fog.postdownload")));
    }

    [Fact]
    public async Task Only_changed_files_are_sent()
    {
        var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "x86"));
        File.WriteAllText(Path.Combine(source, "a.inf"), "aaa");
        File.WriteAllText(Path.Combine(source, "b.sys"), "bbbb");
        File.WriteAllText(Path.Combine(source, "x86", "c.sys"), "c");
        var kit = new FogDriverKit([new("M", FogModelMatch.Exact, "M", source) { Excluded = [Path.Combine(source, "x86")] }], "/images/drivers");
        var shell = new FakeShell { Files = { ["/images/drivers/M/vieux.inf"] = ("x", DateTime.UtcNow) } };

        var first = await new FogDriverPublisher(kit, shell).PublishAsync();
        Assert.Equal((2, 7L, 0, 1, true), (first.Sent, first.SentBytes, first.Unchanged, first.Removed, first.ScriptsInstalled));
        Assert.Contains(".ntlike-fog/install.sh", shell.Files.Keys);
        Assert.Contains(shell.Commands, c => c == "sudo -n sh '.ntlike-fog/install.sh'");

        File.WriteAllText(Path.Combine(source, "a.inf"), "aaaa");
        var second = await new FogDriverPublisher(kit, shell).PublishAsync();
        Assert.Equal((1, 4L, 1, 0), (second.Sent, second.SentBytes, second.Unchanged, second.Removed));
        Assert.Equal("aaaa", shell.Files["/images/drivers/M/a.inf"].Content);
    }

    [Fact]
    public async Task Sudo_password_never_reaches_a_command_line()
    {
        var shell = new FakeShell { Privilege = "password", Writable = false };
        await new FogDriverPublisher(new FogDriverKit([], "/images/drivers"), shell, "secret-ssh").PublishAsync();

        Assert.DoesNotContain(shell.Commands, c => c.Contains("secret-ssh", StringComparison.Ordinal));
        Assert.Equal(["secret-ssh", "secret-ssh"], shell.Inputs);
        Assert.Contains("sudo -S -p '' sh '.ntlike-fog/install.sh' --prepare \"$(id -un)\"", shell.Commands);

        shell = new FakeShell { Privilege = "password", Writable = false };
        await Assert.ThrowsAsync<FogServerShellException>(() => new FogDriverPublisher(new FogDriverKit([], "/images/drivers"), shell).PublishAsync());
    }

    [Theory]
    [InlineData("SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU", true)]
    [InlineData("47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=", true)]
    [InlineData("SHA256:47DEQpj8", false)]
    [InlineData("MD5:aa:bb", false)]
    [InlineData(null, false)]
    public void Host_key_fingerprint_is_normalized(string? value, bool valid) =>
        Assert.Equal(valid ? "SHA256:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU" : null, FogServerShell.NormalizeFingerprint(value));

    [Fact]
    public async Task Real_ssh_server_receives_the_drivers()
    {
        if (OperatingSystem.IsWindows() || !File.Exists("/usr/sbin/sshd") || !File.Exists("/usr/bin/ssh-keygen"))
        {
            return;
        }

        var home = Directory.CreateDirectory(Path.Combine(_root.FullName, "home")).FullName;
        var server = Path.Combine(_root.FullName, "server");
        Directory.CreateDirectory(Path.Combine(server, "opt/fog/fos-scripts/1/postdownload"));
        foreach (var name in new[] { "host", "wrong", "user" })
        {
            Assert.Equal(0, Run("/usr/bin/ssh-keygen", null, "-q", "-t", "ed25519", "-N", name == "user" ? "phrase" : "", "-f", Path.Combine(_root.FullName, name)).Code);
        }

        var port = TestPorts.Free();
        var configuration = Path.Combine(_root.FullName, "sshd_config");
        File.WriteAllText(configuration, $"""
            Port {port}
            ListenAddress 127.0.0.1
            HostKey {_root.FullName}/host
            AuthorizedKeysFile {_root.FullName}/user.pub
            PidFile none
            StrictModes no
            UsePAM no
            PasswordAuthentication no
            PermitRootLogin yes
            SetEnv NTLIKE_ROOT={server}
            Subsystem sftp internal-sftp
            """);
        if (Environment.IsPrivilegedProcess)
        {
            Directory.CreateDirectory("/run/sshd");
        }

        var start = new ProcessStartInfo("/usr/sbin/sshd", ["-D", "-e", "-f", configuration]) { RedirectStandardError = true, UseShellExecute = false };
        using var daemon = Process.Start(start)!;
        var log = new StringBuilder();
        daemon.ErrorDataReceived += (_, e) => log.AppendLine(e.Data);
        daemon.BeginErrorReadLine();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            string? key = null;
            for (var i = 0; key is null; i++)
            {
                try
                {
                    key = await FogServerShell.ReadHostKeyAsync("127.0.0.1", port, timeout.Token);
                }
                catch (FogServerShellException) when (i < 50 && !daemon.HasExited)
                {
                    await Task.Delay(100, timeout.Token);
                }
            }

            Assert.Contains(key["SHA256:".Length..], Run("/usr/bin/ssh-keygen", null, "-lf", Path.Combine(_root.FullName, "host.pub")).Output);
            var settings = new FogSshSettings("127.0.0.1", port, Environment.UserName) { KeyFile = Path.Combine(_root.FullName, "user"), Password = SecretValue.FromPlain("phrase"), HostKeyFingerprint = key };

            var unknown = await Assert.ThrowsAsync<FogServerShellException>(() => FogServerShell.ConnectAsync(settings with { HostKeyFingerprint = null }, SecretResolver.Basic, timeout.Token));
            Assert.Contains(key, unknown.Message);
            var wrong = NormalizedFingerprint("wrong.pub");
            var changed = await Assert.ThrowsAsync<FogServerShellException>(() => FogServerShell.ConnectAsync(settings with { HostKeyFingerprint = wrong }, SecretResolver.Basic, timeout.Token));
            Assert.Contains("a changé", changed.Message);
            await Assert.ThrowsAsync<FogServerShellException>(() => FogServerShell.ConnectAsync(settings with { KeyFile = Path.Combine(_root.FullName, "host"), Password = null }, SecretResolver.Basic, timeout.Token));

            using var shell = await FogServerShell.ConnectAsync(settings, SecretResolver.Basic, timeout.Token);
            // Répété : une fin de saisie envoyée après la fin de la commande ferait couper la connexion par sshd.
            for (var i = 0; i < 200; i++)
            {
                Assert.Equal(new FogServerCommandResult(3, "reçu"), await shell.RunAsync("read line; echo \"$line\"; exit 3", "reçu", timeout.Token));
            }
            if (!Environment.IsPrivilegedProcess)
            {
                return;
            }

            var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "source")).FullName;
            for (var i = 0; i < 20; i++)
            {
                Directory.CreateDirectory(Path.Combine(source, $"d {i % 3}"));
                File.WriteAllBytes(Path.Combine(source, $"d {i % 3}", $"é{i}.sys"), new byte[i * 40_000]);
            }

            var images = Path.Combine(_root.FullName, "images", "drivers");
            var kit = new FogDriverKit([new("M", FogModelMatch.Exact, "M", source)], images);
            var percent = new List<double>();
            var publisher = new FogDriverPublisher(kit, shell) { HomeFolder = home };
            var problems = new List<string>();
            await publisher.CheckAsync(problems.Add, timeout.Token);
            Assert.Empty(problems);
            Assert.False(Directory.Exists(images));
            var first = await publisher.PublishAsync(progress: p => { lock (percent) { percent.Add(p); } }, cancellationToken: timeout.Token);
            Assert.True(first.ScriptsInstalled, log.ToString());
            Assert.Equal((20, 0), (first.Sent, first.Unchanged));
            Assert.Equal(100, percent.Max());
            Assert.Equal(19 * 40_000, new FileInfo(Path.Combine(images, "M", "d 1", "é19.sys")).Length);
            Assert.True(File.Exists(Path.Combine(server, "opt/fog/fos-scripts/1/postdownload/ntlike.drivers")));

            var second = await publisher.PublishAsync(cancellationToken: timeout.Token);
            Assert.Equal((0, 20, 0), (second.Sent, second.Unchanged, second.Removed));
            File.Delete(Path.Combine(source, "d 0", "é0.sys"));
            var third = await publisher.PublishAsync(cancellationToken: timeout.Token);
            Assert.Equal((0, 19, 1), (third.Sent, third.Unchanged, third.Removed));
            await publisher.CheckAsync(problems.Add, timeout.Token);
            Assert.Empty(problems);
        }
        finally
        {
            if (!daemon.HasExited)
            {
                daemon.Kill(entireProcessTree: true);
            }

            await daemon.WaitForExitAsync();
        }
    }

    [Theory]
    [InlineData("writable\n9999999\n", 0, null)]
    [InlineData("denied\n9999999\n", 0, null)]
    [InlineData("denied\n9999999\n", 1, "/images/drivers n'est pas inscriptible sur le serveur et sudo est refusé.")]
    [InlineData("writable\n1024\n", 0, "Espace libre dans /images/drivers : 1 Mo, 3 Mo de pilotes à envoyer.")]
    [InlineData("writable\n1024\n2048\n", 0, null)]
    public async Task Check_reports_the_folder_and_the_space(string state, int sudo, string? expected)
    {
        var source = Directory.CreateDirectory(Path.Combine(_root.FullName, "source")).FullName;
        File.WriteAllBytes(Path.Combine(source, "a.sys"), new byte[3 << 20]);
        using var shell = new FakeShell { State = state, Sudo = sudo };
        var problems = new List<string>();

        await new FogDriverPublisher(new FogDriverKit([new("M", FogModelMatch.Exact, "M", source)], "/images/drivers"), shell, "secret-ssh").CheckAsync(problems.Add);

        Assert.Equal(expected is null ? [] : [expected], problems);
        Assert.Empty(shell.Files);
        Assert.DoesNotContain(shell.Commands, c => c.Contains("secret-ssh", StringComparison.Ordinal) || c.Contains("mkdir", StringComparison.Ordinal));
    }

    private string NormalizedFingerprint(string file) =>
        FogServerShell.NormalizeFingerprint(Run("/usr/bin/ssh-keygen", null, "-lf", Path.Combine(_root.FullName, file)).Output.Split(' ')[1])!;

    private static void WithSsh(Preset preset)
    {
        preset.Deployment.Fog.Ssh.Enabled = true;
        preset.Deployment.Fog.Ssh.UserName = "fog";
        preset.Deployment.Fog.Ssh.Password = SecretValue.FromPlain("secret-ssh");
    }

    private static Preset Preset(Action<Preset>? configure = null) => Deploy.Preset(p =>
    {
        p.Deployment.Fog.Enabled = true;
        p.Deployment.Fog.InstallClient = false;
        p.Deployment.Fog.ServerUrl = "https://fog.exemple.local/fog";
        p.Deployment.Fog.ModelDrivers.Enabled = true;
        p.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "Latitude 5450", Path = Dell });
        p.Deployment.Fog.ModelDrivers.Models.Add(new FogModelDrivers { Model = "20XW", Match = FogModelMatch.Prefix, Path = @"D:\Pilotes\Lenovo" });
        configure?.Invoke(p);
    });

    private static string Inf(string decoration) =>
        $"[Version]\r\nSignature=\"$Windows NT$\"\r\nClass=Net\r\nCatalogFile=a.cat\r\n[Manufacturer]\r\n%M%=Models,{decoration}\r\n[Models.{decoration}]\r\n%D%=Install,PCI\\VEN_8086\r\n[Strings]\r\nM=\"M\"\r\nD=\"D\"\r\n";

    private static bool Bash() => !OperatingSystem.IsWindows() && File.Exists("/bin/bash");

    private static (int Code, string Output) Run(string file, string? script, params string[] arguments)
    {
        var start = new ProcessStartInfo(file, script is null ? arguments : ["-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(60_000));
        return (process.ExitCode, output.Result + error.Result);
    }

    internal sealed class FakeShell : IFogServerShell
    {
        public Dictionary<string, (string Content, DateTime Date)> Files { get; } = new(StringComparer.Ordinal);

        public List<string> Commands { get; } = [];

        public List<string> Inputs { get; } = [];

        public string Privilege { get; init; } = "sudo";

        public bool Writable { get; init; } = true;

        public string State { get; init; } = string.Empty;

        public int Sudo { get; init; }

        public void Dispose()
        {
        }

        public Task<IReadOnlyList<FogServerFile>> ListAsync(string directory, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FogServerFile>>(Files.Where(f => f.Key.StartsWith(directory + "/", StringComparison.Ordinal))
                .Select(f => new FogServerFile(f.Key[(directory.Length + 1)..], f.Value.Content.Length, f.Value.Date)).ToList());

        public Task CreateDirectoryAsync(string directory, CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task UploadAsync(Stream content, string path, DateTime? modifiedUtc, Action<long>? sent, CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(content);
            var text = await reader.ReadToEndAsync(cancellationToken);
            sent?.Invoke(text.Length);
            lock (Files)
            {
                Files[path] = (text, modifiedUtc ?? DateTime.UtcNow);
            }
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken)
        {
            Files.Remove(path);
            return Task.CompletedTask;
        }

        public Task<FogServerCommandResult> RunAsync(string command, string? input, CancellationToken cancellationToken)
        {
            Commands.Add(command);
            if (input is not null)
            {
                Inputs.Add(input);
            }

            if (command.StartsWith("d=", StringComparison.Ordinal))
            {
                return Task.FromResult(new FogServerCommandResult(0, State));
            }

            if (command == "sudo -S -p '' true")
            {
                return Task.FromResult(new FogServerCommandResult(Sudo, string.Empty));
            }

            var writeTest = command.Contains("test -w", StringComparison.Ordinal);
            return Task.FromResult(new FogServerCommandResult(writeTest && !Writable ? 1 : 0, command.StartsWith("if [", StringComparison.Ordinal) ? Privilege : string.Empty));
        }
    }
}
