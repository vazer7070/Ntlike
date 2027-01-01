using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Secrets annoncés en tête du script exporté : ceux qui y sont, et ce que l'administrateur a écrit sous la forme d'un secret.</summary>
public class ExportedSecretsTests
{
    private const string Secret = "S3cr3t-Jonction";
    private const string Warning = "données sensibles non chiffrées";

    private static string Export(Preset preset, bool include = false, bool standalone = false)
    {
        var request = TestContexts.IsoRequest(1);
        request.StandaloneAnswerFiles = standalone;
        var plan = new PlanBuilder().Build(preset, request);
        return new PowerShellScriptExporter().Export(plan, new ScriptExportOptions { SensitiveValues = [Secret], IncludeSensitiveContent = include });
    }

    private static List<string> Announced(string script) =>
        script.Split("\r\n").SkipWhile(l => !l.Contains(Warning, StringComparison.Ordinal)).Skip(2).TakeWhile(l => l.StartsWith("    - ", StringComparison.Ordinal)).ToList();

    private static Preset Join()
    {
        var preset = new Preset { Name = "Poste" };
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "corp.contoso.local";
        preset.Domain.Username = "svc-jonction";
        preset.Domain.Password = SecretValue.FromPlain(Secret);
        return preset;
    }

    private static Preset Capture()
    {
        var preset = new Preset { Name = "Référence" };
        preset.Deployment.Fog.Enabled = true;
        preset.Deployment.Fog.GenerateCaptureKit = true;
        return preset;
    }

    private static Preset Drives()
    {
        var preset = new Preset { Name = "Lecteurs" };
        preset.Additions.NetworkDrives.Add(new NetworkDriveAddition { Letter = "S", Path = @"\\srv\commun", Account = @"CORP\lecture", Password = SecretValue.FromPlain(Secret) });
        return preset;
    }

    private static Preset WithScript(string content, string? arguments = null)
    {
        var preset = Join();
        preset.PostSetup.Scripts.Add(new ScriptItem { Name = "Agent", Content = content, Arguments = arguments });
        return preset;
    }

    public static TheoryData<string> Own => new("jonction", "capture", "lecteurs");

    [Theory]
    [MemberData(nameof(Own))]
    public void Scripts_of_ntlike_without_a_secret_are_not_announced(string name)
    {
        var script = Export(name switch { "jonction" => Join(), "capture" => Capture(), _ => Drives() });

        Assert.Empty(Announced(script));
        Assert.DoesNotContain(Warning, script, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, script, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_of_the_administrator_is_recognized_by_its_shape()
    {
        var announced = Announced(Export(WithScript("& agent.exe /install\r\n$cle = 'password=abc'\r\n")));

        Assert.Single(announced);
        Assert.Contains("agent.ps1", announced[0], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/quiet password=abc")]
    [InlineData("/quiet /password:\"abc def\"")]
    [InlineData("/quiet -Token 'abc'")]
    public void Arguments_of_the_administrator_are_announced_in_the_script_that_holds_them(string arguments)
    {
        var announced = Announced(Export(WithScript("exit 0", arguments)));

        Assert.Contains(announced, l => l.Contains("PostSetup.ps1", StringComparison.Ordinal));
        Assert.Single(announced);
    }

    /// <summary>Un paramètre vide, habituel en tête d'un script, n'est pas un secret ; les scripts de NTLike ont le même.</summary>
    [Theory]
    [InlineData("param([string]$Password = '')")]
    [InlineData("param([string]$Password = \"\", $Token = $null)")]
    [InlineData("$savePassword = $true")]
    public void An_empty_value_is_no_secret(string content) => Assert.Empty(Announced(Export(WithScript(content))));

    /// <summary>« &amp; » et « &lt; » changent dans un fichier XML : tâche planifiée, fichier de réponses.</summary>
    [Fact]
    public void A_secret_written_in_XML_is_announced()
    {
        const string arguments = "/password:\"<a&b>\"";
        var preset = Join();
        preset.Additions.Tasks.Add(new ScheduledTaskAddition { Name = @"\Contoso\Inventaire", Program = @"C:\Outils\inventaire.exe", Arguments = arguments });
        preset.Unattend.Enabled = true;
        preset.Unattend.FirstLogonCommands.Add(new UnattendCommand { Order = 1, CommandLine = @"C:\Outils\agent.exe " + arguments });

        var announced = Announced(Export(preset));

        Assert.Contains(announced, l => l.Contains(@"Tasks\01.xml", StringComparison.Ordinal));
        Assert.Contains(announced, l => l.Contains("FirstLogonCommands.txt", StringComparison.Ordinal));

        // Un fichier de réponses qui sert sans l'image la garde, avec ses caractères échappés.
        Assert.Contains(Announced(Export(preset, standalone: true)), l => l.Contains("unattend", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Command_of_the_build_is_recognized_by_its_shape()
    {
        var preset = Join();
        preset.Commands.Add(new BuildCommandItem { Name = "Licence", Content = "& licence.exe password=abc" });

        Assert.Single(Announced(Export(preset)));
    }

    [Fact]
    public void Secret_of_the_preset_written_in_clear_is_announced()
    {
        Assert.NotEmpty(Announced(Export(Join(), include: true)));
        Assert.Single(Announced(Export(WithScript("& agent.exe " + Secret))));
    }
}
