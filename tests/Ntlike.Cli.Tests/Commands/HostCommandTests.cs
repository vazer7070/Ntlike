using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Execution;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;

namespace Ntlike.Cli.Tests.Commands;

/// <summary>Commandes <c>ntlike host</c> avec un ordinateur simulé : le registre dit son nom, PowerShell rend un résultat choisi.</summary>
public sealed class HostCommandTests : IDisposable
{
    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly TemporaryDirectory _folder = new();

    private const string Compliant = """{"format":1,"kind":"ntlike-installed","written":"2026-12-29T08:00:00Z","preset":"Poste","computer":{"name":"PC-12","edition":"Professional","release":"25H2","version":"26200.6584"},"differences":[],"notes":[],"incomplete":false}""";

    private const string Different = """{"format":1,"kind":"ntlike-installed","written":"2026-12-29T08:00:00Z","preset":"Poste","computer":{"name":"PC-12","edition":"Professional","release":"25H2","version":"26200.6584"},"differences":[{"section":"services","kind":"different","name":"Spooler","expected":"désactivé","actual":"automatique"},{"section":"components","kind":"present","name":"Clipchamp","expected":"","actual":""}],"notes":["Présence non vérifiable : Outil"],"incomplete":false}""";

    public HostCommandTests()
    {
        var registry = new InMemoryRegistryEditor();
        const string version = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        registry.Set(version, "EditionID", RegistryValueType.String, "Professional");
        registry.Set(version, "DisplayVersion", RegistryValueType.String, "25H2");
        registry.Set(version, "CurrentBuildNumber", RegistryValueType.String, "26200");
        registry.Set(version, "UBR", RegistryValueType.DWord, "6584");
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName", "ComputerName", RegistryValueType.String, "PC-12");
        registry.Set(@"HKLM\SYSTEM\CurrentControlSet\Control\Nls\Language", "InstallLanguage", RegistryValueType.String, "040C");
        _host.Services.AddSingleton<IRegistryEditor>(registry);
    }

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    private string Preset()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        preset.Services.Remove.Add("DiagTrack");
        return _folder.Write("poste.ntlike.json", PresetSerializer.Save(preset));
    }

    /// <summary>Le script de comparaison écrit <paramref name="json"/> ; une section de correction rend <paramref name="exitCode"/>.</summary>
    private void Answer(string? json, int exitCode = 0) => _host.Runner.Handler = request =>
    {
        if (request.Arguments.IndexOf("-Output \"", StringComparison.Ordinal) is > 0 and var at && json is not null)
        {
            _host.Files.Add(request.Arguments[(at + 9)..].Split('"')[0], json);
        }

        return FakeProcessRunner.Ok(exitCode: exitCode);
    };

    [Fact]
    public void Info_ShowsThisComputer()
    {
        var result = _host.Run("host", "info", "--json");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        var root = JsonDocument.Parse(result.Output).RootElement;
        Assert.Equal("PC-12", root.GetProperty("computer").GetString());
        Assert.Equal("26200.6584", root.GetProperty("version").GetString());
        Assert.Equal("fr-FR", root.GetProperty("language").GetString());
        Assert.Contains("PC-12", _host.Run("host", "info").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_ExitCodeSaysWhetherTheComputerDiffers()
    {
        Answer(Compliant);
        var same = _host.Run("host", "check", Preset());
        Assert.Equal(ExitCodes.Success, same.ExitCode);
        Assert.Contains("PC-12 : Conforme", same.Output, StringComparison.Ordinal);

        Answer(Different);
        var html = _folder.File("poste.html");
        var other = _host.Run("host", "check", Preset(), "--users", "-o", html);
        Assert.Equal(ExitCodes.ChecksFailed, other.ExitCode);
        Assert.Contains("PC-12 : 2 différences", other.Output, StringComparison.Ordinal);
        Assert.Contains("Spooler : automatique au lieu de désactivé", other.Output, StringComparison.Ordinal);
        Assert.Contains("Clipchamp : présent", other.Output, StringComparison.Ordinal);
        Assert.Contains("Spooler", File.ReadAllText(html), StringComparison.Ordinal);
        Assert.Contains(" -Users", _host.Runner.Requests[^1].Arguments, StringComparison.Ordinal);

        // Ni script, ni résultat laissés dans l'espace de travail.
        Assert.DoesNotContain(_host.Files.Files.Keys, k => k.Contains("Installed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Check_WithoutResult_Fails()
    {
        Answer(null, 1);
        var result = _host.Run("host", "check", Preset(), "--json");

        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("La comparaison n'a pas abouti.", result.Errors, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_WhatIf_RunsNothing()
    {
        var result = _host.Run("host", "apply", Preset(), "--what-if");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Empty(_host.Runner.Requests);
        Assert.Contains("Services", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Apply_NamesTheComputer_AndAsksToRestart()
    {
        var refused = _host.Run("host", "apply", Preset());
        Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);

        _host.Interactive = true;
        _host.Input.Add("n");
        var asked = _host.Run("host", "apply", Preset());
        Assert.Equal(ExitCodes.Cancelled, asked.ExitCode);
        Assert.Contains("Modifier PC-12 (", asked.Output, StringComparison.Ordinal);
        Assert.Empty(_host.Runner.Requests);

        Answer(null, 3010);
        var done = _host.Run("host", "apply", Preset(), "--yes", "--users");
        Assert.True(done.ExitCode == ExitCodes.RestartRequired, done.All);
        Assert.Contains("PC-12 doit redémarrer.", done.Errors, StringComparison.Ordinal);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("-Section services -Computer \"PC-12\" -Users", StringComparison.Ordinal));
        Assert.Contains("Rapport : ", done.Output, StringComparison.Ordinal);

        // Une correction arrêtée n'est pas une construction à reprendre.
        Assert.Contains(_host.Files.Files, f => f.Key.EndsWith("rapport.json", StringComparison.OrdinalIgnoreCase) && f.Value.Contains("PC-12", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_NamesBothEditions_BeforeAChangeWithoutReturn()
    {
        var file = _folder.Write("edition.ntlike.json", PresetSerializer.Save(new Preset { Name = "Édition", Settings = new SystemSettingsOptions { Edition = "Education" } }));
        _host.Interactive = true;
        _host.Input.Add("n");

        var asked = _host.Run("host", "apply", file);

        Assert.Equal(ExitCodes.Cancelled, asked.ExitCode);
        var output = string.Join(' ', asked.Output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("PC-12 passe de Windows 11 Professionnel à Windows 11 Éducation : Windows redémarre seul dans les deux heures. Modifier PC-12 (", output, StringComparison.Ordinal);
        Assert.Empty(_host.Runner.Requests);
    }

    /// <summary>Un script court répond <paramref name="json"/> quand la ligne de commande contient <paramref name="fragment"/>.</summary>
    private void Reply(string fragment, string json, int exitCode = 0) => _host.Runner.Handler = request =>
        FakeProcessRunner.Ok(request.Arguments.Contains(fragment, StringComparison.Ordinal) ? "##ntlike result " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)) + "\r\n" : string.Empty, exitCode: exitCode);

    [Fact]
    public void Repair_ChecksOrRepairsTheChosenSteps()
    {
        Reply("repair-", """{"kind":"wmi","state":"damaged","text":"Dépôt incohérent","details":["Repository is inconsistent"],"restart":false}""");
        var check = _host.Run("host", "repair", "wmi", "--check");
        Assert.True(check.ExitCode == ExitCodes.ChecksFailed, check.All);
        Assert.Contains("WMI : Dépôt incohérent", check.Output, StringComparison.Ordinal);
        Assert.Equal("Damaged", JsonDocument.Parse(_host.Run("host", "repair", "wmi", "--check", "--json").Output).RootElement[0].GetProperty("state").GetString(), ignoreCase: true);

        Answer(null);
        var repaired = _host.Run("host", "repair", "boot", "store", "--yes");
        Assert.True(repaired.ExitCode == ExitCodes.Success, repaired.All);
        Assert.Contains("Ce Windows devient celui qui démarre par défaut.", repaired.All, StringComparison.Ordinal);
        Assert.Equal(["store", "boot"], _host.Runner.Requests.Select(r => r.Arguments).Where(a => a.Contains("-Repair ", StringComparison.Ordinal)).Select(a => a.Split("-Repair ")[1].Split(' ')[0]));
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("host", "repair", "disque").ExitCode);
    }

    /// <summary>Un disque virtuel n'est attaché lui-même que pour exécuter un plan ; tout le reste lit un disque enfant.</summary>
    [Fact]
    public void VirtualDisk_IsOnlyWrittenByAPlanThatRuns()
    {
        var disks = new List<string>();
        _host.Services.AddSingleton<IImageInventory>(new EmptyInventory());
        _host.Files.Add(@"F:\Windows\System32\config\SOFTWARE", string.Empty);
        _host.Runner.Handler = request =>
        {
            if (!request.Arguments.Contains("disk-", StringComparison.Ordinal))
            {
                disks.Add(request.Arguments.Contains("-Repair ", StringComparison.Ordinal) ? "répare" : "autre");
                return FakeProcessRunner.Ok("##ntlike result " + Convert.ToBase64String("""{"kind":"store","state":"healthy","text":"Sain"}"""u8.ToArray()) + "\r\n");
            }

            var script = _host.Files.Files.Single(f => f.Key.Contains("disk-", StringComparison.Ordinal)).Value;
            var copy = !script.Contains("\r\n$NtlCopy = $null\r\n", StringComparison.Ordinal);
            disks.Add((script.Contains("$NtlAttach = $true", StringComparison.Ordinal) ? "attache " : "détache ") + (copy ? "l'enfant" : "le disque"));
            return FakeProcessRunner.Ok("##ntlike result " + Convert.ToBase64String("""{"root":"F:\\","attached":true,"children":["poste_1.avhdx"]}"""u8.ToArray()) + "\r\n");
        };

        var check = _host.Run("host", "repair", "store", "--check", "--target", @"D:\VM\poste.vhdx");
        Assert.True(check.ExitCode == ExitCodes.Success, check.All);
        Assert.Equal(["attache l'enfant", "autre", "détache l'enfant"], disks);

        disks.Clear();
        var repaired = _host.Run("host", "repair", "store", "--yes", "--target", @"D:\VM\poste.vhdx");
        Assert.True(repaired.ExitCode == ExitCodes.Success, repaired.All);
        Assert.Contains("Modifier poste.vhdx rend inutilisable : poste_1.avhdx.", repaired.Errors, StringComparison.Ordinal);
        Assert.Equal(["attache l'enfant", "détache l'enfant", "attache le disque", "répare", "détache le disque"], disks);
    }

    private sealed class EmptyInventory : IImageInventory
    {
        public Task<IReadOnlyList<ImageServiceInfo>> GetServicesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageServiceInfo>>([]);

        public Task<IReadOnlyList<ImageTaskInfo>> GetTasksAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageTaskInfo>>([]);

        public Task<IReadOnlyList<ImageSystemAppInfo>> GetSystemAppsAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageSystemAppInfo>>([]);

        public Task<IReadOnlyList<ImageCbsPackageInfo>> GetPackagesAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageCbsPackageInfo>>([]);

        public Task<IReadOnlyList<ImageDriverInfo>> GetDriversAsync(string imageRoot, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageDriverInfo>>([]);

        public Task<IReadOnlyList<ImageFileInfo>> ListFolderAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ImageFileInfo>>([]);

        public Task<long> MeasureAsync(string imageRoot, string relativePath, CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task<OfflineRegistryKey?> ReadRegistryKeyAsync(string imageRoot, string key, CancellationToken cancellationToken = default) => Task.FromResult<OfflineRegistryKey?>(new OfflineRegistryKey(key, [], []));
    }

    [Fact]
    public void Upgrade_ChecksFirst_ThenRuns_AndReadsTheResult()
    {
        const string check = """{"edition":"Windows 11 Pro","version":"26200.7462","languages":["fr-FR"],"architecture":"x64","from":"26200.6584","findings":[]}""";
        _host.Files.Add(@"D:\Win11.iso", string.Empty);
        Reply("upgrade-", check);
        var possible = _host.Run("host", "upgrade", @"D:\Win11.iso", "--check");
        Assert.True(possible.ExitCode == ExitCodes.Success, possible.All);
        Assert.Contains("Mise à niveau possible", possible.Output, StringComparison.Ordinal);

        Reply("upgrade-", check, 3010);
        _host.Runner.Handler = Chain(_host.Runner.Handler!, check);
        var done = _host.Run("host", "upgrade", @"D:\Win11.iso", "--preset", Preset(), "--yes");
        Assert.True(done.ExitCode == ExitCodes.RestartRequired, done.All);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("-Action Upgrade -Apply ", StringComparison.Ordinal));

        Reply("upgrade-", check.Replace("[]", """[{"severity":"error","text":"Langue différente","detail":"en-US"}]""", StringComparison.Ordinal));
        var blocked = _host.Run("host", "upgrade", @"D:\Win11.iso", "--scan");
        Assert.Equal(ExitCodes.ChecksFailed, blocked.ExitCode);
        Assert.Contains("Langue différente", blocked.Output, StringComparison.Ordinal);

        Reply("upgrade-", """{"state":"failed","code":"0xC1900208","text":"Échec 0xC1900208","advice":"Application incompatible","details":[],"logs":""}""");
        var result = _host.Run("host", "upgrade", "--result");
        Assert.Equal(ExitCodes.ChecksFailed, result.ExitCode);
        Assert.Contains("Application incompatible", result.Output, StringComparison.Ordinal);

        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("host", "upgrade").ExitCode);
        var script = _folder.File("niveau.ps1");
        Assert.Equal(ExitCodes.Success, _host.Run("host", "upgrade", @"\\nas\win11", "--script", script).ExitCode);
        Assert.Contains(@"\\nas\win11", File.ReadAllText(script), StringComparison.Ordinal);

        // Avec un preset, celui-ci est écrit à côté et appliqué, comme par la commande.
        Assert.False(File.Exists(_folder.File("niveau.preset.ps1")));
        Assert.Equal(ExitCodes.Success, _host.Run("host", "upgrade", @"\\nas\win11", "--preset", Preset(), "--users", "--script", script, "--force").ExitCode);
        Assert.Contains("$NtlApply = 'niveau.preset.ps1'", File.ReadAllText(script), StringComparison.Ordinal);
        Assert.Contains("$NtlUsers = $true", File.ReadAllText(script), StringComparison.Ordinal);
        Assert.Contains("Clipchamp", File.ReadAllText(_folder.File("niveau.preset.ps1")), StringComparison.Ordinal);

        // Le contrôle répond 0 ; seule la mise à niveau demande un redémarrage.
        static Func<ProcessRequest, ProcessResult?> Chain(Func<ProcessRequest, ProcessResult?> upgrade, string check) => request =>
            request.Arguments.Contains("-Action Upgrade", StringComparison.Ordinal) ? upgrade(request)
                : FakeProcessRunner.Ok("##ntlike result " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(check)) + "\r\n");
    }

    [Fact]
    public void Keep_ShowsThenChangesTheTask()
    {
        Reply("keep-", """{"registered":true,"preset":"Poste","version":"26200.6584","written":"2026-12-28T07:00:00Z","removed":2,"failed":0,"log":""}""");
        Assert.Contains("26200.6584", _host.Run("host", "keep").Output, StringComparison.Ordinal);

        Answer(null);
        Assert.Equal(ExitCodes.Success, _host.Run("host", "keep", Preset(), "--yes").ExitCode);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("-Action Register", StringComparison.Ordinal));
        Assert.Equal(ExitCodes.Success, _host.Run("host", "keep", "--remove", "--yes").ExitCode);
        Assert.Contains(_host.Runner.Requests, r => r.Arguments.Contains("-Action Unregister", StringComparison.Ordinal));
    }

    [Fact]
    public void Updates_AreListed_Chosen_AndTheirHistoryRead()
    {
        const string list = """{"items":[{"id":"a","title":"Cumulative (KB5072033)","kb":5072033,"size":1048576,"category":"Sécurité","driver":false,"optional":false,"downloaded":false,"restart":true},{"id":"b","title":"Intel - net","kb":0,"size":0,"category":"Pilotes","driver":true,"optional":false,"downloaded":false,"restart":false}]}""";
        Reply("updates-", list);
        Assert.Contains("Cumulative (KB5072033) (Sécurité, 1 Mo)", _host.Run("host", "updates").Output.Replace('\u00A0', ' ').Replace('\u202F', ' '), StringComparison.Ordinal);
        Assert.Equal(2, JsonDocument.Parse(_host.Run("host", "updates", "--json").Output).RootElement.GetArrayLength());

        var installed = _host.Run("host", "updates", "--install", "--yes");
        Assert.True(installed.ExitCode == ExitCodes.Success, installed.All);
        Assert.Contains("Cumulative (KB5072033)", installed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Intel", installed.Output, StringComparison.Ordinal);
        Assert.Contains("KB1 n'est pas proposée à PC-12.", _host.Run("host", "updates", "KB1", "--yes").All, StringComparison.Ordinal);

        Reply("updates-", """{"items":[{"date":"2026-12-10T08:00:00Z","title":"Cumulative","kb":5072033,"state":"failed","uninstall":false,"code":"0x80073712","meaning":"Magasin de composants endommagé"}]}""");
        Assert.Contains("échec 0x80073712 : Magasin de composants endommagé", _host.Run("host", "updates", "--history").Output, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidArguments, _host.Run("host", "updates", "abc").ExitCode);
    }

    [Fact]
    public void Updates_OfAPreset_GoThroughDism()
    {
        var package = _folder.Write("windows11.0-kb5072033-x64.msu", "MSCF");
        var preset = new Preset { Name = "Mises à jour" };
        preset.Components.RemoveAppx.Add("Clipchamp.Clipchamp");
        preset.Updates.Packages.Add(new UpdatePackage { Path = package });
        var file = _folder.Write("maj.ntlike.json", PresetSerializer.Save(preset));

        var simulated = _host.Run("host", "updates", "--preset", file, "--what-if");
        Assert.True(simulated.ExitCode == ExitCodes.Success, simulated.All);
        Assert.Contains("windows11.0-kb5072033-x64.msu", simulated.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Clipchamp", simulated.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Draft_ExplainsAMissingImage()
    {
        var output = _folder.File("poste-lu.ntlike.json");
        var result = _host.Run("host", "draft", @"D:\absent.wim", "-o", output);
        Assert.Equal(ExitCodes.ExecutionFailed, result.ExitCode);
        Assert.Contains("install.wim", result.Errors, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Script_IsWrittenAnywhere()
    {
        using var linux = new CliTestHost();
        var output = _folder.File("poste.ps1");

        Assert.Equal(ExitCodes.Success, linux.Run("host", "script", Preset(), "-o", output).ExitCode);
        Assert.Contains("Clipchamp.Clipchamp", File.ReadAllText(output), StringComparison.Ordinal);
        Assert.Equal(ExitCodes.InvalidArguments, linux.Run("host", "script", Preset(), "-o", output).ExitCode);
    }

    [Fact]
    public void Commands_NeedWindowsAndElevation()
    {
        using var linux = new CliTestHost();
        Assert.Equal(ExitCodes.WindowsRequired, linux.Run("host", "info").ExitCode);
        using var user = CliTestHost.Windows(elevated: false);
        Assert.Equal(ExitCodes.NotElevated, user.Run("host", "check", Preset()).ExitCode);
    }
}
