using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ntlike.Cli.Tests.TestSupport;
using Ntlike.Core.Compose;
using Ntlike.Core.Dism;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;
using Ntlike.Core.Trials;
using Ntlike.Tests.Shared;

namespace Ntlike.Cli.Tests.Commands;

/// <summary><c>ntlike compose</c> : DISM et le catalogue de Microsoft sont simulés, les images sont de vrais fichiers.</summary>
public sealed class ComposeCommandTests : IDisposable
{
    private const string First = "26200.8037", Second = "26200.8117";

    private readonly CliTestHost _host = CliTestHost.Windows();
    private readonly FakeWindowsTools _tools = new();
    private readonly TemporaryDirectory _folder = new();
    private readonly FakeTrialHost _trials = new();

    public ComposeCommandTests()
    {
        _host.Width = 250;
        _host.Services.AddSingleton<IFileSystem>(LocalPathFileSystem.ForThisComputer());
        _host.Services.AddSingleton<IProcessRunner>(_tools);
        _host.Services.AddSingleton<IImageInventory>(_tools);
        _host.Services.AddSingleton<IDismServiceFactory>(new Factory(_tools));
        _host.Services.AddSingleton<ITrialHost>(_trials);
        FakeWindowsTools.Media(_folder.File("support"), "26200.8000", "Core", "Professional");
        Publish(1, First, 5100001);
    }

    private string Workspace => _folder.File("travail");

    private string Image => Path.Combine(Workspace, "Output", "Bureautique.iso");

    public void Dispose()
    {
        _host.Dispose();
        _folder.Dispose();
    }

    [Fact]
    public void One_request_makes_an_up_to_date_image_and_keeps_it_so()
    {
        var made = Run("compose", "Bureautique", "--source", _folder.File("support"), "--edition", "Professional", "--yes");
        Assert.True(made.ExitCode == ExitCodes.Success, made.All);
        Assert.Contains("Construite", made.Output);
        // Le support donné ne dit que la base, pas la version.
        Assert.Contains("Du nouveau", Run("compose", "Bureautique", "--updates", "none", "--what-if", "--if-newer").Output);
        Assert.Contains($"{Image} (26100.8037", made.Output);
        Assert.Contains("KB5100001", made.Output);
        Assert.True(File.Exists(Image));

        // Rien de publié : la tâche planifiée finit bien, sans rien demander ni construire.
        _tools.Commands.Clear();
        var idle = Run("compose", "Bureautique", "--if-newer");
        Assert.True(idle.ExitCode == ExitCodes.Success, idle.All);
        Assert.Contains("À jour", idle.Output);
        Assert.Empty(_tools.Commands);
        Assert.Contains("À jour", Run("compose", "check", "Bureautique").Output);

        Publish(2, Second, 5100002);
        var check = Json("compose", "check", "Bureautique", "--json");
        Assert.Equal(("planned", true), (check.GetProperty("state").GetString(), check.GetProperty("needed").GetBoolean()));
        Assert.Contains("KB5100002", check.GetProperty("reasons")[0].GetString());
        Assert.Empty(_tools.Commands);

        var again = Json("compose", "build", "--all", "--if-newer", "--json");
        Assert.Equal(("built", FakeWindowsTools.Written(Second)), (again[0].GetProperty("state").GetString(), again[0].GetProperty("version").GetString()));

        // Le catalogue ne répond pas : jamais « à jour ».
        _host.Updates.Failure = new UpdateCatalogException(CatalogErrorKind.Network, "Catalogue injoignable.", "https://catalogue.test/");
        Assert.Equal(ExitCodes.RemoteServiceFailed, Run("compose", "Bureautique", "--if-newer").ExitCode);
        Assert.Equal(ExitCodes.RemoteServiceFailed, Run("compose", "check", "Bureautique").ExitCode);
    }

    [Fact]
    public void Definitions_are_kept_listed_changed_and_forgotten()
    {
        Assert.Contains("Aucune composition", Run("compose", "list").Output);
        var set = Run("compose", "set", "--system", "windows11", "--release", "26H2", "--edition", "Professional", "--language", "fr-FR", "--language", "de-DE", "--trial", "whenPossible");
        Assert.True(set.ExitCode == ExitCodes.Success, set.All);
        Assert.Contains("Windows 11 Pro 26H2 fr-FR de-DE", Run("compose", "list").Output);

        var changed = Json("compose", "set", "Windows 11 Pro 26H2 fr-FR de-DE", "--updates", "26100.4349", "--release", "none", "--format", "wim", "-o", @"{output}\pro.wim", "--json").GetProperty("definition");
        Assert.Equal(("build", "26100.4349", "wim", "whenPossible"),
            (changed.GetProperty("updates").GetString(), changed.GetProperty("build").GetString(), changed.GetProperty("result").GetString(), changed.GetProperty("trial").GetString()));
        Assert.Equal(["Professional"], changed.GetProperty("editions").EnumerateArray().Select(e => e.GetString()));
        Assert.False(changed.TryGetProperty("version", out _));

        var linux = Json("compose", "set", "Serveur", "--system", "ubuntu", "--edition", "live-server", "--json").GetProperty("definition");
        Assert.Equal(("linux", "ubuntu", "live-server"), (linux.GetProperty("system").GetString(), linux.GetProperty("distribution").GetString(), linux.GetProperty("variant").GetString()));

        Assert.Contains("jusqu'à 26100.4349", Run("compose", "show", "Windows 11 Pro 26H2 fr-FR de-DE").Output);
        Assert.Equal(ExitCodes.Success, Run("compose", "delete", "Serveur", "--yes").ExitCode);
        Assert.DoesNotContain("Serveur", Run("compose", "list").Output);
    }

    [Theory]
    [InlineData("Composition introuvable", "compose", "Inconnue", "--if-newer")]
    [InlineData("Indiquez une composition", "compose", "build", "--yes")]
    [InlineData("--all vaut", "compose", "build", "Nom", "--all")]
    [InlineData("Aucune composition", "compose", "build", "--all", "--yes")]
    [InlineData("Valeur inconnue pour --format", "compose", "set", "x", "--format", "zip")]
    [InlineData("Architecture inconnue", "compose", "set", "x", "--architecture", "vax")]
    [InlineData("Build à atteindre illisible", "compose", "set", "x", "--updates", "hier")]
    [InlineData("Confirmation impossible", "compose", "set-moi", "--system", "windows11")]
    public void Refused_requests_say_why(string message, params string[] arguments)
    {
        var result = Run(arguments);
        Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
        Assert.Contains(message, result.Errors);
    }

    /// <summary>Une définition abîmée ne disparaît pas : elle est dite illisible, et la tâche de la nuit ne finit pas comme si tout allait bien.</summary>
    [Fact]
    public void A_definition_that_cannot_be_read_is_never_left_out_without_a_word()
    {
        var made = Run("compose", "Bureautique", "--source", _folder.File("support"), "--edition", "Professional", "--yes");
        Assert.True(made.ExitCode == ExitCodes.Success, made.All);
        var broken = Path.Combine(Workspace, CompositionStore.FolderName, "Parc.composition.json");
        File.WriteAllText(broken, """{ "name": "Parc", "trial": "oui" }""");

        var list = Run("compose", "list");
        Assert.Equal(ExitCodes.Success, list.ExitCode);
        Assert.Contains("Bureautique", list.Output);
        Assert.Contains("Parc", list.Output);
        Assert.Contains("Illisible", list.Output);
        Assert.Equal(1, Json("compose", "list", "--json").GetArrayLength());
        Assert.Contains("Composition illisible : Parc", Run("compose", "list", "--json").Errors);

        foreach (var arguments in new string[][] { ["compose", "show", "Parc"], ["compose", "build", "Parc", "--if-newer"], ["compose", "check", "Parc"] })
        {
            var refused = Run(arguments);
            Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
            Assert.Contains("Composition illisible : Parc", refused.Errors);
            Assert.Contains("trial", refused.Errors);
        }

        // Les autres sont faites, puis la commande dit ce qui n'a pas été tenu à jour.
        var all = Run("compose", "build", "--all", "--if-newer");
        Assert.Equal(ExitCodes.ValidationFailed, all.ExitCode);
        Assert.Contains("À jour", all.Output);
        Assert.Contains("Composition illisible : Parc", all.Errors);
        var json = Run("compose", "build", "--all", "--if-newer", "--json");
        Assert.Equal(["nothingToDo", "refused"], JsonDocument.Parse(json.Output).RootElement.EnumerateArray().Select(e => e.GetProperty("state").GetString()));

        File.Delete(Path.Combine(Workspace, CompositionStore.FolderName, "Bureautique.composition.json"));
        Assert.Contains("Composition illisible : Parc", Run("compose", "build", "--all", "--if-newer").Errors);
    }

    /// <summary>« compose set » ne remplace pas une définition illisible par une composition neuve du même nom ; « compose delete » l'oublie.</summary>
    [Fact]
    public void An_unreadable_definition_is_never_replaced_by_a_new_one()
    {
        var file = Path.Combine(Workspace, CompositionStore.FolderName, "Parc.composition.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var broken = """{ "name": "Parc", "source": "D:\\ISO\\support", "editions": ["Professional"], "result": "wim", "trial": "oui" }""";
        File.WriteAllText(file, broken);

        foreach (var arguments in new string[][] { ["compose", "set", "Parc", "--trial", "required"], ["compose", "Parc", "--trial", "required", "--what-if"], ["compose", "build", "Parc", "--updates", "latest", "--yes"] })
        {
            var refused = Run(arguments);
            Assert.True(refused.ExitCode == ExitCodes.ValidationFailed, refused.All);
            Assert.Contains("Composition illisible : Parc", refused.Errors);
            Assert.Contains("trial", refused.Errors);
            Assert.Equal(broken, File.ReadAllText(file));
        }

        // Un fichier copié sous un nom qui n'est pas de NTLike : illisible lui aussi, et oublié de la même façon.
        var copied = Path.Combine(Workspace, CompositionStore.FolderName, "Mon parc.composition.json");
        File.WriteAllText(copied, """{ "name": "Mon parc" }""");
        Assert.Contains("Illisible", Run("compose", "list").Output);
        Assert.Equal(ExitCodes.ValidationFailed, Run("compose", "set", "Mon parc", "--trial", "required").ExitCode);

        Assert.Equal(ExitCodes.Success, Run("compose", "delete", "Mon parc", "--yes").ExitCode);
        Assert.Equal(ExitCodes.Success, Run("compose", "delete", "Parc", "--yes").ExitCode);
        Assert.False(File.Exists(file) || File.Exists(copied));
        Assert.Contains("Aucune composition", Run("compose", "list").Output);
        Assert.Equal(ExitCodes.InvalidArguments, Run("compose", "delete", "Parc", "--yes").ExitCode);
    }

    [Fact]
    public void Building_needs_an_elevated_windows_but_looking_does_not()
    {
        _host.Host.IsElevated = false;
        string[] build = ["compose", "Bureautique", "--source", _folder.File("support"), "--yes"];
        Assert.Equal(ExitCodes.NotElevated, Run(build).ExitCode);
        Assert.Equal(ExitCodes.Success, Run("compose", "Bureautique", "--what-if").ExitCode);
        _host.Host.IsWindows = false;
        Assert.Equal(ExitCodes.WindowsRequired, Run(build).ExitCode);
        Assert.False(File.Exists(Image));
    }

    [Fact]
    public void A_required_trial_that_cannot_run_publishes_nothing()
    {
        _trials.Status = new TrialHostStatus { State = TrialHostState.NotSupported };
        var refused = Run("compose", "Bureautique", "--source", _folder.File("support"), "--trial", "required", "--yes");
        Assert.Equal(ExitCodes.ValidationFailed, refused.ExitCode);
        Assert.Contains("Essai impossible", refused.Errors);
        Assert.Empty(_tools.Commands);
        Assert.Equal(ExitCodes.Success, Run("compose", "Bureautique", "--without-trial", "--yes").ExitCode);
        Assert.True(File.Exists(Image));
    }

    /// <summary>« build --resume » ne refait pas d'un preset seul le plan d'une composition : sans ses mises à jour ni son essai, une autre image sortirait.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_stopped_composition_is_resumed_by_itself_even_from_the_build_command(bool kept)
    {
        var preset = _folder.File("poste.ntlike.json");
        PresetSerializer.SaveFile(preset, new Preset { Name = "Poste" });
        _tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        var stopped = Run("compose", "Bureautique", "--source", _folder.File("support"), "--edition", "Professional", "--preset", preset, "--yes");
        Assert.True(stopped.ExitCode == ExitCodes.ExecutionFailed, stopped.All);
        (_tools.Fails, string[] resume) = (null, ["build", preset, "--source", _folder.File("support"), "--resume", "--yes"]);
        _tools.Commands.Clear();
        if (!kept)
        {
            Assert.Equal(ExitCodes.Success, Run("compose", "delete", "Bureautique", "--yes").ExitCode);
            var refused = Run(resume);
            Assert.Equal(ExitCodes.InvalidArguments, refused.ExitCode);
            Assert.Contains("« Bureautique »", refused.Errors);
            Assert.Contains("ntlike compose build", refused.Errors);
            Assert.Empty(_tools.Commands);
            return;
        }

        var resumed = Run(resume);
        Assert.True(resumed.ExitCode == ExitCodes.Success, resumed.All);
        Assert.Contains("Construite", resumed.Output);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(Image)).ServicePackBuild);
        Assert.DoesNotContain(_tools.Commands, c => c.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.Contains("À jour", Run("compose", "Bureautique", "--if-newer").Output);
    }

    /// <summary>
    /// Arrêtée par une version qui n'écrivait pas son nom dans le journal, la construction d'une composition revient quand même à elle : reprise
    /// du preset seul, elle laisserait une image sans nom de composition, et la composition « pas encore construite ».
    /// </summary>
    [Fact]
    public void A_composition_stopped_by_an_older_version_is_resumed_by_itself_too()
    {
        var preset = _folder.File("poste.ntlike.json");
        PresetSerializer.SaveFile(preset, new Preset { Name = "Poste" });
        _tools.Fails = c => c.Contains("création de l'ISO", StringComparison.Ordinal) ? 5 : null;
        var stopped = Run("compose", "Bureautique", "--source", _folder.File("support"), "--edition", "Professional", "--preset", preset, "--yes");
        Assert.True(stopped.ExitCode == ExitCodes.ExecutionFailed, stopped.All);
        var journals = Directory.GetFiles(Path.Combine(Workspace, "Constructions"), "journal*.json", SearchOption.AllDirectories);
        Assert.NotEmpty(journals);
        foreach (var journal in journals)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(journal))!.AsObject();
            Assert.True(node.Remove("composition"), journal);
            File.WriteAllText(journal, node.ToJsonString());
        }

        _tools.Fails = null;
        _tools.Commands.Clear();
        var resumed = Run("build", preset, "--source", _folder.File("support"), "--resume", "--yes");
        Assert.True(resumed.ExitCode == ExitCodes.Success, resumed.All);
        Assert.Contains("Construite", resumed.Output);
        Assert.Equal(8037, Assert.Single(WindowsImageReader.ReadEditions(Image)).ServicePackBuild);
        Assert.Equal(["Bureautique.iso"], Directory.GetFiles(Path.Combine(Workspace, "Output"), "*.iso").Select(Path.GetFileName));
        Assert.DoesNotContain(_tools.Commands, c => c.Contains("/Mount-Image", StringComparison.Ordinal));
        Assert.Contains("À jour", Run("compose", "Bureautique", "--if-newer").Output);
    }

    private void Publish(int number, string build, int kb)
    {
        var name = $"windows11.0-kb{kb}-x64_{number:d40}.msu";
        _host.Updates.Contents[name] = FakeWindowsTools.CumulativeFile(build);
        _host.Updates.Add(number, $"2026-01 Cumulative Update for Windows 11, version 25H2 for x64-based Systems (KB{kb}) ({build})", $"2026-01-{number + 8:00}", name);
    }

    private CliResult Run(params string[] arguments) => _host.Run([.. arguments, "--workspace", Workspace]);

    private JsonElement Json(params string[] arguments)
    {
        var result = Run(arguments);
        Assert.True(result.ExitCode == ExitCodes.Success, result.All);
        return JsonDocument.Parse(result.Output).RootElement;
    }

    private sealed class Factory(IDismService dism) : IDismServiceFactory
    {
        public IDismService Create(DismServiceOptions options) => dism;
    }
}
