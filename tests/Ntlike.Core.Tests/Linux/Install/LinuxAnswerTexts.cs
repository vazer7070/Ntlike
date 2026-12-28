using System.Text.Json.Nodes;
using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Validation;
using Ntlike.Tests.Shared;
using YamlDotNet.RepresentationModel;

namespace Ntlike.Core.Tests.Linux.Install;

/// <summary>Contenu que <c>linux.install</c> ajoute au support d'une image d'exemple.</summary>
internal static class LinuxAnswerTexts
{
    /// <summary>Une image de chaque installeur que NTLike sait préparer.</summary>
    public static IEnumerable<LinuxImageInfo> EveryImage() => new[]
    {
        LinuxSamples.UbuntuServer(), LinuxSamples.UbuntuDesktop(), LinuxSamples.DebianInstaller(), LinuxSamples.UbuntuLegacy(), LinuxSamples.Mint(),
        LinuxSamples.AlmaLinux(), LinuxSamples.Arch(), LinuxSamples.FedoraLive(), LinuxSamples.Leap15(), LinuxSamples.Leap16(),
    }.Where(i => LinuxAnswerWriter.For(i.Installer) is { IsAvailable: true });

    public static SecretValue Plain(string value) => new() { Storage = SecretStorage.Plain, Data = value };

    public static LinuxMediaContent Content(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Install.Enabled = true;
        change(preset.Linux);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var common = new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs());
        var content = new LinuxMediaContent();
        new LinuxInstallModule().PlanMedia(content, new LinuxPlanContext(common, image));
        Assert.DoesNotContain(common.Issues, i => i.Severity == IssueSeverity.Error);
        return content;
    }

    /// <summary>Fichier de réponses de la première installation, contrôlé.</summary>
    public static string Of(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var file = Content(image, change).Files.First(f => f.Path.StartsWith("ntlike/auto", StringComparison.Ordinal));
        Assert.True(file.Sensitive);
        var text = file.Content!;
        var problems = LinuxAnswerWriter.For(image.Installer)!.Validate(text, image);
        Assert.True(problems.Count == 0, string.Join('\n', problems) + "\n" + text);
        return text;
    }

    /// <summary>Fichier de réponses donné seul, sans l'image refaite.</summary>
    public static string Alone(LinuxImageInfo image, Action<LinuxOptions> change)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        change(preset.Linux);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var file = Assert.Single(LinuxAnswerFiles.Generate(new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs()), image));
        Assert.Empty(file.Writer.Validate(file.Text!, image));
        return file.Text!;
    }

    /// <summary>Le même fichier YAML, en JSON : tables et listes comparables.</summary>
    public static JsonNode Yaml(LinuxImageInfo image, Action<LinuxOptions> change) => Yaml(Of(image, change));

    public static JsonNode Yaml(string text)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        return Json(stream.Documents[0].RootNode)!;
    }

    private static JsonNode? Json(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(c => KeyValuePair.Create(((YamlScalarNode)c.Key).Value!, Json(c.Value)))),
        YamlSequenceNode list => new JsonArray([.. list.Select(Json)]),
        _ => JsonValue.Create(((YamlScalarNode)node).Value),
    };

    public static void Account(LinuxOptions options) => options.Identity.Accounts.Add(new() { Name = "paul", FullName = "Paul Essai", Administrator = true, Password = Plain("secret") });
}
