using System.Text.RegularExpressions;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using static Ntlike.Core.Tests.Execution.TestPlans;

namespace Ntlike.Core.Tests.Execution;

/// <summary>
/// Ruches restées chargées après une exécution interrompue, sous un nom de NTLike ou de DISM : déchargées au début du plan, avant
/// un retour arrière et avant tout chargement sous le même nom, par l'exécuteur natif et par le script exporté.
/// </summary>
public sealed class StaleHiveTests
{
    private const string Software = @"HKLM\NTLIKE_SOFTWARE";
    private const string HiveFile = @"C:\NTLike\Mount\Install\Windows\System32\config\SOFTWARE";
    private const string OwnFile = @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE";
    private const string OtherFile = @"\Device\HarddiskVolume3\Autre\Mount\Install\Windows\System32\config\SOFTWARE";

    /// <summary>Nom que DISM donne à une ruche de l'image qu'il modifie.</summary>
    private const string DismSoftware = @"HKLM\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/NTLike/Mount/Install/Windows/System32/config/SOFTWARE";

    private readonly RecordingObserver _observer = new();
    private readonly InMemoryRegistryEditor _registry = new();
    private readonly FakeProcessRunner _runner = new();

    public StaleHiveTests()
    {
        // reg.exe factice : mêmes refus que Windows (nom déjà pris, ruche non chargée).
        _runner.OnAsync(r => r.FileName == "reg.exe", (request, _, _) => Task.FromResult(Reg(request.Arguments)));
    }

    private static RunProcessAction Load { get; } = RegLoad(Software, HiveFile);

    private static RunProcessAction Unload { get; } = RegCommands.Unload(DefaultToolLocator.Instance, Software);

    private static RunProcessAction RegLoad(string mountKey, string file) => new("reg.exe", $"load \"{mountKey}\" \"{file}\"");

    /// <summary>Plan d'un réglage de registre dans une image montée.</summary>
    private static BuildPlan HivePlan() => Plan(
        Open("mount", "image", [Run("mount")], Run("discard")),
        new PlanStep { Id = "registry", Title = "Registre", Actions = [Load, Run("apply")], Finally = [Unload] },
        Close("unmount", "image", Run("commit")));

    private Task<ExecutionResult> Execute(BuildPlan plan, ExecutionOptions? options = null, IRegistryEditor? registry = null, CancellationToken token = default) =>
        new PlanExecutor(_runner, new InMemoryFileSystem(), new FakeDismService(), registry: registry ?? _registry) { DelayAsync = (_, _) => Task.CompletedTask }
            .ExecuteAsync(plan, options, _observer, token);

    private void Mounted(string mountKey, string? file)
    {
        _registry.Set(mountKey, "Chargée", RegistryValueType.DWord, "1");
        if (file is not null)
        {
            _registry.Set(OfflineHives.LoadedHivesKey, OfflineHives.LoadedHiveValueName(mountKey), RegistryValueType.String, file);
        }
    }

    private ProcessResult Reg(string arguments)
    {
        var match = Regex.Match(arguments, """^(load|unload) "(HKLM\\[^"]+)"(?: "([^"]+)")?$""");
        Assert.True(match.Success, arguments);
        var key = match.Groups[2].Value;
        var loaded = _registry.KeyExists(key);
        if (match.Groups[1].Value == "load")
        {
            if (loaded)
            {
                return FakeProcessRunner.Exit(1, error: "ERREUR : Le processus ne peut pas accéder au fichier.");
            }

            Mounted(key, @"\Device\HarddiskVolume3" + match.Groups[3].Value[2..]);
            return FakeProcessRunner.Ok();
        }

        if (!loaded)
        {
            return FakeProcessRunner.Exit(1, error: "ERREUR : Le paramètre est incorrect.");
        }

        _registry.Apply(
            [RegistryOperation.DeleteKey(key), RegistryOperation.DeleteValue(OfflineHives.LoadedHivesKey, OfflineHives.LoadedHiveValueName(key))],
            verify: false);
        return FakeProcessRunner.Ok();
    }

    [Fact]
    public async Task Hive_left_by_an_interrupted_run_is_unloaded_before_the_first_step()
    {
        Mounted(Software, OwnFile);
        Mounted(@"HKLM\NTLIKE_PE_SYSTEM", @"\Device\HarddiskVolume3\ntlike\mount\Boot\Windows\System32\config\SYSTEM");
        Mounted(@"HKLM\AUTRE_LOGICIEL", @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SOFTWARE");

        var result = await Execute(HivePlan());

        Assert.True(result.Success, result.Error);
        Assert.Equal(
            [
                "reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\"",
                "reg.exe unload \"HKLM\\NTLIKE_PE_SYSTEM\"",
                "tool.exe mount",
                $"reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"{HiveFile}\"",
                "tool.exe apply",
                "reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\"",
                "tool.exe commit",
            ],
            _runner.CommandLines);
        Assert.Contains($"La ruche HKLM\\NTLIKE_SOFTWARE ({OwnFile}) est restée chargée après une exécution interrompue : déchargement.", _observer.Outputs);
        Assert.Empty(_observer.Warnings);
        Assert.True(_registry.KeyExists(@"HKLM\AUTRE_LOGICIEL"));
    }

    [Fact]
    public async Task Hive_left_by_a_killed_dism_is_unloaded_before_the_first_step()
    {
        const string other = @"HKLM\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/Autre/Mount/Install/Windows/System32/config/SOFTWARE";
        Mounted(DismSoftware, OwnFile);
        Mounted(other, OtherFile);

        var result = await Execute(HivePlan());

        Assert.True(result.Success, result.Error);
        Assert.Equal([$"reg.exe unload \"{DismSoftware}\"", "tool.exe mount"], _runner.CommandLines.Take(2));
        Assert.True(_registry.KeyExists(other));
        Assert.Empty(_observer.Warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Hive_of_a_stopped_dism_is_unloaded_before_the_rollback(bool cancelled)
    {
        using var cts = new CancellationTokenSource();
        _runner.OnAsync(r => r.Arguments == "remove", async (_, _, token) =>
        {
            Mounted(DismSoftware, OwnFile);
            if (cancelled)
            {
                await cts.CancelAsync();
                token.ThrowIfCancellationRequested();
            }

            return new ProcessResult(-1, string.Empty, string.Empty, TimeSpan.Zero) { TimedOut = true };
        });

        var result = await Execute(
            Plan(Open("mount", "image", [Run("mount")], Run("discard")), Step("remove", Run("remove")), Close("unmount", "image", Run("commit"))),
            token: cts.Token);

        Assert.Equal(cancelled, result.Cancelled);
        Assert.Equal(["tool.exe mount", "tool.exe remove", $"reg.exe unload \"{DismSoftware}\"", "tool.exe discard"], _runner.CommandLines);
        Assert.Empty(result.RollbackErrors);
    }

    [Fact]
    public async Task Hive_of_unknown_origin_is_unloaded_just_before_the_load()
    {
        Mounted(Software, null);

        var result = await Execute(HivePlan());

        Assert.True(result.Success, result.Error);
        Assert.Equal(
            ["tool.exe mount", "reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\"", $"reg.exe load \"HKLM\\NTLIKE_SOFTWARE\" \"{HiveFile}\""],
            _runner.CommandLines.Take(3));
        Assert.Contains("Une ruche est déjà chargée sous HKLM\\NTLIKE_SOFTWARE, reste d'une exécution interrompue : déchargement préalable.", _observer.Outputs);
        Assert.Empty(_observer.Warnings);
    }

    [Fact]
    public async Task Hive_of_another_mount_folder_is_kept_until_its_name_is_needed_then_unloaded_with_a_warning()
    {
        Mounted(Software, OtherFile);
        Mounted(@"HKLM\NTLIKE_SYSTEM", OtherFile.Replace("SOFTWARE", "SYSTEM", StringComparison.Ordinal));

        var result = await Execute(HivePlan());

        Assert.True(result.Success, result.Error);
        Assert.Equal("tool.exe mount", _runner.CommandLines[0]);
        Assert.Equal("reg.exe unload \"HKLM\\NTLIKE_SOFTWARE\"", _runner.CommandLines[1]);
        Assert.Equal(StepOutcome.SucceededWithWarnings, result.Steps[1].Outcome);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains(OtherFile, warning);
        Assert.Contains("Deux exécutions simultanées", warning);
        Assert.True(_registry.KeyExists(@"HKLM\NTLIKE_SYSTEM"));
    }

    [Fact]
    public async Task Hive_that_cannot_be_unloaded_is_reported_and_the_load_gives_the_real_error()
    {
        Mounted(Software, OwnFile);
        var locked = new FakeProcessRunner();
        locked.On("unload", FakeProcessRunner.Exit(1, error: "ERREUR : Accès refusé."));
        locked.On("load", FakeProcessRunner.Exit(1, error: "ERREUR : Le processus ne peut pas accéder au fichier."));

        var result = await new PlanExecutor(locked, new InMemoryFileSystem(), new FakeDismService(), registry: _registry) { DelayAsync = (_, _) => Task.CompletedTask }
            .ExecuteAsync(HivePlan(), observer: _observer);

        Assert.False(result.Success);
        Assert.Equal("registry", result.FailedStepId);
        Assert.Contains("Le processus ne peut pas accéder au fichier", result.Error);

        // Début du plan, puis avant le chargement, puis bloc « finally » : 1 + 5 tentatives chacun.
        Assert.Equal(18, locked.CommandLines.Count(c => c.Contains("unload", StringComparison.Ordinal)));
        Assert.Contains(_observer.Warnings, w => w.Contains("Décharger la ruche résiduelle HKLM\\NTLIKE_SOFTWARE", StringComparison.Ordinal) && w.Contains("échec toléré", StringComparison.Ordinal));
        Assert.Equal("tool.exe discard", locked.CommandLines[^1]);
    }

    [Fact]
    public async Task Simulation_and_missing_registry_editor_do_nothing()
    {
        Mounted(Software, OwnFile);

        var simulated = await Execute(HivePlan(), new ExecutionOptions { WhatIf = true });

        Assert.True(simulated.Success);
        Assert.Empty(_runner.Requests);
        Assert.DoesNotContain(_observer.Outputs, o => o.Contains("déchargement", StringComparison.Ordinal));

        var runner = new FakeProcessRunner();
        var withoutEditor = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService()).ExecuteAsync(HivePlan());

        Assert.True(withoutEditor.Success);
        Assert.Equal(1, runner.CommandLines.Count(c => c.Contains("unload", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Unreadable_registry_does_not_prevent_the_load()
    {
        var result = await Execute(HivePlan(), registry: new BrokenRegistryEditor());

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, _runner.CommandLines.Count(c => c.Contains("unload", StringComparison.Ordinal)));
        Assert.Empty(_observer.Warnings);
    }

    [Fact]
    public async Task Resuming_in_a_mounted_image_unloads_the_hives_of_the_interrupted_run()
    {
        const string system = @"HKLM\NTLIKE_SYSTEM";
        Mounted(Software, OwnFile);
        Mounted(system, @"\Device\HarddiskVolume3\NTLike\Mount\Install\Windows\System32\config\SYSTEM");

        var result = await Execute(HivePlan(), new ExecutionOptions { StartAtStepId = "registry", ResumeInOpenScopes = true });

        Assert.True(result.Success, result.Error);
        Assert.Equal([$"reg.exe unload \"{Software}\"", $"reg.exe unload \"{system}\""], _runner.CommandLines.Take(2));
        Assert.StartsWith("reg.exe load", _runner.CommandLines[2]);
        Assert.False(_registry.KeyExists(system));
        Assert.Contains($"La ruche {Software} ({OwnFile}) est restée chargée après une exécution interrompue : déchargement.", _observer.Outputs);
        Assert.Equal("tool.exe commit", _runner.CommandLines[^1]);
    }

    [Fact]
    public async Task Resuming_in_a_mounted_image_unloads_the_hives_of_a_killed_dism()
    {
        Mounted(DismSoftware, OwnFile);

        var result = await Execute(HivePlan(), new ExecutionOptions { StartAtStepId = "registry", ResumeInOpenScopes = true });

        Assert.True(result.Success, result.Error);
        Assert.Equal($"reg.exe unload \"{DismSoftware}\"", _runner.CommandLines[0]);
        Assert.False(_registry.KeyExists(DismSoftware));
        Assert.Equal("tool.exe commit", _runner.CommandLines[^1]);
    }

    [Fact]
    public async Task Cancellation_during_the_initial_unload_runs_no_step()
    {
        Mounted(Software, OwnFile);
        using var cts = new CancellationTokenSource();
        var runner = new FakeProcessRunner();
        runner.OnAsync(r => r.Arguments.StartsWith("unload", StringComparison.Ordinal), async (_, _, token) =>
        {
            await cts.CancelAsync();
            token.ThrowIfCancellationRequested();
            return FakeProcessRunner.Ok();
        });

        var result = await new PlanExecutor(runner, new InMemoryFileSystem(), new FakeDismService(), registry: _registry)
            .ExecuteAsync(HivePlan(), observer: _observer, cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Single(runner.Requests);
        Assert.All(result.Steps, s => Assert.Equal(StepOutcome.NotRun, s.Outcome));
        Assert.Equal("mount", result.ResumeStepId);
    }

    [Theory]
    [InlineData(OwnFile, true)]
    [InlineData(@"\Device\HarddiskVolume12\ntlike\MOUNT\Boot\Windows\System32\config\SYSTEM", true)]
    [InlineData(@"\??\C:\NTLike\Mount\Install\Users\Default\NTUSER.DAT", true)]
    [InlineData(@"C:\NTLike\Mount\WinRE\Windows\System32\config\SOFTWARE", true)]
    [InlineData(OtherFile, false)]
    [InlineData(@"\Device\HarddiskVolume3\NTLike\Mountain\config\SOFTWARE", false)]
    [InlineData(@"\Device\HarddiskVolume3\NTLike\Mount", false)]
    [InlineData(@"\Device\HarddiskVolume3", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Hive_file_is_compared_without_its_volume(string? file, bool expected)
    {
        Assert.Equal(expected, OfflineHives.IsLoadedFrom(file, @"C:\NTLike\Mount"));
        Assert.Equal(expected, OfflineHives.IsLoadedFrom(file, @"C:\NTLike\Mount\"));
    }

    [Theory]
    [InlineData(@"\REGISTRY\MACHINE\NTLIKE_PE_SYSTEM", @"HKLM\NTLIKE_PE_SYSTEM")]
    [InlineData(@"\registry\machine\ntlike_software", @"HKLM\ntlike_software")]
    [InlineData(@"\REGISTRY\MACHINE\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/Mount/Users/default/ntuser.dat", @"HKLM\{bf1a281b-ad7b-4476-ac95-f47682990ce7}C:/Mount/Users/default/ntuser.dat")]
    [InlineData(@"\REGISTRY\MACHINE\SOFTWARE", null)]
    [InlineData(@"\REGISTRY\MACHINE\NTLIKE_AUTRE", null)]
    [InlineData(@"\REGISTRY\MACHINE\{autre}", null)]
    [InlineData(@"\REGISTRY\USER\S-1-5-18", null)]
    [InlineData(@"\REGISTRY\A\{bf1a281b-ad7b-4476-ac95-f47682990ce7}", null)]
    [InlineData("", null)]
    public void Only_the_hives_of_ntlike_and_dism_are_recognized(string valueName, string? expected) =>
        Assert.Equal(expected, OfflineHives.InterruptedRoot(valueName));

    [Fact]
    public void Every_mount_name_is_known_and_reserved_to_ntlike()
    {
        Assert.Equal(2 * Enum.GetValues<OfflineHiveKind>().Length, OfflineHives.AllMountedRoots.Count);
        Assert.Equal(OfflineHives.AllMountedRoots.Count, OfflineHives.AllMountedRoots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(OfflineHives.AllMountedRoots, root => Assert.StartsWith(@"HKLM\NTLIKE_", root));
        Assert.Contains(Software, OfflineHives.AllMountedRoots);
        Assert.Contains(@"HKLM\NTLIKE_PE_SOFTWARE", OfflineHives.AllMountedRoots);
        Assert.Equal(@"\REGISTRY\MACHINE\NTLIKE_SOFTWARE", OfflineHives.LoadedHiveValueName(Software));
    }

    /// <summary>Éditeur dont toute lecture échoue (accès refusé…).</summary>
    private sealed class BrokenRegistryEditor : IRegistryEditor
    {
        public bool IsAvailable => true;

        public bool KeyExists(string key) => throw new InvalidOperationException("lecture impossible");

        public uint? ReadDword(string key, string name) => throw new InvalidOperationException("lecture impossible");

        public string? ReadString(string key, string name) => throw new InvalidOperationException("lecture impossible");

        public IReadOnlyList<string> GetValueNames(string key) => throw new InvalidOperationException("lecture impossible");

        public IReadOnlyList<string> Apply(IReadOnlyList<RegistryOperation> operations, bool verify) => throw new InvalidOperationException("écriture impossible");
    }
}
