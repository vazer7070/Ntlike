using Microsoft.Extensions.DependencyInjection;
using Ntlike.App.Services;
using Ntlike.App.Services.Linux;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.App.Tests.ViewModels.Integrate;
using Ntlike.App.Tests.ViewModels.Source;
using Ntlike.App.ViewModels.Deploy;
using Ntlike.App.ViewModels.Linux;
using Ntlike.App.ViewModels.Pages;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Linux;

/// <summary>Bloc « Linux » de la page « Espace de travail ».</summary>
public sealed class LinuxHostViewModelTests
{
    private static SourceTestBench Bench(bool linux = true)
    {
        var bench = new SourceTestBench();
        if (linux)
        {
            bench.Session.LoadPreset(new Preset { System = PresetSystem.Linux }, null);
        }

        return bench;
    }

    private static LinuxHostViewModel Block(SourceTestBench bench) => bench.Host.Get<WorkspaceViewModel>().Linux;

    private static async Task<LinuxHostViewModel> ActivatedAsync(SourceTestBench bench)
    {
        await bench.Host.Get<WorkspaceViewModel>().OnActivatedAsync();
        return Block(bench);
    }

    private static LinuxHostStatus Status(LinuxHostState state, LinuxHostKind kind = LinuxHostKind.Wsl) =>
        new(kind, kind == LinuxHostKind.Ssh ? "atelier" : "WSL 2", state);

    // ----- État -----

    [Fact]
    public void The_state_is_read_for_a_Linux_image_only() => UiThread.Run(async () =>
    {
        using var windows = Bench(linux: false);
        Assert.False((await ActivatedAsync(windows)).HasStatus);
        Assert.Empty(windows.Host.Linux.Calls);
        Assert.True(windows.Host.Get<WorkspaceViewModel>().IsWindowsImage);

        using var bench = Bench();
        var block = await ActivatedAsync(bench);
        var page = bench.Host.Get<WorkspaceViewModel>();
        Assert.False(page.IsWindowsImage);
        Assert.Equal(["Output", "Temp", "Logs"], page.Folders.Select(f => f.Name));
        Assert.Equal(["status"], bench.Host.Linux.Calls);
        Assert.Equal(
            ("WSL 2 : Prêt", null, "Ubuntu 26.04.1 LTS, WSL 2.6.3.0", "Cache : 3,0 Go, 200 Go libres", IssueSeverity.Info),
            (block.StateText, block.StateDetail, block.SystemText, block.CacheText?.Replace('\u00A0', ' ').Replace('\u202F', ' '), block.Severity));
        Assert.Equal((false, true, true, true, true, false), (block.CanInstall, block.CanRepair, block.CanRemove, block.HasCache, block.CanExport, block.CanInstallFile));

        await bench.Host.Get<WorkspaceViewModel>().OnActivatedAsync();
        Assert.Equal(["status"], bench.Host.Linux.Calls);
        Assert.Empty(bench.Dialogs.Messages);
    });

    [Fact]
    public void Dism_rights_are_not_asked_for_a_Linux_image()
    {
        using var bench = Bench();
        bench.Machine.IsElevated = false;
        Assert.Null(bench.Host.Get<WorkspaceViewModel>().HostWarning);
        bench.Session.LoadPreset(new Preset(), null);
        Assert.NotNull(bench.Host.Get<WorkspaceViewModel>().HostWarning);
    }

    [Theory]
    [InlineData(LinuxHostState.WslMissing, "Installer", true, false, true)]
    [InlineData(LinuxHostState.DistributionMissing, "Installer", true, false, true)]
    [InlineData(LinuxHostState.DistributionOutdated, "Mettre à jour", true, true, false)]
    [InlineData(LinuxHostState.DistributionBroken, "Installer", false, true, true)]
    [InlineData(LinuxHostState.VirtualizationOff, "Installer", false, false, false)]
    [InlineData(LinuxHostState.RestartPending, "Installer", false, false, false)]
    public void Each_state_offers_what_solves_it(LinuxHostState state, string text, bool install, bool repair, bool file) => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Status = Status(state);
        var block = await ActivatedAsync(bench);
        Assert.Equal((text, install, repair, repair, file), (block.InstallText, block.CanInstall, block.CanRepair, block.CanRemove, block.CanInstallFile));
        Assert.Equal(state == LinuxHostState.RestartPending, block.CanRestart);
        Assert.NotEqual(IssueSeverity.Info, block.Severity);
        Assert.Equal(LinuxHostStates.Message(state), block.StateText);
    });

    [Fact]
    public void An_unreadable_state_is_explained_once() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Failure = new LinuxHostException("La machine SSH ne répond pas.");
        var block = await ActivatedAsync(bench);
        Assert.False(block.HasStatus);
        Assert.Equal([("error", "Système Linux", "La machine SSH ne répond pas.")], bench.Dialogs.Messages);
    });

    // ----- Opérations -----

    [Fact]
    public void Installing_shows_the_steps_then_the_state() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Status = Status(LinuxHostState.WslMissing);
        var block = await ActivatedAsync(bench);
        var gate = new TaskCompletionSource();
        bench.Host.Linux.Gate = gate.Task;

        var running = block.InstallCommand.ExecuteAsync(null);
        for (var tries = 0; tries < 1000 && block.Operation.Percent is not 40; tries++)
        {
            // L'avancement arrive par le fil du test : il doit rester libre.
            await Task.Delay(10);
        }

        Assert.Equal(("Installation des programmes", false), (block.Operation.Text, block.CanEdit));
        Assert.False(block.RepairCommand.CanExecute(null));
        Assert.False(bench.Host.Get<WorkspaceViewModel>().CanEditRoot);

        gate.SetResult();
        await running;
        Assert.True(block.Status!.IsReady);
        Assert.True(block.CanEdit);
        Assert.Contains("Système Linux prêt.", bench.LogText, StringComparison.Ordinal);
    });

    [Fact]
    public void A_failed_installation_is_explained_and_the_state_read_again() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Status = Status(LinuxHostState.WslMissing);
        var block = await ActivatedAsync(bench);
        bench.Host.Linux.Failure = new LinuxHostException("L'installation de WSL demande les droits d'administrateur.");
        bench.Host.Linux.Status = Status(LinuxHostState.DistributionMissing);

        await block.InstallCommand.ExecuteAsync(null);

        Assert.Equal(["status", "install", "status"], bench.Host.Linux.Calls);
        Assert.Equal(LinuxHostState.DistributionMissing, block.Status!.State);
        Assert.Single(bench.Dialogs.Messages, m => m.Kind == "error");
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Windows_restarts_only_after_an_agreement(bool agreed) => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Status = Status(LinuxHostState.WslMissing);
        bench.Host.Linux.Installed = Status(LinuxHostState.RestartPending);
        var block = await ActivatedAsync(bench);
        bench.Dialogs.ConfirmAnswer = agreed;

        await block.InstallCommand.ExecuteAsync(null);

        Assert.True(block.CanRestart);
        Assert.Single(bench.Dialogs.Messages, m => m is { Kind: "confirm", Title: "Redémarrer Windows" });
        Assert.Equal(agreed ? 1 : 0, bench.Processes.Requests.Count(r => r is { FileName: "shutdown.exe", Arguments: "/r /t 0" }));
    });

    [Fact]
    public void Programs_of_another_machine_are_named_before_their_installation() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        bench.Host.Linux.Status = Status(LinuxHostState.ToolsMissing, LinuxHostKind.Ssh) with { MissingPrograms = ["mksquashfs", "unsquashfs", "xorriso"], CanInstallTools = true };
        var block = await ActivatedAsync(bench);
        Assert.Equal(("atelier : Des programmes manquent.", "mksquashfs, unsquashfs, xorriso"), (block.StateText, block.StateDetail));
        bench.Dialogs.ConfirmAnswer = false;
        await block.InstallCommand.ExecuteAsync(null);
        Assert.Equal(["status"], bench.Host.Linux.Calls);
        Assert.Contains(bench.Dialogs.Messages, m => m.Message == "Installer sur atelier : xorriso, squashfs-tools ?");

        bench.Host.Linux.Status = bench.Host.Linux.Status with { CanInstallTools = false };
        await block.CheckCommand.ExecuteAsync(null);
        Assert.False(block.CanInstall);
    });

    [Fact]
    public void The_cache_is_emptied_and_the_distribution_removed() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        var block = await ActivatedAsync(bench);

        await block.CleanCommand.ExecuteAsync(null);
        Assert.False(block.HasCache);
        Assert.Contains("Cache Linux vidé : 3,0", bench.LogText, StringComparison.Ordinal);

        bench.Dialogs.ConfirmAnswer = false;
        await block.RemoveCommand.ExecuteAsync(null);
        Assert.DoesNotContain("remove", bench.Host.Linux.Calls);

        bench.Dialogs.ConfirmAnswer = true;
        await block.RemoveCommand.ExecuteAsync(null);
        Assert.Equal(LinuxHostState.DistributionMissing, block.Status!.State);
        Assert.True(block.CanInstall);
    });

    [Fact]
    public void A_distribution_is_exported_then_installed_without_Internet() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        var block = await ActivatedAsync(bench);
        bench.Dialogs.FilesToSave.Enqueue(@"D:\ntlike-linux.tar.gz");
        await block.ExportCommand.ExecuteAsync(null);
        Assert.Contains(@"export D:\ntlike-linux.tar.gz", bench.Host.Linux.Calls);

        bench.Host.Linux.Status = Status(LinuxHostState.WslMissing);
        await block.CheckCommand.ExecuteAsync(null);
        bench.Dialogs.FilesToOpen.Enqueue(@"D:\ntlike-linux.tar.gz");
        bench.Dialogs.FilesToOpen.Enqueue(@"D:\wsl.2.6.3.0.x64.msi");
        await block.InstallFromFileCommand.ExecuteAsync(null);
        Assert.Equal((@"D:\ntlike-linux.tar.gz", @"D:\wsl.2.6.3.0.x64.msi"), (bench.Host.Linux.Files!.Distribution, bench.Host.Linux.Files.WslPackage));

        bench.Host.Linux.Status = Status(LinuxHostState.DistributionBroken);
        await block.CheckCommand.ExecuteAsync(null);
        bench.Dialogs.FilesToOpen.Enqueue(@"D:\ntlike-linux.tar.gz");
        await block.InstallFromFileCommand.ExecuteAsync(null);
        Assert.Equal("repair", bench.Host.Linux.Calls[^1]);
        Assert.Null(bench.Host.Linux.Files!.WslPackage);
    });

    // ----- Réglages -----

    [Fact]
    public void The_choices_depend_on_the_computer()
    {
        using var windows = Bench();
        Assert.Equal(["Automatique", "WSL 2", "Machine SSH"], Block(windows).Kinds.Select(k => k.Label));
        Assert.Equal((true, false), (Block(windows).IsWsl, Block(windows).IsSsh));

        using var linux = Bench();
        linux.Machine.IsWindows = false;
        Assert.Equal(["Automatique", "Cet ordinateur", "Machine SSH"], Block(linux).Kinds.Select(k => k.Label));
        Assert.Equal((false, false), (Block(linux).IsWsl, Block(linux).IsSsh));
    }

    [Fact]
    public void Another_choice_is_saved_and_forgets_the_state() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        var block = await ActivatedAsync(bench);
        block.Kind = LinuxHostKind.Ssh;
        Assert.False(block.HasStatus);
        Assert.True(block.IsSsh);
        block.SshHost = "marie@linux.exemple.fr:2222";
        block.SshKeyFile = @"C:\Users\marie\.ssh\id_ed25519";

        var saved = bench.Host.Get<IAppSettingsStore>().Load().Linux;
        Assert.Equal(LinuxHostKind.Ssh, saved.Host);
        Assert.Equal(("linux.exemple.fr", 2222, "marie", @"C:\Users\marie\.ssh\id_ed25519"), (saved.Ssh.Host, saved.Ssh.Port, saved.Ssh.UserName, saved.Ssh.KeyFile));
        Assert.Equal(("linux.exemple.fr", "2222", "marie"), (block.SshHost, block.SshPort, block.SshUserName));
        Assert.True(block.HasKeyFile);
    });

    [Fact]
    public void The_page_shows_the_folder_really_used()
    {
        using var bench = Bench();
        var block = Block(bench);
        block.WorkDirectory = "/data/";
        Assert.Equal(("/data/ntlike", "/data/ntlike"), (block.WorkDirectory, bench.Session.Settings.Linux.WorkDirectory));

        // La même valeur, écrite autrement : le champ reprend la sienne.
        var told = new List<string?>();
        block.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        block.WorkDirectory = "/data";
        Assert.Contains(nameof(block.WorkDirectory), told);
    }

    [Fact]
    public void An_incorrect_entry_is_refused_and_the_field_keeps_its_value()
    {
        using var bench = Bench();
        var block = Block(bench);
        block.SshPort = "70000";
        Assert.Equal(("22", "Port attendu : 1 à 65535."), (block.SshPort, block.InputError));
        block.SshHost = "deux mots";
        Assert.Equal((null, "Adresse incorrecte : [compte@]machine[:port]."), (block.SshHost, block.InputError));
        block.SshFingerprint = "abc";
        Assert.Equal((null, "Empreinte attendue : SHA256:…"), (block.SshFingerprint, block.InputError));
        block.WorkDirectory = "relatif";
        Assert.Equal("/var/tmp/ntlike", block.WorkDirectory);
        Assert.NotNull(block.InputError);
        block.Mirror = "ftp://miroir";
        Assert.Equal((null, "Adresse http ou https attendue."), (block.Mirror, block.InputError));
        block.CacheLimit = "beaucoup";
        Assert.Equal("20", block.CacheLimit);
        block.CacheLimit = "0";
        Assert.Equal(("0", null, 0), (block.CacheLimit, block.InputError, bench.Session.Settings.Linux.CacheLimit));
        block.WorkDirectory = "";
        block.Mirror = " https://miroir.exemple.fr/ubuntu ";
        block.WslDirectory = @"D:\Linux";
        Assert.Equal(("/var/tmp/ntlike", "https://miroir.exemple.fr/ubuntu", @"D:\Linux"), (block.WorkDirectory, block.Mirror, block.WslDirectory));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_key_of_the_machine_is_kept_after_an_agreement(bool agreed) => UiThread.Run(async () =>
    {
        using var bench = Bench();
        var block = Block(bench);
        await block.AcceptKeyCommand.ExecuteAsync(null);
        Assert.Equal("Indiquez la machine.", block.InputError);

        block.Kind = LinuxHostKind.Ssh;
        block.SshHost = "linux.exemple.fr";
        block.SshKeyFile = "/cle";
        bench.Dialogs.ConfirmAnswer = agreed;
        await block.AcceptKeyCommand.ExecuteAsync(null);

        Assert.Equal(("Clé SSH", "Accepter cette clé pour linux.exemple.fr ?\n" + FakeLinuxManager.Key), (bench.Dialogs.Messages[^1].Title, bench.Dialogs.Messages[^1].Message));
        Assert.Equal(agreed ? FakeLinuxManager.Key : null, block.SshFingerprint);
        Assert.Equal(agreed ? ["key root@linux.exemple.fr", "status"] : ["key root@linux.exemple.fr"], bench.Host.Linux.Calls);
    });

    [Fact]
    public void Opening_the_page_never_asks_for_a_password() => UiThread.Run(async () =>
    {
        using var bench = Bench();
        var ssh = bench.Session.Settings.Linux;
        ssh.Host = LinuxHostKind.Ssh;
        ssh.Ssh = new LinuxSshSettings { Host = "linux.exemple.fr", HostKeyFingerprint = FakeLinuxManager.Key };
        var block = await ActivatedAsync(bench);
        Assert.Empty(bench.Host.Linux.Calls);

        block.Password.Kind = FogSecretKind.Plain;
        block.Password.Input = "secret";
        Assert.Equal((SecretStorage.Plain, "secret"), (ssh.Ssh.Password!.Storage, ssh.Ssh.Password.Data));
        await ActivatedAsync(bench);
        Assert.Equal(["status"], bench.Host.Linux.Calls);
    });

    [Fact]
    public void A_password_is_asked_on_the_thread_of_the_window() => UiThread.Run(async () =>
    {
        var dispatcher = new RecordingDispatcher();
        var asked = new CountingResolver();
        var resolver = new DispatchedSecretResolver(asked, dispatcher);

        Assert.Equal("réponse", await Task.Run(() => resolver.Resolve(SecretValue.PromptAtBuild("Mot de passe"), "ssh")));
        Assert.Equal(1, dispatcher.Invoked);
        Assert.Equal("réponse", await Task.Run(() => resolver.Resolve(SecretValue.FromPlain("x"), "ssh")));
        Assert.Equal((1, 2), (dispatcher.Invoked, asked.Count));
    });

    private sealed class RecordingDispatcher : IUiDispatcher
    {
        public int Invoked { get; private set; }

        public bool CheckAccess() => false;

        public void Post(Action action) => action();

        public Task InvokeAsync(Action action)
        {
            Invoked++;
            action();
            return Task.CompletedTask;
        }
    }

    private sealed class CountingResolver : ISecretResolver
    {
        public int Count { get; private set; }

        public string? Resolve(SecretValue? secret, string purpose)
        {
            Count++;
            return "réponse";
        }
    }
}
